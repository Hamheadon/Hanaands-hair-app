import importlib
import json
import os
import sys
import types
import unittest
import uuid
from unittest.mock import MagicMock, patch
from urllib.parse import urlencode

import firebase_admin
import requests
from flask import Flask
from google.api_core.exceptions import NotFound
from google.auth.credentials import AnonymousCredentials


class AccountDeletionTests(unittest.TestCase):
    def setUp(self):
        backend = types.ModuleType("db_client")
        backend.APP_OWNER_UID = "owner"
        backend.firebaseConfig = {"apiKey": "test", "projectId": "live-project"}
        backend.server_user = {"localId": "service"}
        with patch.dict(sys.modules, {"db_client": backend}):
            self.deletion = importlib.import_module("account_deletion")
        self.addCleanup(sys.modules.pop, "account_deletion", None)
        app = Flask(__name__)
        app.register_blueprint(self.deletion.deletion_view, url_prefix="/accounts")
        self.client = app.test_client()

    def test_completed_data_is_removed_without_affecting_another_customer(self):
        data = {
            "users": {"customer": {"Username": "customer"}, "other": {"Username": "other"}},
            "Appointments": {"done": {"CustomerID": "customer", "EndTime": 10}},
            "payment_intents": {"customer": {"done": "intent"}},
            "appointment_receipts": {"done": "receipt", "other": "unrelated"},
            "Bookmarks": {
                "customer": {"own": {}},
                "owner": {"owned": {"NavigationData": {"AppointmentID": "done"}}, "unrelated": {}},
            },
            "chats": {"mine": {"CustomerID": "customer", "messages": {"foo": {"text": "private"}}},
                      "theirs": {"CustomerID": "other"}},
            "fcm_data": {"customer": {"tokens": ["device"]}},
        }
        result = self.deletion.remove_database_data(data, "customer", 20)
        self.assertEqual(result["users"], {"other": {"Username": "other"}})
        self.assertEqual(result["chats"], {"theirs": {"CustomerID": "other"}})
        self.assertEqual(result["Appointments"], {})
        self.assertEqual(result["payment_intents"], {})
        self.assertEqual(result["appointment_receipts"], {"other": "unrelated"})
        self.assertEqual(result["Bookmarks"], {"owner": {"unrelated": {}}})
        self.assertIn("customer", result["account_deletions"])
        self.assertIn("customer", result["fcm_data"], "Device data is needed until external cleanup succeeds")

    def test_unresolved_records_do_not_mutate_profile(self):
        for extra in (
            {"Appointments": {"a": {"CustomerID": "customer", "EndTime": 300}}},
            {"Appointments": {"a": {"CustomerID": "customer", "EndTime": 100}}, "refund_requests": {"7": "a"}},
            {"payment_intents": {"customer": {"orphan": "intent"}}},
            {"booking_ledger": {"reservations": {"a": {"customer_id": "customer"}}}},
        ):
            with self.subTest(extra=extra):
                data = {"users": {"customer": {}}, **extra}
                with self.assertRaises(self.deletion.UnresolvedRecords):
                    self.deletion.remove_database_data(data, "customer", 200)
                self.assertIn("customer", data["users"])
                self.assertNotIn("account_deletions", data)

    def test_route_gates_and_orders_apple_and_data_deletion(self):
        trace = []
        root = MagicMock()
        root.child.return_value.child.return_value.get.return_value = None
        root.get.return_value = {}
        root.transaction.side_effect = lambda callback: trace.append(("database", callback({})))
        apple_user = types.SimpleNamespace(provider_data=[types.SimpleNamespace(provider_id="apple.com")])
        with patch.dict(os.environ, {"ACCOUNT_DELETION_ENABLED": "1", "ACCOUNT_DELETION_APPLE_VERIFIED": "0"}), \
             patch.object(self.deletion, "header_is_complete", return_value=("firebase-token", "customer")), \
             patch.object(self.deletion.db, "reference", return_value=root), \
             patch.object(self.deletion.auth, "get_user", return_value=apple_user), \
             patch.object(self.deletion, "requests") as requests, \
             patch.object(self.deletion, "remove_external_data", side_effect=lambda *args: trace.append(("external", args))):
            requests.post.return_value.raise_for_status.side_effect = lambda: trace.append(("apple", None))
            self.assertEqual(self.client.post("/accounts/deletion", json={"confirm": True}).status_code, 503)
            self.assertEqual(trace, [])
            os.environ["ACCOUNT_DELETION_APPLE_VERIFIED"] = "1"
            self.assertEqual(self.client.get("/accounts/deletion").json, {"apple_revocation_required": True})
            self.assertEqual(self.client.post("/accounts/deletion", json={"confirm": True}).status_code, 400)
            response = self.client.post("/accounts/deletion", json={"confirm": True, "apple_authorization_code": "fresh-code"})
            self.assertEqual(response.json, {"deleted": True})
            self.assertEqual([step for step, _ in trace], ["apple", "database", "external"])
            self.assertEqual(requests.post.call_args.kwargs["headers"], {
                "X-Ios-Bundle-Identifier": "com.hamheadon.hairapp",
            })
            self.assertEqual(requests.post.call_args.kwargs["json"], {
                "providerId": "apple.com", "tokenType": "3", "token": "fresh-code", "idToken": "firebase-token",
            })

            root.child.return_value.child.return_value.get.return_value = {"started_at": 10}
            trace.clear()
            self.assertEqual(self.client.post("/accounts/deletion", json={"confirm": True}).status_code, 200)
            self.assertEqual([step for step, _ in trace], ["external"])
            requests.post.assert_called_once()

    def test_unauthenticated_and_protected_users_cannot_delete(self):
        with patch.dict(os.environ, {"ACCOUNT_DELETION_ENABLED": "1"}), \
             patch.object(self.deletion, "header_is_complete") as verify, \
             patch.object(self.deletion.db, "reference") as db:
            for identity, expected in [(False, 401), (("token", "owner"), 403), (("token", "service"), 403)]:
                verify.return_value = identity
                self.assertEqual(self.client.post("/accounts/deletion", json={"confirm": True}).status_code, expected)
            db.assert_not_called()

    def test_sandbox_revocation_rejection_preserves_account_and_hides_provider_details(self):
        root = MagicMock()
        root.child.return_value.get.return_value = "test-user"
        root.child.return_value.child.return_value.get.return_value = None
        root.get.return_value = {}
        user = types.SimpleNamespace(provider_data=[types.SimpleNamespace(provider_id="apple.com")])
        response = MagicMock(status_code=400)
        response.json.return_value = {
            "error": {"message": 'INVALID_IDP_RESPONSE : {"error":"invalid_client","detail":"private-provider-details"}'}
        }
        with self.client.application.test_request_context(method="POST", json={
            "confirm": True, "apple_authorization_code": "private-code",
        }), patch.object(self.deletion.auth, "get_user", return_value=user), \
                patch.object(self.deletion.auth, "delete_user") as delete_user, \
                patch.object(self.deletion.requests, "post", return_value=response) as revoke, \
                patch.object(self.deletion.sys, "stderr") as log:
            response.raise_for_status.side_effect = self.deletion.requests.HTTPError(response=response)
            result, status = self.deletion.run_deletion(
                app=object(), api_key="key", sandbox_root=root, identity=("private-token", "test-user"))
        self.assertEqual(status, 503)
        self.assertIn("HTTP 400, INVALID_IDP_RESPONSE/invalid_client", result["error"])
        self.assertNotIn("private", str(result) + str(log.write.call_args_list))
        self.assertEqual(revoke.call_args.kwargs["headers"], {
            "X-Ios-Bundle-Identifier": "com.hamheadon.hairapp.deletionsandbox",
        })
        root.transaction.assert_not_called()
        delete_user.assert_not_called()

    def test_production_test_gate_rejects_every_other_account(self):
        with patch.dict(os.environ, {"ACCOUNT_DELETION_ENABLED": "0", "ACCOUNT_DELETION_TEST_UID": "disposable",
                                     "ACCOUNT_DELETION_TEST_KIND": "invalid"}), \
                patch.object(self.deletion, "header_is_complete", side_effect=[False, ("token", "other"), ("token", "disposable")]), \
                patch.object(self.deletion, "run_deletion", return_value=({"apple_revocation_required": True}, 200)) as delete:
            self.assertEqual(self.client.get("/accounts/deletion").status_code, 503)
            os.environ.pop("ACCOUNT_DELETION_TEST_KIND")
            self.assertEqual(self.client.get("/accounts/deletion").status_code, 503)
            self.assertEqual(self.client.post("/accounts/deletion").status_code, 503)
            delete.assert_not_called()
            self.assertEqual(self.client.get("/accounts/deletion").status_code, 200)
            delete.assert_called_once_with(identity=("token", "disposable"), test_kind="apple")

    def test_guest_transfer_preserves_threads_and_retries_cleanup_for_same_target_only(self):
        guest = "guest"
        target = "customer"
        root = MagicMock()
        marker = root.child.return_value.child.return_value
        marker.get.return_value = None
        snapshot = {
            "users": {guest: {}, target: {}, "another": {}},
            "chats": {
                "guest-thread": {"CustomerID": guest, "messages": {"1": {"senderID": guest}, "2": {"senderID": "owner"}},
                                 "membersLastOpened": {guest: 5, "admin": 9}},
                "other-thread": {"CustomerID": target, "messages": {"3": {"senderID": target}}},
            },
        }
        root.transaction.side_effect = lambda callback: callback(snapshot)
        guest_record = types.SimpleNamespace(email="12345678-1234-1234-1234-123456789abc123@improvised.auth",
                                             provider_data=[types.SimpleNamespace(provider_id="password")],
                                             custom_claims=None)
        target_record = types.SimpleNamespace(email=None, provider_data=[types.SimpleNamespace(provider_id="apple.com")],
                                              custom_claims=None)
        with patch.object(self.deletion.db, "reference", return_value=root), \
                patch.object(self.deletion.auth, "get_user", side_effect=lambda uid: guest_record if uid == guest else target_record), \
                patch.object(self.deletion, "header_is_complete", side_effect=[
                    ("target-token", target), False, ("target-token", target), ("guest-token", guest),
                    ("other-token", "another"), ("target-token", target),
                ]), patch.object(self.deletion, "remove_external_data", side_effect=[RuntimeError, None]) as cleanup:
            url = "/accounts/guest-transfer"
            self.assertEqual(self.client.post(url, json={"guest_uid": guest, "guest_token": "invalid"}).status_code, 403)
            root.transaction.assert_not_called()
            self.assertEqual(self.client.post(url, json={"guest_uid": guest, "guest_token": "guest-token"}).status_code, 503)
            marker.get.return_value = snapshot["account_deletions"][guest]
            self.assertEqual(self.client.post(url, json={"guest_uid": guest}).status_code, 409)
            self.assertEqual(self.client.post(url, json={"guest_uid": guest}).json, {"transferred": True})
        root.transaction.assert_called_once()
        self.assertEqual(cleanup.call_count, 2)
        self.assertNotIn(guest, snapshot["users"])
        self.assertEqual(set(snapshot["chats"]), {"other-thread"})
        self.assertEqual({key: value["senderID"] for key, value in snapshot["chats"]["other-thread"]["messages"].items()},
                         {"1": target, "2": "owner", "3": target})
        self.assertEqual(snapshot["chat_redirects"]["guest-thread"], {"CustomerID": target, "chatID": "other-thread"})

    def test_guest_cleanup_preserves_only_shared_device_topic_pairs(self):
        root = MagicMock()
        registrations = root.child.return_value
        guest = MagicMock()
        target = MagicMock()
        registrations.child.side_effect = {"guest": guest, "target": target}.__getitem__
        guest.get.return_value = {"tags": ["shared-topic", "guest-topic"], "tokens": ["shared-device", "old-device"]}
        target.get.return_value = {"tags": ["shared-topic"], "tokens": ["shared-device"]}
        with patch.object(self.deletion.messaging, "unsubscribe_from_topic", return_value=types.SimpleNamespace(failure_count=0)) as unsubscribe, \
                patch.object(self.deletion.storage, "bucket"), patch.object(self.deletion.auth, "delete_user") as delete:
            self.deletion.remove_external_data(root, "guest", transfer_to="target")
        self.assertEqual([call.args for call in unsubscribe.call_args_list], [
            (["old-device"], "shared-topic"),
            (["shared-device"], "guest-topic"),
            (["old-device"], "guest-topic"),
        ])
        guest.delete.assert_called_once()
        target.delete.assert_not_called()
        delete.assert_called_once_with("guest")

    def test_existing_split_conversations_merge_without_touching_other_customers(self):
        from manage_chat_merge import merge_existing_chats

        target = "customer"
        preferred = "customer_" + self.deletion.hashlib.sha256(target.encode()).hexdigest()
        other_chat = {"CustomerID": "other", "messages": {"m": {"text": "unrelated"}}}
        snapshot = {
            "users": {target: {"Uid": target}, "other": {"Uid": "other"}},
            "admin_user": "owner",
            "chats": {
                preferred: {"CustomerID": target, "membersLastOpened": {target: 100, "admin": 80}},
                "legacy": {"CustomerID": target, "membersLastOpened": {target: 50, "admin": 90}},
                "other-chat": other_chat,
            },
            "chat_redirects": {"older": {"CustomerID": target, "chatID": "legacy"}},
        }
        for uid, count in (("owner", 2), (target, 3)):
            with self.assertRaises(ValueError):
                merge_existing_chats(snapshot, uid, count)
        self.assertEqual(set(snapshot["chats"]), {preferred, "legacy", "other-chat"})
        merge_existing_chats(snapshot, target, 2)
        with self.assertRaises(ValueError):
            merge_existing_chats(snapshot, target, 2)
        self.assertEqual(set(snapshot["chats"]), {preferred, "other-chat"})
        self.assertEqual(snapshot["chats"]["other-chat"], other_chat)
        self.assertEqual(snapshot["chats"][preferred]["membersLastOpened"], {target: 50, "admin": 80})
        self.assertTrue(all(entry == {"CustomerID": target, "chatID": preferred}
                            for entry in snapshot["chat_redirects"].values()))
        self.deletion.remove_database_data(snapshot, target, now=100)
        self.assertEqual(snapshot["chats"], {"other-chat": other_chat})
        self.assertEqual(snapshot["chat_redirects"], {})

    def test_sandbox_rejects_missing_code_and_live_project_before_touching_firebase(self):
        with patch.dict(os.environ, {
            "DELETION_SANDBOX_ACCESS_CODE": "sandbox-code",
            "DELETION_SANDBOX_PROJECT": "live-project",
            "DELETION_SANDBOX_DATABASE_URL": "https://live-project-default-rtdb.firebaseio.com",
            "DELETION_SANDBOX_STORAGE_BUCKET": "live-project.firebasestorage.app",
            "DELETION_SANDBOX_API_KEY": "key",
            "DELETION_SANDBOX_SERVICE_ACCOUNT": "sandbox.json",
        }), patch.object(self.deletion.firebase_admin, "get_app") as lookup:
            self.assertEqual(self.client.get("/accounts/deletion-sandbox").status_code, 404)
            self.assertEqual(self.client.get("/accounts/deletion-sandbox", headers={
                "X-Deletion-Test-Code": "sandbox-code"}).status_code, 503)
            lookup.assert_not_called()

    def test_sandbox_uses_separate_project_and_leaves_live_route_disabled(self):
        database_url = "https://deletion-test-default-rtdb.europe-west1.firebasedatabase.app"
        app = types.SimpleNamespace(project_id="deletion-test",
                                    options={"databaseURL": database_url})
        root = MagicMock()
        root.get.return_value = None
        headers = {"X-Deletion-Test-Code": "sandbox-code"}
        with patch.dict(os.environ, {
            "ACCOUNT_DELETION_ENABLED": "0",
            "DELETION_SANDBOX_ACCESS_CODE": "sandbox-code",
            "DELETION_SANDBOX_PROJECT": "deletion-test",
            "DELETION_SANDBOX_DATABASE_URL": database_url,
            "DELETION_SANDBOX_API_KEY": "test-api-key",
            "DELETION_SANDBOX_SERVICE_ACCOUNT": "sandbox.json",
        }), patch.object(self.deletion.firebase_admin, "get_app", return_value=app), \
                patch.object(self.deletion.db, "reference", return_value=root) as db, \
                patch.object(self.deletion, "header_is_complete", side_effect=[False, ("token", "test-user")]), \
                patch.object(self.deletion, "run_deletion", return_value=({"deleted": True}, 200)) as delete:
            self.assertEqual(self.client.get("/accounts/deletion-sandbox", headers=headers).json,
                             {"ready": True})
            self.assertEqual(self.client.post("/accounts/deletion-sandbox", headers=headers).status_code, 200)
            delete.assert_called_once_with(app=app, api_key="test-api-key", sandbox_root=root,
                                          identity=("token", "test-user"))
            self.assertTrue(db.call_args.args[0].startswith("deletion_iphone_tests/"))
            self.assertEqual(db.call_args.kwargs, {"app": app})
            self.assertEqual(self.client.post("/accounts/deletion", headers=headers).status_code, 503)

    def test_existing_provider_account_is_never_enrolled(self):
        root = MagicMock()
        root.transaction.side_effect = lambda callback: callback(None)
        response = MagicMock(ok=True)
        response.json.return_value = {"localId": "booking-user", "idToken": "token", "isNewUser": False}
        with self.client.application.test_request_context(json={"apple_id_token": "apple-token"}), \
                patch.object(self.deletion.requests, "post", return_value=response):
            _, status = self.deletion.enroll_sandbox_account(root, "deletion-test", "key")
        self.assertEqual(status, 409)
        root.set.assert_not_called()

    def test_resume_never_creates_an_account_or_switches_the_enrolled_uid(self):
        root = MagicMock()
        root.get.return_value = {"test_uid": "original", "chats": {"fixture": {}}}
        response = MagicMock(ok=True)
        with self.client.application.test_request_context(json={"apple_id_token": "apple-token"}), \
                patch.object(self.deletion.requests, "post", return_value=response) as post:
            response.json.return_value = {"localId": "another-user", "idToken": "token", "isNewUser": False}
            _, status = self.deletion.enroll_sandbox_account(root, "deletion-test", "key")
            self.assertEqual(status, 409)
            response.json.return_value["localId"] = "original"
            del response.json.return_value["isNewUser"]
            result, status, _ = self.deletion.enroll_sandbox_account(root, "deletion-test", "key")
            self.assertEqual((result["uid"], status), ("original", 200))
            self.assertIs(post.call_args.kwargs["json"]["autoCreate"], False)
        root.transaction.assert_not_called()
        root.set.assert_not_called()
        root.delete.assert_not_called()

    def test_apple_rejection_exposes_only_a_safe_diagnostic(self):
        root = MagicMock()
        root.transaction.side_effect = lambda callback: callback(None)
        response = MagicMock(ok=False, status_code=400)
        response.json.return_value = {"error": {"message": "INVALID_IDP_RESPONSE : Audience mismatch; private-token"}}
        with self.client.application.test_request_context(json={"apple_id_token": "private-token"}), \
                patch.object(self.deletion.requests, "post", return_value=response), \
                patch.object(self.deletion.sys, "stderr") as log:
            result, status = self.deletion.enroll_sandbox_account(root, "deletion-test", "key")
        self.assertEqual(status, 502)
        self.assertIn("APPLE_TOKEN_AUDIENCE_MISMATCH", result["error"])
        self.assertNotIn("private-token", result["error"])
        self.assertNotIn("private-token", str(log.mock_calls))
        root.delete.assert_called_once()

    def test_authenticated_sandbox_account_cannot_delete_unless_enrolled(self):
        root = MagicMock()
        root.child.return_value.get.return_value = "different-test-user"
        with self.client.application.test_request_context(method="POST", json={"confirm": True}), \
                patch.object(self.deletion.auth, "get_user") as get_user:
            _, status = self.deletion.run_deletion(app=object(), sandbox_root=root, identity=("token", "booking-user"))
        self.assertEqual(status, 403)
        get_user.assert_not_called()
        root.transaction.assert_not_called()

    def test_external_cleanup_retries_before_removing_identity(self):
        root = MagicMock()
        registration = root.child.return_value.child.return_value
        registration.get.return_value = {"tokens": ["device"], "tags": ["hairDo"]}
        failure = types.SimpleNamespace(failure_count=1, errors=[types.SimpleNamespace(reason="INTERNAL")])
        success = types.SimpleNamespace(failure_count=0, errors=[])
        with patch.object(self.deletion.messaging, "unsubscribe_from_topic", side_effect=[failure, success]) as unsubscribe, \
             patch.object(self.deletion.storage, "bucket") as bucket, \
             patch.object(self.deletion.auth, "delete_user") as delete:
            blob = bucket.return_value.blob.return_value
            blob.delete.side_effect = NotFound("Profile photo absent")
            with self.assertRaises(RuntimeError):
                self.deletion.remove_external_data(root, "customer")
            registration.delete.assert_not_called()
            delete.assert_not_called()

            self.deletion.remove_external_data(root, "customer")
            unsubscribe.assert_called_with(["device"], "hairDo")
            registration.delete.assert_called_once()
            bucket.return_value.blob.assert_called_once_with("users/customer/pfp.png")
            delete.assert_called_once_with("customer")

    def test_legacy_topic_removal_must_succeed_before_deleting_account(self):
        root = MagicMock()
        registration = root.child.return_value.child.return_value
        registration.get.return_value = {"tokens": ["device"], "tags": ["hairDo"]}
        denied = types.SimpleNamespace(failure_count=1, errors=[types.SimpleNamespace(reason="PERMISSION_DENIED")])
        success = types.SimpleNamespace(failure_count=0, success_count=1)
        with patch.object(self.deletion.messaging, "unsubscribe_from_topic", return_value=denied), \
                patch.object(self.deletion.messaging, "unsubscribe_from_topic_legacy", create=True,
                             side_effect=[denied, success]) as legacy, \
                patch.object(self.deletion.storage, "bucket"), patch.object(self.deletion.auth, "delete_user") as delete:
            with self.assertRaises(RuntimeError):
                self.deletion.remove_external_data(root, "customer")
            registration.delete.assert_not_called()
            delete.assert_not_called()
            self.deletion.remove_external_data(root, "customer")
        legacy.assert_called_with(["device"], "hairDo")
        registration.delete.assert_called_once()
        delete.assert_called_once_with("customer")

    @unittest.skipUnless(os.getenv("ACCOUNT_DELETION_EMULATOR_TESTS") == "1", "Requires the local database emulator")
    def test_real_database_transaction_handles_blocked_and_completed_accounts(self):
        self.assertEqual(os.environ.get("FIREBASE_DATABASE_EMULATOR_HOST"), "127.0.0.1:29091")
        app = firebase_admin.initialize_app(
            options={"databaseURL": "https://demo-hair-security-default-rtdb.firebaseio.com"},
            name=f"account-deletion-{uuid.uuid4().hex}",
        )
        self.addCleanup(firebase_admin.delete_app, app)
        root = self.deletion.db.reference(f"account-deletion-tests/{uuid.uuid4().hex}", app=app)
        self.addCleanup(root.delete)
        root.set({
            "users": {"customer": {"Uid": "customer", "Username": "customer"}, "other": {"Uid": "other"}},
            "Appointments": {"paid": {"CustomerID": "customer", "EndTime": 10},
                             "future": {"CustomerID": "customer", "EndTime": 4102444800}},
            "refund_requests": ["paid"],
            "chats": {"a": {"CustomerID": "customer", "messages": {"m": {"text": "private"}}}},
        })
        user = types.SimpleNamespace(provider_data=[types.SimpleNamespace(provider_id="apple.com")])
        with patch.dict(os.environ, {"ACCOUNT_DELETION_ENABLED": "1", "ACCOUNT_DELETION_APPLE_VERIFIED": "1"}), \
             patch.object(self.deletion, "header_is_complete", return_value=("firebase-token", "customer")), \
             patch.object(self.deletion.db, "reference", return_value=root), \
             patch.object(self.deletion.auth, "get_user", return_value=user), \
             patch.object(self.deletion, "revoke_apple") as revoke, \
             patch.object(self.deletion, "remove_external_data", side_effect=[RuntimeError("cleanup interrupted"), None]) as remove:
            def delete(**data):
                return self.client.post("/accounts/deletion", json={"confirm": True, **data})

            root.child("refund_requests").delete()
            before = root.get()
            self.assertEqual(delete(apple_authorization_code="fresh").status_code, 409)
            self.assertEqual(root.get(), before)
            root.child("Appointments/future").delete()
            root.child("refund_requests").set(["paid"])
            before = root.get()
            self.assertEqual(delete(apple_authorization_code="fresh").status_code, 409)
            self.assertEqual(root.get(), before)
            revoke.assert_not_called()
            remove.assert_not_called()
            root.child("refund_requests").delete()
            self.assertEqual(delete(apple_authorization_code="fresh").status_code, 503)
            self.assertIsNone(root.child("users/customer").get())
            self.assertIsNone(root.child("Appointments/paid").get())
            self.assertIsNone(root.child("chats/a").get())
            self.assertTrue(root.child("users/other").get())
            marker = root.child("account_deletions/customer").get()
            self.assertTrue(marker)
            self.assertEqual(self.client.get("/accounts/deletion").json, {"apple_revocation_required": False})
            self.assertEqual(delete().json, {"deleted": True})
            self.assertEqual(root.child("account_deletions/customer").get(), marker)
            revoke.assert_called_once()
            self.assertEqual(remove.call_count, 2)

    @unittest.skipUnless(os.getenv("ACCOUNT_DELETION_EMULATOR_TESTS") == "1", "Requires local Firebase emulators")
    def test_two_guest_transfers_to_one_customer_survive_an_interrupted_transfer(self):
        self.assertEqual(os.environ.get("FIREBASE_AUTH_EMULATOR_HOST"), "127.0.0.1:29099")
        self.assertEqual(os.environ.get("FIREBASE_DATABASE_EMULATOR_HOST"), "127.0.0.1:29091")
        self.assertEqual(os.environ.get("STORAGE_EMULATOR_HOST"), "http://127.0.0.1:29199")
        project = "demo-hair-security"
        app = firebase_admin.initialize_app(AnonymousCredentials(), options={
            "projectId": project,
            "databaseURL": f"https://{project}-default-rtdb.firebaseio.com",
            "storageBucket": f"{project}.appspot.com",
        })
        self.addCleanup(firebase_admin.delete_app, app)
        root = self.deletion.db.reference(f"account-deletion-tests/{uuid.uuid4().hex}", app=app)
        self.addCleanup(root.delete)

        def sign_up(guest=False):
            email = f"{uuid.uuid4()}{'123@improvised.auth' if guest else '@example.invalid'}"
            response = requests.post(
                "http://127.0.0.1:29099/identitytoolkit.googleapis.com/v1/accounts:signUp",
                params={"key": "demo-key"},
                json={"email": email, "password": str(uuid.uuid4()), "returnSecureToken": True},
                timeout=5,
            )
            self.assertEqual(response.status_code, 200)
            login = response.json()
            uid = login["localId"]
            self.addCleanup(self.deletion.auth.delete_users, [uid], app=app)
            root.child(f"users/{uid}").set({"Uid": uid})
            return uid, login["idToken"]

        target, target_token = sign_up()
        first, first_token = sign_up(guest=True)
        second, second_token = sign_up(guest=True)
        canonical_id = f"{target}-existing"
        for chat_id, uid, text, when in ((canonical_id, target, "original", 10),
                                         (first, first, "first guest", 20), (second, second, "second guest", 30)):
            root.child(f"chats/{chat_id}").set({
                "CustomerID": uid,
                "messages": {"example": {"senderID": uid, "text": text, "creationStamp": when}},
                "pinnedMessages": ["example"],
            })
        bookmark = root.child(f"Bookmarks/{first}")
        bookmark.set({"fixture": True})

        def transfer(guest_uid, guest_token=None):
            return self.client.post("/accounts/guest-transfer",
                                    headers={"X-User-Id": target, "Authorization": f"Bearer {target_token}"},
                                    json={"guest_uid": guest_uid, "guest_token": guest_token})

        with patch.object(self.deletion.db, "reference", return_value=root):
            self.assertEqual(transfer(first, first_token).status_code, 409)
            self.assertEqual(transfer(second, second_token).json, {"transferred": True})
            self.assertEqual(root.child(f"chats/{first}/CustomerID").get(), first)
            self.assertEqual(self.deletion.auth.get_user(first).uid, first)
            bookmark.delete()
            self.assertEqual(transfer(first, first_token).json, {"transferred": True})
            self.assertEqual(transfer(second).json, {"transferred": True})

        for uid in (first, second):
            self.assertIsNone(root.child(f"chats/{uid}").get())
            self.assertEqual(root.child(f"chat_redirects/{uid}").get(),
                             {"CustomerID": target, "chatID": canonical_id})
            self.assertIsNone(root.child(f"users/{uid}").get())
            with self.assertRaises(self.deletion.auth.UserNotFoundError):
                self.deletion.auth.get_user(uid)
        merged = root.child(f"chats/{canonical_id}").get()
        messages = merged["messages"]
        self.assertEqual(set(root.child("chats").get()), {canonical_id})
        self.assertEqual([msg["text"] for msg in sorted(messages.values(), key=lambda msg: msg["creationStamp"])],
                         ["original", "first guest", "second guest"])
        self.assertEqual(set(merged["pinnedMessages"]), set(messages))
        self.assertTrue(all(msg["chatID"] == canonical_id and msg["senderID"] == target and msg["messageID"] == key
                            for key, msg in messages.items()))
        self.assertEqual(self.deletion.auth.get_user(target).uid, target)

    @unittest.skipUnless(os.getenv("ACCOUNT_DELETION_EMULATOR_TESTS") == "1", "Requires local Firebase emulators")
    def test_email_google_and_guest_sessions_delete_account_data(self):
        self.assertEqual(os.environ.get("FIREBASE_AUTH_EMULATOR_HOST"), "127.0.0.1:29099")
        self.assertEqual(os.environ.get("FIREBASE_DATABASE_EMULATOR_HOST"), "127.0.0.1:29091")
        self.assertEqual(os.environ.get("STORAGE_EMULATOR_HOST"), "http://127.0.0.1:29199")
        project = "demo-hair-security"
        app = firebase_admin.initialize_app(AnonymousCredentials(), options={
            "projectId": project,
            "databaseURL": f"https://{project}-default-rtdb.firebaseio.com",
            "storageBucket": f"{project}.appspot.com",
        })
        self.addCleanup(firebase_admin.delete_app, app)
        root = self.deletion.db.reference(f"account-deletion-tests/{uuid.uuid4().hex}", app=app)
        self.addCleanup(root.delete)
        root.child("users/another").set({"Uid": "another", "Username": "Other customer"})
        auth_api = "http://127.0.0.1:29099/identitytoolkit.googleapis.com/v1/accounts:"
        with patch.dict(os.environ, {"ACCOUNT_DELETION_ENABLED": "1", "ACCOUNT_DELETION_APPLE_VERIFIED": "0"}), \
                patch.object(self.deletion.db, "reference", return_value=root), \
                patch.object(self.deletion, "revoke_apple") as revoke:
            for kind in ("email", "google", "guest"):
                with self.subTest(kind=kind):
                    nonce = uuid.uuid4()
                    if kind == "google":
                        method = "signInWithIdp"
                        data = {
                            "requestUri": "http://localhost",
                            "postBody": urlencode({"providerId": "google.com", "id_token": json.dumps({
                                "sub": str(nonce), "email": f"{nonce}@example.invalid", "email_verified": True,
                            })}),
                        }
                    else:
                        method = "signUp"
                        email = f"{nonce}123@improvised.auth" if kind == "guest" else f"{nonce}@example.invalid"
                        data = {"email": email, "password": str(uuid.uuid4())}
                    login = requests.post(auth_api + method, params={"key": "demo-key"},
                                          json={**data, "returnSecureToken": True}, timeout=5)
                    self.assertEqual(login.status_code, 200)
                    uid, token = (login.json()[key] for key in ("localId", "idToken"))
                    user = self.deletion.auth.get_user(uid)
                    self.assertEqual([p.provider_id for p in user.provider_data],
                                     ["google.com" if kind == "google" else "password"])
                    root.child(f"users/{uid}").set({"Uid": uid, "Username": kind})
                    root.child(f"chats/{uid}").set({"CustomerID": uid, "messages": {"example": {"text": "fixture"}}})
                    root.child(f"fcm_data/{uid}").set({"tokens": ["fixture-with-no-subscribed-topics"]})
                    photo = self.deletion.storage.bucket().blob(f"users/{uid}/pfp.png")
                    photo.upload_from_string(b"photo fixture", content_type="image/png")

                    headers = {"X-User-Id": uid, "Authorization": f"Bearer {token}"}
                    url = "/accounts/deletion"
                    self.assertEqual(self.client.get(url, headers=headers).json, {"apple_revocation_required": False})
                    with patch.dict(os.environ, {"ACCOUNT_DELETION_ENABLED": "0", "ACCOUNT_DELETION_TEST_UID": uid,
                                                 "ACCOUNT_DELETION_TEST_KIND": "email" if kind == "guest" else "guest"}):
                        self.assertEqual(self.client.post(url, headers=headers, json={"confirm": True}).status_code, 403)
                        self.assertIsNone(root.child(f"account_deletions/{uid}").get())
                        os.environ["ACCOUNT_DELETION_TEST_KIND"] = kind
                        self.deletion.auth.set_custom_user_claims(uid, {"admin": True})
                        self.assertEqual(self.client.post(url, headers=headers, json={"confirm": True}).status_code, 403)
                        self.deletion.auth.set_custom_user_claims(uid, None)
                        self.assertEqual(self.client.get(url, headers=headers).json, {"apple_revocation_required": False})
                        result = self.client.post(url, headers=headers, json={"confirm": True})
                    self.assertEqual((result.status_code, result.json), (200, {"deleted": True}))
                    with self.assertRaises(self.deletion.auth.UserNotFoundError):
                        self.deletion.auth.get_user(uid)
                    for path in (f"users/{uid}", f"chats/{uid}", f"fcm_data/{uid}"):
                        self.assertIsNone(root.child(path).get())
                    self.assertFalse(photo.exists())
                    self.assertTrue(root.child(f"account_deletions/{uid}").get())
                    self.assertTrue(root.child("users/another").get())
            revoke.assert_not_called()
