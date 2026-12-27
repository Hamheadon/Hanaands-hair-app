import importlib
import io
import os
import sys
import types
import unittest
from unittest.mock import MagicMock, patch
import requests


class WebsiteSecurityTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        fake = types.ModuleType("website.db_client")
        fake.db = MagicMock()
        fake.storage = MagicMock()
        fake.auth = MagicMock()
        fake.server_user = {"idToken": "backend-token"}
        fake.firebase_config = {"apiKey": "test-key", "storageBucket": "test-bucket"}
        fake.firebase_auth = MagicMock()
        fake.firebase_auth.UserNotFoundError = type("UserNotFoundError", (Exception,), {})
        fake.get_admin_uid = MagicMock(return_value="owner")
        fake.user_id_token = MagicMock(return_value="user-token")
        cls.module_patch = patch.dict(sys.modules, {"website.db_client": fake})
        cls.env_patch = patch.dict(os.environ, {"SECRET_KEY": "test-only-secret-key"})
        cls.module_patch.start()
        cls.env_patch.start()
        cls.website = importlib.import_module("website")
        cls.auth = importlib.import_module("website.auth")
        cls.models = importlib.import_module("website.models")
        cls.views = importlib.import_module("website.views")
        cls.fake = fake
        cls.app = cls.website.app
        cls.app.config.update(TESTING=True, RATELIMIT_ENABLED=False)
        cls.client = cls.app.test_client()

    @classmethod
    def tearDownClass(cls):
        for name in ("website.auth", "website.views", "website.models", "website"):
            sys.modules.pop(name, None)
        cls.env_patch.stop()
        cls.module_patch.stop()

    def setUp(self):
        with self.client.session_transaction() as session:
            session.clear()
            session["csrf_token"] = "test-csrf-token"
        self.client.environ_base["HTTP_X_CSRF_TOKEN"] = "test-csrf-token"
        self.fake.firebase_auth.reset_mock()
        self.fake.firebase_auth.get_user.return_value = types.SimpleNamespace(
            disabled=False, tokens_valid_after_timestamp=100000, custom_claims={}
        )
        self.fake.db.reset_mock()
        self.fake.db.child.return_value.child.return_value.get.return_value.val.return_value = {
            "Username": "customer", "Uid": "spoofed"
        }

    def test_profile_uid_is_not_taken_from_editable_data(self):
        self.assertEqual(self.models.User.load_user("customer").get_id(), "customer")

    def test_state_changing_requests_require_csrf_token(self):
        response = self.client.post("/login", json={}, headers={"X-CSRF-Token": "wrong"})
        self.assertEqual(response.status_code, 400)
        response = self.client.post("/login", json={})
        self.assertEqual(response.status_code, 401)
        self.assertEqual(self.client.get("/logout").status_code, 405)

    def test_signup_page_and_request_use_username(self):
        page = self.client.get("/sign_up")
        self.assertIn(b'name="username"', page.data)
        self.assertIn(b'name="csrf-token"', page.data)
        self.fake.db.child.return_value.order_by_child.return_value.equal_to.return_value.get.return_value.val.return_value = None
        self.fake.auth.create_user_with_email_and_password.return_value = {
            "localId": "new-user", "idToken": "new-token"
        }
        response = self.client.post("/sign_up", json={
            "email": "new@example.invalid", "username": "New_User", "password": "password",
        })
        self.assertEqual(response.status_code, 200)
        self.fake.db.child.return_value.child.return_value.set.assert_called_once_with(
            {"Uid": "new-user", "Username": "new_user"}, token="new-token"
        )

    def test_admin_requires_owner_uid_and_claim(self):
        owner = self.models.User(Username="admin", Uid="owner")
        customer = self.models.User(Username="admin", Uid="customer")
        self.assertFalse(owner.is_admin)
        self.fake.firebase_auth.get_user.return_value.custom_claims = {"admin": True}
        self.assertTrue(owner.is_admin)
        self.assertFalse(customer.is_admin)

    def test_session_requires_verified_matching_token(self):
        user = self.models.User(Username="customer", Uid="customer")
        with self.app.test_request_context("/"), patch.object(self.auth, "firebase_admin_auth", self.fake.firebase_auth):
            self.fake.firebase_auth.verify_id_token.return_value = {"uid": "other", "iat": 100}
            with self.assertRaises(ValueError):
                self.auth.start_user_session(user, {"idToken": "token"})
            self.fake.firebase_auth.verify_id_token.return_value = {"uid": "customer", "iat": 100}
            self.auth.start_user_session(user, {"idToken": "token"})
            from flask import session
            self.assertEqual(session["firebase_token_issued_at"], 100)
            self.assertNotIn("token", session.values())
            self.fake.firebase_auth.verify_id_token.assert_called_with("token", check_revoked=True)

    def test_revoked_disabled_and_legacy_sessions_are_rejected(self):
        with self.client.session_transaction() as session:
            session["_user_id"] = "customer"
            session["_fresh"] = True
            session["firebase_token_issued_at"] = 100
        with patch.object(self.views, "render_template", return_value="profile"):
            self.assertEqual(self.client.get("/profile").status_code, 200)
            self.fake.firebase_auth.get_user.return_value.tokens_valid_after_timestamp = 100001
            self.assertEqual(self.client.get("/profile").status_code, 302)
            self.fake.firebase_auth.get_user.return_value.tokens_valid_after_timestamp = 0
            self.fake.firebase_auth.get_user.return_value.disabled = True
            self.assertEqual(self.client.get("/profile").status_code, 302)
            self.fake.firebase_auth.get_user.return_value.disabled = False
            with self.client.session_transaction() as session:
                session.pop("firebase_token_issued_at", None)
            self.assertEqual(self.client.get("/profile").status_code, 302)

    def test_google_callback_rejects_wrong_state(self):
        with self.client.session_transaction() as session:
            session["google_oauth_state"] = "expected"
            session["code_verifier"] = "verifier"
        with patch("requests.post") as post:
            response = self.client.get("/auth/google/callback?code=code&state=wrong")
        self.assertEqual(response.status_code, 302)
        post.assert_not_called()

    def test_password_reset_uses_firebase_reset_endpoint(self):
        response = MagicMock()
        with patch.object(self.auth.requests, "post", return_value=response) as post:
            result = self.client.post("/reset-password", json={
                "oob_code": "reset-code", "new_password": "new-password",
                "confirm_password": "new-password",
            })
        self.assertEqual(result.status_code, 200)
        self.assertTrue(post.call_args.args[0].endswith("/accounts:resetPassword"))
        self.assertEqual(post.call_args.kwargs["json"], {
            "oobCode": "reset-code", "newPassword": "new-password",
        })
        response.raise_for_status.assert_called_once()

    def test_password_reset_reports_expired_codes_and_provider_failures(self):
        response = MagicMock()
        response.json.return_value = {"error": {"message": "EXPIRED_OOB_CODE"}}
        response.raise_for_status.side_effect = requests.HTTPError(response=response)
        payload = {"oob_code": "code", "new_password": "new-password", "confirm_password": "new-password"}
        with patch.object(self.auth.requests, "post", return_value=response):
            self.assertEqual(self.client.post("/reset-password", json=payload).status_code, 400)
        with patch.object(self.auth.requests, "post", side_effect=requests.ConnectionError):
            self.assertEqual(self.client.post("/reset-password", json=payload).status_code, 502)

    def test_google_callback_verifies_tokens_before_sign_in(self):
        google_response = MagicMock()
        google_response.json.return_value = {"id_token": "google-token"}
        firebase_response = MagicMock()
        firebase_response.json.return_value = {"localId": "customer", "idToken": "firebase-token"}
        self.fake.firebase_auth.verify_id_token.return_value = {"uid": "customer", "iat": 100}
        with self.client.session_transaction() as session:
            session["google_oauth_state"] = "expected"
            session["code_verifier"] = "verifier"
        with patch("requests.post", side_effect=[google_response, firebase_response]), \
             patch.object(self.auth.google_id_token, "verify_oauth2_token", return_value={
                 "email": "customer@example.invalid", "email_verified": True, "sub": "google-user"
             }), patch.object(self.auth, "firebase_admin_auth", self.fake.firebase_auth):
            response = self.client.get("/auth/google/callback?code=code&state=expected")
        self.assertEqual(response.status_code, 302)
        with self.client.session_transaction() as session:
            self.assertEqual(session["_user_id"], "customer")
            self.assertEqual(session["firebase_token_issued_at"], 100)
            self.assertNotIn("google_oauth_state", session)
            self.assertNotIn("firebase-token", session.values())
        self.fake.firebase_auth.verify_id_token.assert_called_once_with("firebase-token", check_revoked=True)

    def test_google_callback_rejects_unverified_email(self):
        google_response = MagicMock()
        google_response.json.return_value = {"id_token": "google-token"}
        with self.client.session_transaction() as session:
            session["google_oauth_state"] = "expected"
            session["code_verifier"] = "verifier"
        with patch("requests.post", return_value=google_response) as post, \
             patch.object(self.auth.google_id_token, "verify_oauth2_token", return_value={
                 "email": "customer@example.invalid", "email_verified": False, "sub": "google-user"
             }):
            response = self.client.get("/auth/google/callback?code=code&state=expected")
        self.assertEqual(response.status_code, 302)
        self.assertEqual(post.call_count, 1)

    def test_appointment_details_rejects_other_customers(self):
        with self.client.session_transaction() as session:
            session["_user_id"] = "customer"
            session["_fresh"] = True
            session["firebase_token_issued_at"] = 100
        with patch.object(self.views.db, "child") as child:
            def lookup(name):
                node = MagicMock()
                if name == "users":
                    node.child.return_value.get.return_value.val.return_value = {"Username": "customer"}
                elif name == "Appointments":
                    node.child.return_value.get.return_value.val.return_value = {"CustomerID": "other"}
                return node
            child.side_effect = lookup
            response = self.client.get("/appointment/private")
        self.assertEqual(response.status_code, 302)
        self.assertTrue(response.location.endswith("/appointments"))

    def test_profile_image_requires_session_and_uses_authenticated_request(self):
        self.assertEqual(self.client.get("/profile/image").status_code, 302)
        with self.client.session_transaction() as session:
            session["_user_id"] = "customer"
            session["_fresh"] = True
            session["firebase_token_issued_at"] = 100
        upstream = MagicMock()
        upstream.__enter__.return_value = upstream
        upstream.status_code = 200
        upstream.headers = {"Content-Type": "image/png"}
        upstream.iter_content.return_value = [b"image"]
        with patch.object(self.views, "profile_image_backend", return_value="https://backend.invalid/accounts/profile-images/customer"), \
             patch.object(self.views.requests, "get", return_value=upstream) as get:
            response = self.client.get("/profile/image")
        self.assertEqual(response.status_code, 200)
        self.assertEqual(response.data, b"image")
        self.assertEqual(response.headers["Cache-Control"], "private, no-store")
        self.assertTrue(get.call_args.args[0].endswith("/accounts/profile-images/customer"))
        self.assertEqual(get.call_args.kwargs["headers"]["Authorization"], "Bearer user-token")
        self.assertEqual(get.call_args.kwargs["headers"]["X-User-Id"], "customer")
        self.assertFalse(get.call_args.kwargs["allow_redirects"])
        self.assertNotIn("user-token", get.call_args.args[0])

    def test_profile_upload_uses_authenticated_backend_and_rejects_bad_response(self):
        with self.client.session_transaction() as session:
            session["_user_id"] = "customer"
            session["_fresh"] = True
            session["firebase_token_issued_at"] = 100
        upstream = MagicMock(status_code=204)
        with patch.object(self.views, "profile_image_backend", return_value="https://backend.invalid/accounts/profile-images/customer"), \
             patch.object(self.views.requests, "put", return_value=upstream) as put:
            response = self.client.post("/profile/update", data={"profile_picture": (io.BytesIO(b"image"), "photo.png")})
            self.assertEqual(response.status_code, 200)
            self.assertEqual(put.call_args.kwargs["data"], b"image")
            self.assertEqual(put.call_args.kwargs["headers"]["Authorization"], "Bearer user-token")
            self.assertFalse(put.call_args.kwargs["allow_redirects"])
            upstream.status_code = 302
            response = self.client.post("/profile/update", data={"profile_picture": (io.BytesIO(b"image"), "photo.png")})
            self.assertEqual(response.status_code, 502)

    def test_profile_rename_normalizes_and_rejects_duplicates(self):
        with self.client.session_transaction() as session:
            session["_user_id"] = "customer"
            session["_fresh"] = True
            session["firebase_token_issued_at"] = 100
        users = self.fake.db.child.return_value
        names = users.order_by_child.return_value.equal_to
        update = users.child.return_value.update

        self.assertEqual(self.client.post("/profile/update", data={"new_username": "bad name"}).status_code, 400)
        names.return_value.get.return_value.val.return_value = {"other": {"Username": "new_name"}}
        self.assertEqual(self.client.post("/profile/update", data={"new_username": " New_Name "}).status_code, 409)
        update.assert_not_called()

        names.return_value.get.return_value.val.return_value = {"customer": {"Username": "new_name"}}
        self.assertEqual(self.client.post("/profile/update", data={"new_username": " New_Name "}).status_code, 200)
        names.assert_called_with("new_name")
        update.assert_called_once_with({"Username": "new_name"}, token="user-token")

    def test_profile_backend_must_use_https(self):
        node = self.fake.db.child.return_value.child.return_value.get.return_value
        node.val.return_value = "http://backend.invalid"
        with self.assertRaises(RuntimeError):
            self.views.profile_image_backend("customer")


if __name__ == "__main__":
    unittest.main()
