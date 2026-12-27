import importlib
import sys
import types
import unittest
from unittest.mock import MagicMock, patch

import stripe
from flask import Flask


class OnboardingTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        module = types.ModuleType("db_client")
        module.stripe = stripe
        module.APP_OWNER_UID = "owner"
        module.CONNECT_ACCOUNT_ID = "acct_legacy"
        cls.modules_patch = patch.dict(sys.modules, {"db_client": module})
        cls.modules_patch.start()
        cls.onboarding = importlib.import_module("onboarding")
        app = Flask(__name__)
        app.register_blueprint(cls.onboarding.onboarding_view, url_prefix="/onboarding")
        cls.client = app.test_client()

    @classmethod
    def tearDownClass(cls):
        sys.modules.pop("onboarding", None)
        cls.modules_patch.stop()

    def setUp(self):
        owner_patch = patch.object(self.onboarding, "is_verified_owner",
                                   side_effect=lambda token, uid, owner: uid == owner)
        owner_patch.start()
        self.addCleanup(owner_patch.stop)
        self.list_patch = patch.object(stripe.Account, "list")
        self.account_list = self.list_patch.start()
        self.account_list.return_value.auto_paging_iter.return_value = iter(())
        self.addCleanup(self.list_patch.stop)

    def test_only_owner_can_start_onboarding(self):
        with patch.object(self.onboarding, "header_is_complete", return_value=("token", "customer")), \
             patch.object(stripe.Account, "create") as create:
            response = self.client.post("/onboarding/create")
        self.assertEqual(response.status_code, 403)
        create.assert_not_called()

    def test_owner_without_admin_claim_cannot_start_onboarding(self):
        with patch.object(self.onboarding, "header_is_complete", return_value=("token", "owner")), \
             patch.object(self.onboarding, "is_verified_owner", return_value=False):
            self.assertEqual(self.client.post("/onboarding/create").status_code, 403)

    def test_creates_account_and_hosted_link(self):
        with patch.object(self.onboarding, "header_is_complete", return_value=("token", "owner")), \
             patch.dict("os.environ", {"STRIPE_ONBOARDING_BASE_URL": "https://example.invalid"}), \
             patch.object(stripe.Account, "create", return_value={"id": "acct_new"}) as create, \
             patch.object(stripe.AccountLink, "create", return_value={"url": "https://connect.stripe.test/link"}) as link:
            response = self.client.post("/onboarding/create")
        self.assertEqual(response.status_code, 200)
        self.assertEqual(response.json["url"], "https://connect.stripe.test/link")
        self.assertEqual(create.call_args.kwargs["type"], "standard")
        self.assertEqual(link.call_args.kwargs["account"], "acct_new")
        self.assertEqual(link.call_args.kwargs["return_url"], "https://example.invalid/onboarding/return")
        self.assertEqual(link.call_args.kwargs["refresh_url"], "https://example.invalid/onboarding/refresh")

    def test_resumes_pending_account_and_requires_secure_base_url(self):
        self.account_list.return_value.auto_paging_iter.return_value = iter([{
            "id": "acct_pending", "metadata": {
                "hairapp_owner": "owner", "hairapp_connect": "v1", "hairapp_active": "false",
            },
        }])
        with patch.object(self.onboarding, "header_is_complete", return_value=("token", "owner")), \
             patch.dict("os.environ", {"STRIPE_ONBOARDING_BASE_URL": "http://example.invalid"}), \
             patch.object(stripe.Account, "create") as create:
            response = self.client.post("/onboarding/create")
        self.assertEqual(response.status_code, 503)
        create.assert_not_called()

    def test_resumes_pending_account_without_creating_another(self):
        self.account_list.return_value.auto_paging_iter.return_value = iter([{
            "id": "acct_pending", "metadata": {
                "hairapp_owner": "owner", "hairapp_connect": "v1", "hairapp_active": "false",
            },
        }])
        with patch.object(self.onboarding, "header_is_complete", return_value=("token", "owner")), \
             patch.dict("os.environ", {"STRIPE_ONBOARDING_BASE_URL": "https://example.invalid"}), \
             patch.object(stripe.Account, "create") as create, \
             patch.object(stripe.AccountLink, "create", return_value={"url": "https://connect.stripe.test/link"}) as link:
            response = self.client.post("/onboarding/create")
        self.assertEqual(response.status_code, 200)
        create.assert_not_called()
        self.assertEqual(link.call_args.kwargs["account"], "acct_pending")

    def test_confirmation_does_not_activate_until_stripe_enables_charges(self):
        self.account_list.return_value.auto_paging_iter.return_value = iter([{
            "id": "acct_pending", "metadata": {
                "hairapp_owner": "owner", "hairapp_connect": "v1", "hairapp_active": "false",
            },
        }])
        with patch.object(self.onboarding, "header_is_complete", return_value=("token", "owner")), \
             patch.object(stripe.Account, "retrieve", return_value={
                 "id": "acct_pending", "details_submitted": True, "charges_enabled": False,
             }), patch.object(stripe.Account, "modify") as modify:
            response = self.client.post("/onboarding/complete")
        self.assertEqual(response.status_code, 200)
        self.assertFalse(response.json["active"])
        modify.assert_not_called()

    def test_ready_account_is_activated(self):
        self.account_list.return_value.auto_paging_iter.return_value = iter([{
            "id": "acct_pending", "metadata": {
                "hairapp_owner": "owner", "hairapp_connect": "v1", "hairapp_active": "false",
            },
        }])
        with patch.object(self.onboarding, "header_is_complete", return_value=("token", "owner")), \
             patch.object(stripe.Account, "retrieve", return_value={
                 "id": "acct_pending", "details_submitted": True, "charges_enabled": True,
             }), patch.object(stripe.Account, "modify") as modify:
            response = self.client.post("/onboarding/complete")
        self.assertEqual(response.status_code, 200)
        self.assertTrue(response.json["active"])
        modify.assert_called_once_with("acct_pending", metadata={"hairapp_active": "true"})

    def test_ambiguous_accounts_fail_closed(self):
        account = {"metadata": {"hairapp_owner": "owner", "hairapp_connect": "v1"}}
        self.account_list.return_value.auto_paging_iter.return_value = iter([
            {**account, "id": "acct_1"}, {**account, "id": "acct_2"},
        ])
        with patch.object(self.onboarding, "header_is_complete", return_value=("token", "owner")), \
             patch.object(stripe.Account, "modify") as modify:
            response = self.client.post("/onboarding/complete")
        self.assertEqual(response.status_code, 409)
        modify.assert_not_called()

    def test_checkout_uses_active_account_and_rejects_disabled_account(self):
        account = {
            "id": "acct_new", "charges_enabled": True, "metadata": {
                "hairapp_owner": "owner", "hairapp_connect": "v1", "hairapp_active": "true",
            },
        }
        self.account_list.return_value.auto_paging_iter.return_value = iter([account])
        self.assertEqual(self.onboarding.get_checkout_account(), "acct_new")
        account["charges_enabled"] = False
        self.account_list.return_value.auto_paging_iter.return_value = iter([account])
        with self.assertRaises(self.onboarding.AccountNotReadyError):
            self.onboarding.get_checkout_account()

    def test_checkout_never_falls_back_to_legacy_account(self):
        with self.assertRaises(self.onboarding.AccountNotReadyError):
            self.onboarding.get_checkout_account()
        self.account_list.return_value.auto_paging_iter.return_value = iter([{
            "id": "acct_new", "charges_enabled": True, "metadata": {
                "hairapp_owner": "owner", "hairapp_connect": "v1", "hairapp_active": "false",
            },
        }])
        with self.assertRaises(self.onboarding.AccountNotReadyError):
            self.onboarding.get_checkout_account()

    def test_stripe_sdk_account_objects_are_supported(self):
        account = stripe.Account.construct_from({
            "id": "acct_new", "charges_enabled": True, "details_submitted": True,
            "metadata": {
                "hairapp_owner": "owner", "hairapp_connect": "v1", "hairapp_active": "true",
            },
        }, "sk_test_example")
        self.account_list.return_value.auto_paging_iter.return_value = iter([account])
        self.assertEqual(self.onboarding.get_checkout_account(), "acct_new")
        self.account_list.return_value.auto_paging_iter.return_value = iter([account])
        with patch.object(self.onboarding, "header_is_complete", return_value=("token", "owner")), \
             patch.object(stripe.Account, "retrieve", return_value=account), \
             patch.object(stripe.Account, "modify"):
            self.assertTrue(self.client.post("/onboarding/complete").json["active"])

    def test_refund_locates_the_account_that_owned_the_payment(self):
        account = {"id": "acct_new", "metadata": {"hairapp_owner": "owner", "hairapp_connect": "v1"}}
        self.account_list.return_value.auto_paging_iter.return_value = iter([account])
        missing = stripe.error.InvalidRequestError("not found", param=None, code="resource_missing")
        with patch.object(stripe.PaymentIntent, "retrieve", side_effect=[missing, {"id": "pi_new"}]) as retrieve:
            self.assertEqual(self.onboarding.find_payment_account("pi_new"), "acct_new")
        self.assertEqual([call.kwargs["stripe_account"] for call in retrieve.call_args_list],
                         ["acct_legacy", "acct_new"])

    def test_legacy_payment_remains_with_legacy_account(self):
        with patch.object(stripe.PaymentIntent, "retrieve", return_value={"id": "pi_old"}) as retrieve:
            self.assertEqual(self.onboarding.find_payment_account("pi_old"), "acct_legacy")
        retrieve.assert_called_once_with("pi_old", stripe_account="acct_legacy")

    def test_refund_lookup_does_not_hide_unexpected_stripe_errors(self):
        error = stripe.error.InvalidRequestError("bad request", param=None, code="invalid_request")
        with patch.object(stripe.PaymentIntent, "retrieve", side_effect=error):
            with self.assertRaises(stripe.error.InvalidRequestError):
                self.onboarding.find_payment_account("pi_test")


if __name__ == "__main__":
    unittest.main()
