import unittest
from unittest.mock import patch

from booking_sandbox import BOOKING_PATH, migrate_booking_layout, sandbox_booking_root


class BookingSandboxLayoutTests(unittest.TestCase):
    def test_move_and_rollback_preserve_booking_and_unrelated_data(self):
        before = {"admin_user": "owner", "chats": {"chat": "message"}, "HairDos": {"style": {}},
                  "booking_ledger": {"reservations": {"booking": {"status": "held"}}},
                  "Appointments": {"paid": {}}, "Bookmarks": {"customer": {"paid": {}}},
                  "BlackListedDates": [0], "refund_requests": ["paid"]}
        migrated = migrate_booking_layout(before)
        self.assertEqual(set(migrated), {BOOKING_PATH, "admin_user", "chats"})
        self.assertEqual(migrated[BOOKING_PATH]["booking_ledger"], before["booking_ledger"])
        self.assertEqual(migrate_booking_layout(migrated, rollback=True), before)
        for data, rollback in ((migrated, False), ({**migrated, "Appointments": {}}, True)):
            with self.assertRaises(ValueError):
                migrate_booking_layout(data, rollback=rollback)

    def test_runtime_fails_closed_until_layout_is_migrated(self):
        with patch("booking_sandbox.db.reference") as reference:
            reference.return_value.child.return_value.get.return_value = None
            with self.assertRaises(ValueError):
                sandbox_booking_root("isolated-app")
            reference.assert_called_once_with(BOOKING_PATH, app="isolated-app")
            reference.return_value.child.return_value.get.return_value = 1
            self.assertIs(sandbox_booking_root("isolated-app"), reference.return_value)
