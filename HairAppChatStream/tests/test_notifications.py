import importlib
import sys
import types
import unittest
from unittest.mock import MagicMock, call, patch

from flask import Flask
from firebase_admin import messaging


class NotificationSecurityTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        module = types.ModuleType("db_client")
        module.db = MagicMock()
        module.send_to_device = MagicMock()
        module.send_to_topic = MagicMock()
        module.APP_OWNER_UID = "owner"
        module.messaging = MagicMock()
        module.server_user = {"idToken": "backend-token"}
        cls.db_module = module
        cls.modules_patch = patch.dict(sys.modules, {"db_client": module})
        cls.modules_patch.start()
        cls.notifications = importlib.import_module("notifications")
        app = Flask(__name__)
        app.register_blueprint(cls.notifications.notif_view, url_prefix="/notifications")
        cls.client = app.test_client()

    @classmethod
    def tearDownClass(cls):
        sys.modules.pop("notifications", None)
        cls.modules_patch.stop()

    def test_registration_requires_authentication_and_uses_verified_identity(self):
        with patch.object(self.notifications, "header_is_complete", return_value=False):
            self.assertEqual(self.client.post("/notifications/register", json={"token": "device"}).status_code, 401)
        db = MagicMock()
        with patch.object(self.notifications, "db", db), \
             patch.object(self.notifications, "header_is_complete", return_value=("token", "customer")):
            response = self.client.post("/notifications/register", json={
                "user_id": "victim", "token": "device",
            })
        self.assertEqual(response.status_code, 200)
        db.child.return_value.child.assert_any_call("customer")
        self.assertNotIn("victim", [call.args[0] for call in db.child.return_value.child.call_args_list])

    def test_customers_cannot_publish_to_other_users_or_topics(self):
        with patch.object(self.notifications, "header_is_complete", return_value=("token", "customer")):
            for target in ({"topic": "hairDo"}, {"target_user_id": "victim"}):
                response = self.client.post("/notifications/publish", json={
                    "title": "Title", "body": "Body", **target,
                })
                self.assertEqual(response.status_code, 403)

    def test_verified_owner_can_send_an_announcement_to_subscribers(self):
        payload = {
            "topic": "hairDo", "title": "HauseOfH announcement", "body": "Holiday hours",
            "data": {"page": "//Feed"},
        }
        with patch.object(self.notifications, "header_is_complete", return_value=("token", "owner")), \
             patch.object(self.notifications, "is_verified_owner", return_value=True) as verify, \
             patch.object(self.notifications, "send_to_topic") as send:
            response = self.client.post("/notifications/publish", json=payload)
        self.assertEqual(response.status_code, 200)
        verify.assert_called_once_with("token", "owner", "owner")
        send.assert_called_once_with("hairDo", "HauseOfH announcement", "Holiday hours", data={"page": "//Feed"})

    def test_chat_push_reaches_registered_devices_even_if_recipient_is_online(self):
        routing = {"page": "ChatPage", "pageData": '{"chatId":"test-chat"}'}
        for sender, recipient, to_admin in (("customer", "owner", True), ("owner", "customer", False)):
            with self.subTest(sender=sender):
                db = MagicMock()
                db.child("online_users").get.return_value.val.return_value = [recipient]
                db.child("fcm_data").child(recipient).child("tokens").get.return_value.val.return_value = [
                    "first-device", "second-device",
                ]
                db.reset_mock()
                with patch.object(self.notifications, "db", db), \
                     patch.object(self.notifications, "header_is_complete", return_value=("token", sender)), \
                     patch.object(self.notifications, "is_verified_owner", return_value=sender == "owner"), \
                     patch.object(self.notifications, "send_to_device") as send:
                    response = self.client.post("/notifications/publish", json={
                        "title": "Sender", "body": "Test message", "data": routing,
                        "toAdmin": to_admin, "target_user_id": "customer",
                    })
                self.assertEqual(response.status_code, 200)
                db.child.assert_called_once_with("fcm_data")
                db.child.return_value.child.assert_called_once_with(recipient)
                self.assertEqual(send.call_args_list, [
                    call("first-device", "Sender", "Test message", data=routing),
                    call("second-device", "Sender", "Test message", data=routing),
                ])

    def test_unregister_unsubscribes_registered_tags(self):
        db = MagicMock()
        db.child.return_value.child.return_value.get.return_value.val.return_value = {
            "tokens": ["device"], "tags": ["hairDo"],
        }
        with patch.object(self.notifications, "db", db), \
             patch.object(self.notifications, "header_is_complete", return_value=("token", "customer")), \
             patch.object(self.notifications.messaging, "unsubscribe_from_topic") as unsubscribe:
            response = self.client.post("/notifications/unregister", json={"token": "device"})
        self.assertEqual(response.status_code, 200)
        unsubscribe.assert_called_once_with("device", "hairDo")

    def test_owner_push_continues_after_a_stale_token_and_reports_failed_delivery(self):
        db = MagicMock()
        db.child.return_value.child.return_value.child.return_value.get.return_value.val.return_value = [
            "expired-device", "active-device",
        ]
        payload = {"title": "Sender", "body": "Test message", "toAdmin": True}
        stale = messaging.UnregisteredError("The device is no longer registered")
        with patch.object(self.notifications, "db", db), \
             patch.object(self.notifications, "header_is_complete", return_value=("token", "customer")), \
             patch.object(self.notifications, "send_to_device", side_effect=[stale, "accepted", stale, stale]) as send:
            partial = self.client.post("/notifications/publish", json=payload)
            failed = self.client.post("/notifications/publish", json=payload)
        self.assertEqual((partial.status_code, partial.json["accepted"], partial.json["failed"]), (200, 1, 1))
        self.assertEqual(failed.status_code, 502)
        self.assertEqual([entry.args[0] for entry in send.call_args_list],
                         ["expired-device", "active-device", "expired-device", "active-device"])

    def test_invalid_shapes_are_rejected(self):
        with patch.object(self.notifications, "header_is_complete", return_value=("token", "customer")):
            for route in ("register", "unregister", "publish"):
                self.assertEqual(self.client.post(f"/notifications/{route}", json=[]).status_code, 400)
            self.assertEqual(self.client.post("/notifications/publish", json={
                "title": "Title", "body": "Body", "toAdmin": "false",
            }).status_code, 400)


if __name__ == "__main__":
    unittest.main()
