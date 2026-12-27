import unittest
import sys
from types import SimpleNamespace
from unittest.mock import patch

import manage_admin


class ManageAdminTests(unittest.TestCase):
    def test_command_loads_environment_before_initializing_firebase(self):
        events = []
        with patch.object(sys, "argv", ["manage_admin.py", "grant", "owner"]), \
             patch.object(manage_admin, "load_dotenv", side_effect=lambda: events.append("environment")), \
             patch.object(manage_admin.credentials, "ApplicationDefault", side_effect=lambda: events.append("credentials")), \
             patch.object(manage_admin.firebase_admin, "initialize_app"), \
             patch.object(manage_admin, "set_admin"):
            manage_admin.main()
        self.assertEqual(events, ["environment", "credentials"])

    def test_grant_requires_matching_configured_uid_and_no_other_admin(self):
        other = SimpleNamespace(uid="other", custom_claims={"admin": True})
        with patch.object(manage_admin.db, "reference") as reference, \
             patch.object(manage_admin.auth, "list_users") as list_users, \
             patch.object(manage_admin.auth, "set_custom_user_claims") as set_claims:
            reference.side_effect = lambda path: SimpleNamespace(
                get=lambda: "owner" if path == "admin_user" else "backend")
            list_users.return_value.iterate_all.return_value = [other]
            with self.assertRaises(RuntimeError):
                manage_admin.set_admin("owner", True)
            set_claims.assert_not_called()
            reference.side_effect = lambda path: SimpleNamespace(get=lambda: "other")
            with self.assertRaises(RuntimeError):
                manage_admin.set_admin("owner", True)
            set_claims.assert_not_called()

    def test_grant_and_revoke_preserve_other_claims_and_revoke_sessions(self):
        user = SimpleNamespace(uid="owner", custom_claims={"other": "value", "admin": True})
        with patch.object(manage_admin.db, "reference") as reference, \
             patch.object(manage_admin.auth, "list_users") as list_users, \
             patch.object(manage_admin.auth, "get_user", return_value=user), \
             patch.object(manage_admin.auth, "set_custom_user_claims") as set_claims, \
             patch.object(manage_admin.auth, "revoke_refresh_tokens") as revoke:
            reference.side_effect = lambda path: SimpleNamespace(
                get=lambda: "owner" if path == "admin_user" else "backend")
            list_users.return_value.iterate_all.return_value = [user]
            manage_admin.set_admin("owner", True)
            set_claims.assert_called_with("owner", {"other": "value", "admin": True})
            manage_admin.set_admin("owner", False)
            set_claims.assert_called_with("owner", {"other": "value"})
            self.assertEqual(revoke.call_count, 2)

    def test_backend_account_cannot_be_granted_admin_claim(self):
        with patch.object(manage_admin.db, "reference") as reference, \
             patch.object(manage_admin.auth, "set_custom_user_claims") as set_claims:
            reference.return_value.get.return_value = "backend"
            with self.assertRaisesRegex(RuntimeError, "backend account"):
                manage_admin.set_admin("backend", True)
            set_claims.assert_not_called()


if __name__ == "__main__":
    unittest.main()
