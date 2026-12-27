import json
import unittest
from unittest.mock import patch

import stripe

from booking_reservations import PaymentMismatch, prepare_payment, reserve
from booking_webhooks import reconcile_checkout_event


class Reference:
    def __init__(self):
        self.value = {"version": 1}

    def transaction(self, update):
        self.value = update(self.value)
        return self.value


class BookingWebhookTests(unittest.TestCase):
    def setUp(self):
        self.reference = Reference()
        reserve(self.reference, "booking", "customer", "style", 100, 200)
        prepare_payment(self.reference, "booking", "acct_new", 1200, False)
        self.secret = "whsec_test_only"
        self.event = {
            "id": "evt_test", "object": "event", "type": "checkout.session.completed",
            "account": "acct_new", "livemode": False,
            "data": {"object": {"id": "cs_123", "object": "checkout.session"}},
        }
        self.session = {
            "id": "cs_123", "object": "checkout.session", "payment_intent": "pi_123",
            "mode": "payment", "status": "complete", "payment_status": "paid",
            "client_reference_id": "booking", "metadata": {"reservation_id": "booking"},
            "amount_total": 1200, "currency": "gbp", "livemode": False,
        }

    def invoke(self, event=None, session=None):
        payload = json.dumps(event or self.event)
        signature = stripe.WebhookSignature.generate_signature_header(payload, self.secret)
        retrieved = stripe.checkout.Session.construct_from(session or self.session, None)
        with patch.object(stripe.checkout.Session, "retrieve", return_value=retrieved) as retrieve:
            result = reconcile_checkout_event(self.reference, payload, signature, self.secret)
            retrieve.assert_called_once_with("cs_123", stripe_account=(event or self.event)["account"])
            return result

    def test_signature_is_verified_and_redelivery_is_idempotent(self):
        result = self.invoke()
        self.assertEqual(result["status"], "confirmed")
        self.assertEqual(self.invoke(), result)
        payload = json.dumps(self.event)
        signature = stripe.WebhookSignature.generate_signature_header(payload, self.secret)
        with patch.object(stripe.checkout.Session, "retrieve") as retrieve, \
             self.assertRaises(stripe.error.SignatureVerificationError):
            reconcile_checkout_event(self.reference, payload + " ", signature, self.secret)
        retrieve.assert_not_called()

    def test_incomplete_or_mismatched_provider_state_never_confirms(self):
        for session in (
            {**self.session, "payment_status": "unpaid"},
            {**self.session, "amount_total": 1},
            {**self.session, "livemode": True},
            {**self.session, "id": "cs_other"},
        ):
            with self.subTest(session=session), self.assertRaises(PaymentMismatch):
                self.invoke(session=session)
        with self.assertRaises(PaymentMismatch):
            self.invoke(event={**self.event, "account": "acct_wrong"})
        self.assertEqual(self.reference.value["reservations"]["booking"]["status"], "held")

    def test_invalid_or_unrelated_events_do_not_fetch_checkout(self):
        for event in (
            {**self.event, "type": "charge.succeeded"},
            {**self.event, "account": None},
        ):
            payload = json.dumps(event)
            signature = stripe.WebhookSignature.generate_signature_header(payload, self.secret)
            with self.subTest(event=event), patch.object(stripe.checkout.Session, "retrieve") as retrieve:
                with self.assertRaises((ValueError, PaymentMismatch)):
                    reconcile_checkout_event(self.reference, payload, signature, self.secret)
                retrieve.assert_not_called()
