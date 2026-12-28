import importlib
import sys
import types
import unittest
from unittest.mock import MagicMock, patch

import stripe
from flask import Flask


class TransactionReportTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        db_module = types.ModuleType("db_client")
        db_module.stripe = stripe
        db_module.APP_OWNER_UID = "owner"
        onboarding_module = types.ModuleType("onboarding")
        onboarding_module.get_checkout_account = MagicMock(return_value="acct_active")
        cls.modules_patch = patch.dict(sys.modules, {
            "db_client": db_module,
            "onboarding": onboarding_module,
        })
        cls.modules_patch.start()
        cls.reports = importlib.import_module("reports")
        app = Flask(__name__)
        app.register_blueprint(cls.reports.reports_view, url_prefix="/reports")
        cls.client = app.test_client()

    @classmethod
    def tearDownClass(cls):
        sys.modules.pop("reports", None)
        cls.modules_patch.stop()

    def setUp(self):
        owner_patch = patch.object(self.reports, "is_verified_owner",
                                   side_effect=lambda token, uid, owner: uid == owner)
        owner_patch.start()
        self.addCleanup(owner_patch.stop)
        self.list_patch = patch.object(stripe.BalanceTransaction, "list")
        self.transaction_list = self.list_patch.start()
        self.addCleanup(self.list_patch.stop)

    def test_only_owner_can_export_transactions(self):
        with patch.object(self.reports, "header_is_complete", return_value=("token", "customer")):
            response = self.client.get("/reports/transactions?start=2026-01-01&end=2026-01-31")
        self.assertEqual(response.status_code, 403)
        self.transaction_list.assert_not_called()

    def test_exports_date_range_as_csv(self):
        self.transaction_list.return_value.auto_paging_iter.return_value = iter([{
            "id": "txn_1", "created": 1767225600, "type": "charge", "source": "ch_1",
            "status": "available", "currency": "gbp", "amount": 2500, "fee": 75,
            "net": 2425, "available_on": 1767312000,
        }])
        with patch.object(self.reports, "header_is_complete", return_value=("token", "owner")):
            response = self.client.get("/reports/transactions?start=2026-01-01&end=2026-01-31")
        self.assertEqual(response.status_code, 200)
        self.assertEqual(response.content_type, "text/csv; charset=utf-8")
        self.assertIn("hauseofh-transactions-2026-01-01-2026-01-31.csv",
                      response.headers["Content-Disposition"])
        self.assertIn("txn_1", response.text)
        self.assertIn("2500", response.text)
        kwargs = self.transaction_list.call_args.kwargs
        self.assertEqual(kwargs["stripe_account"], "acct_active")
        self.assertEqual(kwargs["created"]["gte"], 1767225600)
        self.assertEqual(kwargs["created"]["lte"], 1769903999)

    def test_rejects_invalid_or_oversized_ranges(self):
        with patch.object(self.reports, "header_is_complete", return_value=("token", "owner")):
            invalid = self.client.get("/reports/transactions?start=2026-02-01&end=2026-01-31")
            oversized = self.client.get("/reports/transactions?start=2025-01-01&end=2026-01-31")
        self.assertEqual(invalid.status_code, 400)
        self.assertEqual(oversized.status_code, 400)
        self.transaction_list.assert_not_called()
