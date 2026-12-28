import importlib
import sys
import types
import unittest
from unittest.mock import MagicMock, call, patch

from flask import Blueprint


class SocketSecurityTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        db_module = types.ModuleType("db_client")
        db_module.db = MagicMock()
        db_module.db.child.return_value.get.return_value.val.return_value = None
        db_module.firebase_auth = MagicMock()
        db_module.APP_OWNER_UID = "owner"
        db_module.firebaseConfig = {"apiKey": "test"}
        db_module.server_user = {"idToken": "backend-token", "localId": "backend"}
        cls.db_module = db_module
        modules = {"db_client": db_module}
        for module_name, blueprint_name in (
            ("appointments", "appointment_view"),
            ("notifications", "notif_view"),
            ("accounts", "account_view"),
            ("onboarding", "onboarding_view"),
        ):
            module = types.ModuleType(module_name)
            setattr(module, blueprint_name, Blueprint(module_name, module_name))
            modules[module_name] = module
        modules["appointments"].sandbox_view = Blueprint("booking_sandbox", "appointments")
        cls.modules_patch = patch.dict(sys.modules, modules)
        cls.modules_patch.start()
        cls.server = importlib.import_module("main")

    @classmethod
    def tearDownClass(cls):
        sys.modules.pop("main", None)
        cls.modules_patch.stop()

    def setUp(self):
        self.server.online_users.clear()
        self.server.socket_users.clear()
        self.server.socket_auth_tokens.clear()
        self.db_module.db.reset_mock()
        self.db_module.firebase_auth.reset_mock()
        self.db_module.firebase_auth.verify_id_token.side_effect = lambda token, **kwargs: {"uid": token}
        owner_patch = patch.object(self.server, "is_verified_owner",
                                   side_effect=lambda token, uid, owner: bool(token) and uid == owner)
        owner_patch.start()
        self.addCleanup(owner_patch.stop)
        self.clients = []

    def tearDown(self):
        for client in self.clients:
            if client.is_connected():
                client.disconnect()

    def connect(self, uid, token=None):
        client = self.server.socketIO.test_client(self.server.app)
        self.clients.append(client)
        client.emit("fb_auth", {"user_id": uid, "token": token or uid})
        return client

    def test_authentication_rejects_mismatched_firebase_identity(self):
        client = self.connect("victim", token="attacker")
        self.assertNotIn("victim", self.server.online_users)
        if client.is_connected():
            received = client.get_received()
            self.assertFalse(any(item["args"][0].get("status") == "success" for item in received))

    def test_owner_socket_requires_admin_claim(self):
        with patch.object(self.server, "is_verified_owner", return_value=False):
            owner = self.connect("owner")
        self.assertFalse(owner.is_connected())
        self.assertNotIn("owner", self.server.online_users)

    def test_customer_socket_checks_revocation_during_authentication_and_delivery(self):
        customer = self.connect("customer")
        self.db_module.firebase_auth.verify_id_token.assert_called_with("customer", check_revoked=True)
        customer.get_received()
        owner = self.connect("owner")
        owner.get_received()
        chat_field = self.db_module.db.child.return_value.child.return_value.child.return_value
        chat_field.get.return_value.val.return_value = "customer"
        message = {"messageID": "m1", "senderID": "owner", "chatID": "chat-1"}
        chat_field.child.return_value.get.return_value.val.return_value = message
        self.db_module.firebase_auth.verify_id_token.side_effect = ValueError("revoked")
        result = owner.emit("chat_message", {
            "sender_id": "owner", "target_user": "customer", "chatID": "chat-1", "message": message,
        }, callback=True)
        self.assertEqual(result["status"], "offline")
        self.assertEqual(customer.get_received(), [])
        result = customer.emit("chat_message", {
            "sender_id": "customer", "target_user": "admin", "chatID": "chat-1",
            "message": {"messageID": "m2"},
        }, callback=True)
        self.assertIn("error", result)

    def test_revoked_owner_socket_cannot_receive_chat(self):
        chat_field = self.db_module.db.child.return_value.child.return_value.child.return_value
        chat_field.get.return_value.val.return_value = "customer"
        message = {"messageID": "m1", "senderID": "customer", "chatID": "chat-1"}
        chat_field.child.return_value.get.return_value.val.return_value = message
        owner = self.connect("owner")
        customer = self.connect("customer")
        owner.get_received()
        customer.get_received()
        with patch.object(self.server, "is_verified_owner", return_value=False):
            result = customer.emit("chat_message", {
                "sender_id": "customer", "target_user": "admin", "chatID": "chat-1", "message": message,
            }, callback=True)
        self.assertEqual(result["status"], "offline")
        self.assertEqual(owner.get_received(), [])

    def test_chat_goes_only_to_the_authenticated_conversation_recipient(self):
        db = self.db_module.db
        customer_id = db.child.return_value.child.return_value.child.return_value
        customer_id.get.return_value.val.return_value = "customer"
        message = {"messageID": "message-1", "senderID": "customer", "chatID": "chat-1", "text": "hello"}
        customer_id.child.return_value.get.return_value.val.return_value = message
        owner = self.connect("owner")
        customer = self.connect("customer")
        observer = self.connect("observer")
        for client in (owner, customer, observer):
            client.get_received()

        db.reset_mock()
        customer.emit("chat_message", {
            "sender_id": "customer", "target_user": "admin", "chatID": "chat-1", "message": message,
        })

        owner_events = owner.get_received()
        self.assertEqual(len(owner_events), 1)
        self.assertEqual(owner_events[0]["name"], "owner")
        self.assertEqual(owner_events[0]["args"][0]["message"], message)
        self.assertEqual(db.child.call_args_list, [call("chats"), call("chats")])
        self.assertEqual(observer.get_received(), [])
        self.assertEqual(customer.get_received(), [])

    def test_unauthenticated_or_spoofed_chat_is_not_delivered(self):
        owner = self.connect("owner")
        customer = self.connect("customer")
        stranger = self.server.socketIO.test_client(self.server.app)
        self.clients.append(stranger)
        owner.get_received()
        customer.get_received()
        payload = {
            "sender_id": "customer", "target_user": "admin", "chatID": "chat-1",
            "message": {"messageID": "message-1", "senderID": "customer", "chatID": "chat-1"},
        }
        stranger.emit("chat_message", payload)
        payload["sender_id"] = "other"
        customer.emit("chat_message", payload)
        self.assertEqual(owner.get_received(), [])

    def test_saved_messages_sync_to_other_devices_of_either_sender(self):
        chat_field = self.db_module.db.child.return_value.child.return_value.child.return_value
        chat_field.get.return_value.val.return_value = "customer"
        devices = {uid: [self.connect(uid), self.connect(uid)] for uid in ("owner", "customer")}
        for pair in devices.values():
            for client in pair:
                client.get_received()

        for sender, recipient in (("owner", "customer"), ("customer", "owner")):
            with self.subTest(sender=sender):
                message = {"messageID": "m-" + sender, "senderID": sender, "chatID": "chat-1", "text": "saved"}
                chat_field.child.return_value.get.return_value.val.return_value = message
                origin, sibling = devices[sender]
                result = origin.emit("chat_message", {
                    "sender_id": sender, "target_user": recipient, "chatID": "chat-1",
                    "message": {**message, "text": "not the saved body"},
                }, callback=True)
                self.assertEqual(result["status"], "delivered")
                self.assertEqual(origin.get_received(), [])
                for uid, client in [(sender, sibling), *((recipient, client) for client in devices[recipient])]:
                    events = client.get_received()
                    self.assertEqual(len(events), 1)
                    self.assertEqual(events[0]["name"], uid)
                    self.assertEqual(events[0]["args"][0]["message"], message)

        for client in devices["customer"]:
            client.disconnect()
        origin, sibling = devices["owner"]
        message = {"messageID": "m-offline", "senderID": "owner", "chatID": "chat-1"}
        chat_field.child.return_value.get.return_value.val.return_value = message
        result = origin.emit("chat_message", {
            "sender_id": "owner", "target_user": "customer", "chatID": "chat-1", "message": message,
        }, callback=True)
        self.assertEqual(result["status"], "offline")
        self.assertEqual(origin.get_received(), [])
        self.assertEqual([event["args"][0]["message"] for event in sibling.get_received()], [message])

    def test_chat_rejects_nonparticipants_and_unverified_stored_messages(self):
        db = self.db_module.db
        chat_field = db.child.return_value.child.return_value.child.return_value
        chat_field.get.return_value.val.return_value = "other-customer"
        chat_field.child.return_value.get.return_value.val.return_value = {
            "messageID": "message-1", "senderID": "other-customer", "chatID": "chat-1",
        }
        owner = self.connect("owner")
        customer = self.connect("customer")
        owner.get_received()
        customer.get_received()
        payload = {
            "sender_id": "customer", "target_user": "admin", "chatID": "chat-1",
            "message": {"messageID": "message-1", "senderID": "customer", "chatID": "chat-1"},
        }
        customer.emit("chat_message", payload)
        chat_field.get.return_value.val.return_value = "customer"
        customer.emit("chat_message", payload)
        self.assertEqual(owner.get_received(), [])

    def test_authentication_response_is_not_broadcast(self):
        observer = self.connect("observer")
        observer.get_received()
        customer = self.connect("customer")
        self.assertEqual(observer.get_received(), [])
        self.assertEqual(customer.get_received()[0]["args"][0]["status"], "success")

    def test_appointment_notification_requires_backend_identity_and_matching_appointment(self):
        customer = self.connect("customer")
        observer = self.connect("observer")
        customer.get_received()
        observer.get_received()
        http = self.server.app.test_client()
        payload = {"new_appointment_id": "booking", "user_id": "customer", "extra": "ignored"}
        appointment = self.db_module.db.child.return_value.child.return_value.get.return_value
        appointment.val.return_value = {"CustomerID": "customer"}

        with patch.object(self.server, "header_is_complete", return_value=False):
            self.assertEqual(http.post("/new_appointment", json=payload).status_code, 401)
        with patch.object(self.server, "header_is_complete", return_value=("token", "customer")):
            self.assertEqual(http.post("/new_appointment", json=payload).status_code, 403)
        with patch.object(self.server, "header_is_complete", return_value=("token", "backend")):
            self.assertEqual(http.post("/new_appointment", json={"user_id": "customer"}).status_code, 400)
            appointment.val.return_value = {"CustomerID": "someone-else"}
            self.assertEqual(http.post("/new_appointment", json=payload).status_code, 404)
            self.assertEqual(customer.get_received(), [])
            appointment.val.return_value = {"CustomerID": "customer"}
            self.assertEqual(http.post("/new_appointment", json=payload).status_code, 201)
        received = customer.get_received()
        self.assertEqual(len(received), 1)
        self.assertEqual(received[0]["args"][0]["data"], {
            "new_appointment_id": "booking", "user_id": "customer",
        })
        self.assertEqual(observer.get_received(), [])


if __name__ == "__main__":
    unittest.main()
