import os
import threading
import unittest
import uuid
import time
from concurrent.futures import ThreadPoolExecutor
from unittest.mock import patch

import stripe

from booking_checkout import apply_checkout, refund_booking, start_checkout
from booking_reservations import ReservationConflict, confirm_paid, prepare_payment, reserve
from refund_requests import add_refund_request


@unittest.skipUnless(os.environ.get("BOOKING_EMULATOR_TESTS") == "1", "Firebase emulator test not requested")
class BookingEmulatorTests(unittest.TestCase):
    def test_checkout_retry_confirmation_and_refund_keep_projections_consistent(self):
        if os.environ.get("FIREBASE_DATABASE_EMULATOR_HOST") != "127.0.0.1:29091":
            self.fail("Refusing to run without the local Firebase emulator")
        import firebase_admin
        from firebase_admin import db

        app = firebase_admin.initialize_app(options={
            "databaseURL": "https://demo-hair-security-default-rtdb.firebaseio.com",
            "projectId": "demo-hair-security",
        }, name=f"checkout-test-{uuid.uuid4().hex}")
        root = db.reference(f"checkout-tests/{uuid.uuid4().hex}", app=app)
        try:
            root.set({"HairDos": {"style": {"Name": "Style", "Duration": 60, "Price": 20}}})
            request_id = str(uuid.uuid4())
            booking_id = f"booking-{request_id}"
            start = int(time.time()) + 3600
            booking = {"CustomerID": "customer", "HairDoID": "style", "StartTime": start, "PricePaid": 1}
            params = (root, "owner", "customer", booking, request_id, "acct_new", "https://example.invalid", False)
            session = {
                "id": "cs_test", "status": "open", "payment_status": "unpaid",
                "url": "https://checkout.stripe.com/example", "mode": "payment",
                "client_reference_id": booking_id, "metadata": {"reservation_id": booking_id},
                "livemode": False, "amount_total": 2000, "currency": "gbp",
            }
            opened = stripe.checkout.Session.construct_from(session, None)
            with patch.object(stripe.checkout.Session, "create", side_effect=[ConnectionError(), opened]) as create, \
                 patch.object(stripe.checkout.Session, "retrieve", return_value=opened):
                with self.assertRaises(ConnectionError):
                    start_checkout(*params)
                self.assertEqual(start_checkout(*params)["status"], "held")
                self.assertEqual(create.call_args_list[0], create.call_args_list[1])
                self.assertEqual(create.call_args.kwargs["allowed_payment_method_types"], ["card"])
                self.assertNotIn("payment_method_types", create.call_args.kwargs)
                self.assertEqual(create.call_args.kwargs["line_items"][0]["price_data"]["unit_amount"], 2000)
                self.assertEqual(start_checkout(*params)["status"], "held")
                self.assertEqual(create.call_count, 2)
            paid = {**session, "status": "complete", "payment_status": "paid", "payment_intent": "pi_test"}
            apply_checkout(root, "owner", "acct_new", paid)
            root.child(f"Bookmarks/customer/{booking_id}/HasBeenAddedToCalendar").set(True)
            apply_checkout(root, "owner", "acct_new", paid)
            self.assertTrue(root.child(f"Bookmarks/customer/{booking_id}/HasBeenAddedToCalendar").get())
            self.assertEqual(root.child(f"Appointments/{booking_id}/PricePaid").get(), 20)
            self.assertIsNotNone(root.child(f"Bookmarks/owner/{booking_id}").get())
            root.child("refund_requests").set([booking_id])
            refund = {"id": "re_test", "status": "succeeded", "payment_intent": "pi_test",
                      "amount": 2000, "currency": "gbp", "metadata": {"reservation_id": booking_id}}
            with patch.object(stripe.Refund, "create",
                              return_value=stripe.Refund.construct_from(refund, None)) as create_refund:
                self.assertTrue(refund_booking(root, "owner", booking_id, False))
                self.assertTrue(refund_booking(root, "owner", booking_id, False))
                create_refund.assert_called_once()
            apply_checkout(root, "owner", "acct_new", paid)
            self.assertIsNone(root.child(f"Appointments/{booking_id}").get())
            self.assertIsNone(root.child(f"Bookmarks/customer/{booking_id}").get())
            self.assertEqual(root.child(f"booking_ledger/reservations/{booking_id}/refund/refund_id").get(), "re_test")
        finally:
            root.delete()
            firebase_admin.delete_app(app)

    def test_conflicting_transactions_across_clients(self):
        if os.environ.get("FIREBASE_DATABASE_EMULATOR_HOST") != "127.0.0.1:29091":
            self.fail("Refusing to run without the local Firebase emulator")
        import firebase_admin
        from firebase_admin import db

        app = firebase_admin.initialize_app(options={
            "databaseURL": "https://demo-hair-security-default-rtdb.firebaseio.com",
            "projectId": "demo-hair-security",
        }, name=f"reservation-test-{uuid.uuid4().hex}")
        reference = db.reference(f"reservation-tests/{uuid.uuid4().hex}", app=app)
        try:
            reference.set({"version": 1})
            barrier = threading.Barrier(4)

            def book(index):
                barrier.wait(timeout=10)
                try:
                    reserve(reference, f"booking_{index}", "customer", "style", 100, 200)
                    return True
                except ReservationConflict:
                    return False

            with ThreadPoolExecutor(max_workers=4) as pool:
                self.assertEqual(sum(pool.map(book, range(4))), 1)
            self.assertEqual(len(reference.get()["reservations"]), 1)
        finally:
            reference.delete()
            firebase_admin.delete_app(app)

    def test_refund_requests_survive_real_transaction_contention(self):
        if os.environ.get("FIREBASE_DATABASE_EMULATOR_HOST") != "127.0.0.1:29091":
            self.fail("Refusing to run without the local Firebase emulator")
        import firebase_admin
        from firebase_admin import db

        app = firebase_admin.initialize_app(options={
            "databaseURL": "https://demo-hair-security-default-rtdb.firebaseio.com",
            "projectId": "demo-hair-security",
        }, name=f"refund-test-{uuid.uuid4().hex}")
        reference = db.reference(f"refund-tests/{uuid.uuid4().hex}", app=app)
        try:
            barrier = threading.Barrier(4)

            def submit(index):
                barrier.wait(timeout=10)
                add_refund_request(reference, f"booking_{index}")

            with ThreadPoolExecutor(max_workers=4) as pool:
                list(pool.map(submit, range(4)))
            self.assertEqual(set(reference.get()), {f"booking_{i}" for i in range(4)})
        finally:
            reference.delete()
            firebase_admin.delete_app(app)

    def test_duplicate_payment_confirmations_are_idempotent(self):
        if os.environ.get("FIREBASE_DATABASE_EMULATOR_HOST") != "127.0.0.1:29091":
            self.fail("Refusing to run without the local Firebase emulator")
        import firebase_admin
        from firebase_admin import db

        app = firebase_admin.initialize_app(options={
            "databaseURL": "https://demo-hair-security-default-rtdb.firebaseio.com",
            "projectId": "demo-hair-security",
        }, name=f"payment-test-{uuid.uuid4().hex}")
        reference = db.reference(f"payment-tests/{uuid.uuid4().hex}", app=app)
        try:
            reference.set({"version": 1})
            reserve(reference, "booking", "customer", "style", 100, 200)
            prepare_payment(reference, "booking", "acct_new", 1200, False)
            session = {
                "id": "cs_123", "payment_intent": "pi_123", "mode": "payment",
                "status": "complete", "payment_status": "paid",
                "client_reference_id": "booking", "metadata": {"reservation_id": "booking"},
                "amount_total": 1200, "currency": "gbp", "livemode": False,
            }
            barrier = threading.Barrier(4)

            def confirm(_):
                barrier.wait(timeout=10)
                return confirm_paid(reference, "booking", "acct_new", session)

            with ThreadPoolExecutor(max_workers=4) as pool:
                results = list(pool.map(confirm, range(4)))
            self.assertTrue(all(result == results[0] for result in results))
            self.assertEqual(reference.get()["reservations"]["booking"]["status"], "confirmed")
        finally:
            reference.delete()
            firebase_admin.delete_app(app)
