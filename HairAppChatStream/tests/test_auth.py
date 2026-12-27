import unittest
from unittest.mock import patch

import utils


class AuthenticationTests(unittest.TestCase):
    def test_requires_matching_verified_identity(self):
        headers = {"Authorization": "Bearer token", "X-User-Id": "customer"}
        with patch.object(utils.firebase_auth, "verify_id_token", return_value={"uid": "customer"}) as verify:
            self.assertEqual(utils.header_is_complete(headers), ("token", "customer"))
            verify.assert_called_once_with("token", check_revoked=True)
        with patch.object(utils.firebase_auth, "verify_id_token", return_value={"uid": "other"}):
            self.assertFalse(utils.header_is_complete(headers))

    def test_rejects_malformed_and_invalid_tokens(self):
        for value in ("token", "Basic token", "Bearer", "Bearer a b"):
            self.assertFalse(utils.header_is_complete({"Authorization": value, "X-User-Id": "customer"}))
        with patch.object(utils.firebase_auth, "verify_id_token", side_effect=ValueError("invalid")):
            self.assertFalse(utils.header_is_complete({
                "X-Authorization": "Bearer invalid", "X-User-Id": "customer"
            }))

    def test_owner_requires_matching_uid_and_verified_admin_claim(self):
        with patch.object(utils.firebase_auth, "verify_id_token", return_value={"uid": "owner", "admin": True}) as verify:
            self.assertTrue(utils.is_verified_owner("token", "owner", "owner"))
            verify.assert_called_once_with("token", check_revoked=True)
            self.assertFalse(utils.is_verified_owner("token", "customer", "owner"))
        with patch.object(utils.firebase_auth, "verify_id_token", return_value={"uid": "owner"}):
            self.assertFalse(utils.is_verified_owner("token", "owner", "owner"))
        with patch.object(utils.firebase_auth, "verify_id_token", side_effect=ValueError("revoked")):
            self.assertFalse(utils.is_verified_owner("token", "owner", "owner"))


if __name__ == "__main__":
    unittest.main()
