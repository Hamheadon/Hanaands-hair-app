import copy
import threading
import unittest
from concurrent.futures import ThreadPoolExecutor

from booking_reservations import (
    PaymentMismatch, ReservationConflict, ReservationLedgerError,
    begin_refund, confirm_paid, confirm_refund, prepare_payment, reserve,
)


class TransactionReference:
    def __init__(self, value):
        self.value = value
        self.lock = threading.Lock()

    def transaction(self, update):
        with self.lock:
            self.value = update(copy.deepcopy(self.value))
            return copy.deepcopy(self.value)


class BookingReservationTests(unittest.TestCase):
    def setUp(self):
        self.ref = TransactionReference({"version": 1})

    def test_overlap_idempotency_and_adjacent_times(self):
        first = reserve(self.ref, "a", "customer", "style", 100, 200)
        self.assertEqual(reserve(self.ref, "a", "customer", "style", 100, 200), first)
        with self.assertRaises(ReservationConflict):
            reserve(self.ref, "a", "other", "style", 100, 200)
        with self.assertRaises(ReservationConflict):
            reserve(self.ref, "b", "other", "style", 199, 300)
        reserve(self.ref, "c", "other", "style", 200, 300)
        self.assertEqual(len(self.ref.value["reservations"]), 2)

    def test_simultaneous_overlapping_requests_have_one_winner(self):
        barrier = threading.Barrier(8)

        def book(index):
            barrier.wait(timeout=5)
            try:
                reserve(self.ref, f"booking_{index}", "customer", "style", 100, 200)
                return True
            except ReservationConflict:
                return False

        with ThreadPoolExecutor(max_workers=8) as pool:
            self.assertEqual(sum(pool.map(book, range(8))), 1)

    def test_missing_or_malformed_ledger_fails_closed(self):
        for value in (None, {}, {"version": True}, {"version": 1, "reservations": []},
                      {"version": 1, "reservations": {"a": {"status": "held"}}}):
            with self.subTest(value=value), self.assertRaises(ReservationLedgerError):
                reserve(TransactionReference(value), "new", "customer", "style", 100, 200)

    def test_invalid_input_is_rejected(self):
        for values in (("bad/key", "customer", "style", 100, 200),
                       ("0", "customer", "style", 100, 200),
                       ("a", "customer", "style", True, 200),
                       ("a", "customer", "style", 200, 200)):
            with self.subTest(values=values), self.assertRaises(ValueError):
                reserve(self.ref, *values)

    def test_completed_and_released_records(self):
        reserve(self.ref, "a", "customer", "style", 100, 200)
        self.ref.value["reservations"]["a"]["status"] = "confirmed"
        with self.assertRaises(ReservationConflict):
            reserve(self.ref, "a", "customer", "style", 100, 200)
        with self.assertRaises(ReservationConflict):
            reserve(self.ref, "b", "customer", "style", 150, 250)
        self.ref.value["reservations"]["a"]["status"] = "released"
        reserve(self.ref, "b", "customer", "style", 150, 250)

    def test_paid_confirmation_is_idempotent_and_matches_the_quote(self):
        reserve(self.ref, "a", "customer", "style", 100, 200)
        prepare_payment(self.ref, "a", "acct_new", 1999, False)
        prepare_payment(self.ref, "a", "acct_new", 1999, False)
        session = {
            "id": "cs_123", "payment_intent": "pi_123", "mode": "payment",
            "status": "complete", "payment_status": "paid",
            "client_reference_id": "a", "metadata": {"reservation_id": "a"},
            "amount_total": 1999, "currency": "gbp", "livemode": False,
        }
        for field, value in (
            ("payment_status", "unpaid"), ("status", "open"), ("amount_total", 1998),
            ("amount_total", True), ("currency", "usd"), ("livemode", True),
            ("livemode", 0), ("client_reference_id", "b"), ("payment_intent", None),
            ("metadata", {"reservation_id": "b"}),
        ):
            with self.subTest(field=field, value=value), self.assertRaises(PaymentMismatch):
                confirm_paid(self.ref, "a", "acct_new", {**session, field: value})
        with self.assertRaises(PaymentMismatch):
            confirm_paid(self.ref, "a", "acct_other", session)
        result = confirm_paid(self.ref, "a", "acct_new", session)
        self.assertEqual(result["status"], "confirmed")
        self.assertEqual(confirm_paid(self.ref, "a", "acct_new", session), result)
        with self.assertRaises(PaymentMismatch):
            confirm_paid(self.ref, "a", "acct_new", {**session, "id": "cs_other"})
        with self.assertRaises(ReservationConflict):
            prepare_payment(self.ref, "a", "acct_new", 1999, False)

    def test_payment_quote_is_immutable_and_requires_a_hold(self):
        reserve(self.ref, "a", "customer", "style", 100, 200)
        for amount in (True, 0, -1):
            with self.assertRaises(ValueError):
                prepare_payment(self.ref, "a", "acct_new", amount, False)
        prepare_payment(self.ref, "a", "acct_new", 2000, False)
        with self.assertRaises(ReservationConflict):
            prepare_payment(self.ref, "a", "acct_other", 2000, False)
        self.ref.value["reservations"]["a"]["status"] = "released"
        with self.assertRaises(ReservationConflict):
            prepare_payment(self.ref, "a", "acct_new", 2000, False)

    def test_refund_release_requires_the_verified_full_payment(self):
        reserve(self.ref, "a", "customer", "style", 100, 200)
        prepare_payment(self.ref, "a", "acct_new", 1999, False)
        session = {
            "id": "cs_123", "payment_intent": "pi_123", "mode": "payment",
            "status": "complete", "payment_status": "paid",
            "client_reference_id": "a", "metadata": {"reservation_id": "a"},
            "amount_total": 1999, "currency": "gbp", "livemode": False,
        }
        confirm_paid(self.ref, "a", "acct_new", session)
        refund = {
            "id": "re_123", "status": "succeeded", "payment_intent": "pi_123",
            "amount": 1999, "currency": "gbp", "livemode": False,
            "metadata": {"reservation_id": "a"},
        }
        with self.assertRaises(ReservationConflict):
            confirm_refund(self.ref, "a", "acct_new", refund)
        begin_refund(self.ref, "a")
        begin_refund(self.ref, "a")
        for field, value in (
            ("status", "pending"), ("amount", 1000), ("amount", True),
            ("payment_intent", "pi_other"), ("currency", "usd"),
            ("livemode", True), ("metadata", {"reservation_id": "b"}),
        ):
            with self.subTest(field=field, value=value), self.assertRaises(PaymentMismatch):
                confirm_refund(self.ref, "a", "acct_new", {**refund, field: value})
        with self.assertRaises(PaymentMismatch):
            confirm_refund(self.ref, "a", "acct_wrong", refund)
        with self.assertRaises(ReservationConflict):
            reserve(self.ref, "b", "customer", "style", 150, 250)
        result = confirm_refund(self.ref, "a", "acct_new", refund)
        self.assertEqual(result["status"], "released")
        self.assertEqual(confirm_refund(self.ref, "a", "acct_new", refund), result)
        self.assertEqual(confirm_paid(self.ref, "a", "acct_new", session), result)
        with self.assertRaises(PaymentMismatch):
            confirm_refund(self.ref, "a", "acct_new", {**refund, "id": "re_other"})
        reserve(self.ref, "b", "customer", "style", 150, 250)


if __name__ == "__main__":
    unittest.main()
