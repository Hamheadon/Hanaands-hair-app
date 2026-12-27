import importlib
import json
import sys
import types
import unittest
from unittest.mock import MagicMock, patch

import stripe
from flask import Flask


class AppointmentSecurityTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        module = types.ModuleType("db_client")
        module.db = MagicMock()
        module.stripe = stripe
        module.firebase_auth = MagicMock()
        module.server_user = {"idToken": "backend-token"}
        module.APP_OWNER_UID = "owner"
        module.CONNECT_ACCOUNT_ID = "test-connected-account"
        module.send_to_device = MagicMock()
        cls.modules_patch = patch.dict(sys.modules, {"db_client": module})
        cls.modules_patch.start()
        cls.appointments = importlib.import_module("appointments")
        app = Flask(__name__)
        app.register_blueprint(cls.appointments.appointment_view, url_prefix="/appointments")
        app.register_blueprint(cls.appointments.sandbox_view, url_prefix="/booking-sandbox/appointments")
        cls.client = app.test_client()

    @classmethod
    def tearDownClass(cls):
        sys.modules.pop("appointments", None)
        sys.modules.pop("onboarding", None)
        cls.modules_patch.stop()

    def test_availability_requires_authentication_and_only_returns_overlapping_times(self):
        with patch.object(self.appointments, "header_is_complete", return_value=False):
            self.assertEqual(self.client.get("/appointments/availability?start=100&end=200").status_code, 401)
        db = MagicMock()
        query = db.child.return_value.order_by_child.return_value.end_at.return_value
        query.get.return_value.val.return_value = {
            "before": {"StartTime": 10, "EndTime": 100, "CustomerID": "private"},
            "overlap": {"StartTime": 90, "EndTime": 110, "CustomerID": "private"},
            "inside": {"StartTime": 150.0, "EndTime": 180.0, "CustomerID": "private"},
        }
        with patch.object(self.appointments, "header_is_complete", return_value=("token", "customer")), \
             patch.object(self.appointments, "db", db):
            response = self.client.get("/appointments/availability?start=100&end=200")
            self.assertEqual(response.status_code, 200)
            self.assertEqual(response.json, {"slots": [{"start": 90, "end": 110}, {"start": 150, "end": 180}]})
            query.get.assert_called_once_with(token="backend-token")
            for params in ("", "?start=bad&end=200", "?start=200&end=100", "?start=0&end=172801"):
                self.assertEqual(self.client.get("/appointments/availability" + params).status_code, 400)
            query.get.return_value.val.return_value = {"bad": {"StartTime": 90}}
            self.assertEqual(self.client.get("/appointments/availability?start=100&end=200").status_code, 503)

    def test_checkout_is_disabled_until_payment_reconciliation_is_ready(self):
        with patch.object(self.appointments, "header_is_complete", return_value=("token", "customer")), \
             patch.object(stripe.checkout.Session, "create") as create:
            response = self.client.post("/appointments/", json={"appointment": {}})
        self.assertEqual(response.status_code, 503)
        self.assertEqual(response.json["error"], "Appointment payments are temporarily unavailable")
        create.assert_not_called()

    def test_calendar_closures_require_owner_for_atomic_block_edit_and_reopen(self):
        path = "/appointments/closures"
        legacy_ticks = (self.appointments.date(2000, 1, 2).toordinal() - 1) * 864_000_000_000
        snapshot = {"Appointments": {"retained": {}}, "BlackListedDates": [legacy_ticks]}
        expected_ticks = (self.appointments.date(2099, 8, 22).toordinal() - 1) * 864_000_000_000
        with patch.object(self.appointments, "header_is_complete", return_value=False) as auth, \
                patch.object(self.appointments, "is_verified_owner", return_value=False) as owner, \
                patch.object(self.appointments.admin_db, "reference") as db:
            self.assertEqual(self.client.get(path).status_code, 401)
            auth.return_value = ("token", "owner")
            body = {"date": "2099-08-22", "reason": " Training "}
            self.assertEqual(self.client.post(path, json=body).status_code, 403)
            db.assert_not_called()
            owner.return_value = True
            transaction = db.return_value.transaction
            transaction.side_effect = lambda update: update(snapshot)
            self.assertEqual(self.client.post(path, json={"date": "2099-08-22", "reason": " "}).status_code, 400)
            transaction.assert_not_called()
            self.assertEqual(self.client.post(path, json=body).json, {"saved": True})
            self.assertEqual(snapshot["BlackListedDates"], [legacy_ticks, expected_ticks])
            self.assertEqual(snapshot["calendar_closure_reasons"], {"2099-08-22": "Training"})
            self.assertEqual(self.client.post(path, json={**body, "reason": "Maintenance"}).json, {"saved": True})
            blocked, reasons = MagicMock(), MagicMock()
            blocked.get.return_value = snapshot["BlackListedDates"]
            reasons.get.return_value = snapshot["calendar_closure_reasons"]
            with patch.object(self.appointments.admin_db, "reference", side_effect=[blocked, reasons]):
                self.assertEqual(self.client.get(path).json, {"closures": {"2099-08-22": "Maintenance"}})
            self.assertEqual(self.client.post(path, json={**body, "reason": None}).json, {"saved": True})
            self.assertEqual(snapshot["BlackListedDates"], [legacy_ticks])
            self.assertEqual(snapshot["calendar_closure_reasons"], {})
            self.assertEqual(snapshot["Appointments"], {"retained": {}})

    def test_webhook_rejects_bad_signatures_and_retries_failed_processing(self):
        secret = "whsec_fixture"
        event = {"id": "evt_fixture", "object": "event", "type": "checkout.session.completed",
                 "livemode": False, "data": {"object": {}}}
        payload = json.dumps(event)
        signature = stripe.WebhookSignature.generate_signature_header(payload, secret)
        headers = {"Stripe-Signature": signature}
        with patch.dict("os.environ", {"STRIPE_WEBHOOK_SECRET": secret}), \
             patch.object(self.appointments, "sandbox_configured", return_value=True), \
             patch.object(self.appointments, "sandbox_app") as sandbox, \
             patch.object(self.appointments, "sandbox_owner", return_value="sandbox-owner"), \
             patch.object(self.appointments, "sandbox_booking_root") as reference, \
             patch.object(self.appointments, "handle_event", side_effect=[ConnectionError(), None]) as handle:
            path = "/appointments/stripe_webhook"
            self.assertEqual(self.client.post(path, data=payload + " ", headers=headers).status_code, 400)
            handle.assert_not_called()
            self.assertEqual(self.client.post(path, data=payload, headers=headers).status_code, 503)
            self.assertEqual(self.client.post(path, data=payload, headers=headers).status_code, 204)
            reference.assert_called_with(sandbox.return_value)
            handle.assert_called_with(reference.return_value, "sandbox-owner", event)

    def test_sandbox_checkout_uses_only_sandbox_identity_and_database(self):
        body = {"appointment": {}, "request_id": "test"}
        with patch.dict("os.environ", {"BOOKING_SANDBOX_CUSTOMER_UID": "unrelated"}), \
             patch.object(self.appointments, "checkout_enabled", return_value=True), \
             patch.object(self.appointments, "sandbox_app") as sandbox, \
             patch.object(self.appointments, "header_is_complete", return_value=("token", "customer")) as auth, \
             patch.object(self.appointments, "sandbox_owner", return_value="sandbox-owner"), \
             patch.object(self.appointments, "sandbox_account", return_value="acct_test"), \
             patch.object(self.appointments, "onboarding_base_url", return_value="https://example.invalid"), \
             patch.object(self.appointments, "sandbox_booking_root") as reference, \
             patch.object(self.appointments, "start_checkout", return_value={"status": "held"}) as start:
            self.appointments.firebase_auth.verify_id_token.return_value = {"firebase": {"sign_in_provider": "password"}}
            self.assertEqual(self.client.post("/appointments/", json=body).status_code, 503)
            self.assertEqual(self.client.post("/booking-sandbox/appointments/", json=body).status_code, 403)
            start.assert_not_called()
            with patch.dict("os.environ", {"BOOKING_SANDBOX_CUSTOMER_UID": "customer"}):
                self.assertEqual(self.client.post("/booking-sandbox/appointments/", json=body).status_code, 200)
            auth.assert_called_with(unittest.mock.ANY, app=sandbox.return_value)
            reference.assert_called_once_with(sandbox.return_value)
            start.assert_called_once_with(reference.return_value, "sandbox-owner", "customer", {}, "test",
                                          "acct_test", "https://example.invalid", False)

    def test_sandbox_availability_reads_only_the_isolated_database_for_the_enrolled_customer(self):
        path = "/booking-sandbox/appointments/availability?start=100&end=200"
        reads = {"Appointments": {"sample": {"StartTime": 120, "EndTime": 150, "CustomerID": "private"}},
                 "BlackListedDates": [864000000000]}
        with patch.dict("os.environ", {"BOOKING_SANDBOX_CUSTOMER_UID": "customer"}), \
             patch.object(self.appointments, "checkout_enabled", return_value=True), \
             patch.object(self.appointments, "sandbox_app") as sandbox, \
             patch.object(self.appointments, "header_is_complete", return_value=("token", "unrelated")) as auth, \
             patch.object(self.appointments, "sandbox_booking_root") as reference:
            self.assertEqual(self.client.get(path).status_code, 403)
            reference.assert_not_called()
            auth.return_value = ("token", "customer")
            reference.return_value.get.return_value = reads
            response = self.client.get(path)
            self.assertEqual(response.status_code, 200)
            self.assertEqual(response.json,
                             {"slots": [{"start": 120, "end": 150}], "blocked_dates": [864000000000]})
            reference.assert_called_once_with(sandbox.return_value)

    def test_direct_refund_is_disabled_without_mutating_provider(self):
        with patch.object(self.appointments, "header_is_complete", return_value=("token", "customer")), \
             patch.object(stripe.Refund, "create") as refund:
            self.assertEqual(self.client.get("/appointments/refund/booking").status_code, 503)
            refund.assert_not_called()

    def test_refund_request_withdrawal_is_owner_scoped_and_idempotent(self):
            path = "/appointments/retract_refund_request/booking"
            snapshot = {
                "Appointments": {"booking": {"CustomerID": "customer"}},
                "refund_requests": ["booking", "another", "booking"],
            }
            with patch.object(self.appointments, "header_is_complete", return_value=False) as auth, \
                    patch.object(self.appointments.admin_db, "reference") as db, \
                    patch.object(stripe.Refund, "create") as refund:
                self.assertEqual(self.client.post(path).status_code, 401)
                db.assert_not_called()
                db.return_value.transaction.side_effect = lambda update: update(snapshot)
                auth.return_value = ("token", "another-customer")
                self.assertEqual(self.client.post(path).status_code, 403)
                self.assertEqual(snapshot["refund_requests"], ["booking", "another", "booking"])
                auth.return_value = ("token", "customer")
                self.assertEqual(self.client.post(path).status_code, 200)
                self.assertEqual(self.client.post(path).status_code, 200)
                self.assertEqual(snapshot["refund_requests"], ["another"])
                self.assertEqual(self.client.post("/appointments/retract_refund_request/missing").status_code, 404)
                self.assertEqual(snapshot["Appointments"], {"booking": {"CustomerID": "customer"}})
                refund.assert_not_called()

    def test_admin_refund_requires_owner_and_is_disabled_until_safe(self):
        with patch.object(self.appointments, "header_is_complete", return_value=("token", "customer")):
            self.assertEqual(self.client.post("/appointments/issue_refund/booking").status_code, 403)
        with patch.object(self.appointments, "header_is_complete", return_value=("token", "owner")), \
             patch.object(self.appointments, "is_verified_owner", return_value=True), \
             patch.object(stripe.Refund, "create") as refund:
            self.assertEqual(self.client.post("/appointments/issue_refund/booking").status_code, 503)
            refund.assert_not_called()

    def test_refund_request_requires_appointment_ownership(self):
        db = MagicMock()
        db.child.return_value.child.return_value.get.return_value.val.return_value = {"CustomerID": "victim"}
        with patch.object(self.appointments, "db", db), \
             patch.object(self.appointments, "header_is_complete", return_value=("token", "customer")):
            self.assertEqual(self.client.post("/appointments/request_refund/booking").status_code, 403)

    def test_refund_request_is_saved_before_notification_and_retry_is_explicit(self):
        db = MagicMock()
        db.child.return_value.child.return_value.get.return_value.val.return_value = {
            "CustomerID": "customer", "HairDoID": "style",
        }
        with patch.object(self.appointments, "db", db), \
             patch.object(self.appointments, "header_is_complete", return_value=("token", "customer")), \
             patch.object(self.appointments.admin_db, "reference") as reference, \
             patch.object(self.appointments, "add_refund_request") as save:
            db.child.return_value.child.return_value.child.return_value.get.side_effect = RuntimeError("offline")
            response = self.client.post("/appointments/request_refund/booking")
            self.assertEqual(response.status_code, 200)
            self.assertIn("notification could not be sent", response.json["message"])
            save.assert_called_once_with(reference.return_value, "booking")
            save.side_effect = self.appointments.DuplicateRefundRequest()
            duplicate = self.client.post("/appointments/request_refund/booking")
            self.assertEqual(duplicate.status_code, 200)
            self.assertIn("already been submitted", duplicate.json["message"])


if __name__ == "__main__":
    unittest.main()
