import importlib.util
import os
from pathlib import Path
import unittest
from unittest.mock import MagicMock, patch


class FirebaseIdentityTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.firebase = MagicMock()
        cls.firebase.auth.return_value.sign_in_with_email_and_password.return_value = {"idToken": "backend"}
        path = Path(__file__).resolve().parents[1] / "website" / "db_client.py"
        spec = importlib.util.spec_from_file_location("website_test_db_client", path)
        cls.module = importlib.util.module_from_spec(spec)
        with patch.dict(os.environ, {"FIREBASE_BACKEND_EMAIL": "test@example.invalid", "FIREBASE_BACKEND_PASSWORD": "test"}), \
             patch("firebase_admin.initialize_app"), patch("firebase_admin.credentials.ApplicationDefault"), \
             patch("pyrebase.initialize_app", return_value=cls.firebase), patch("threading.Thread"):
            spec.loader.exec_module(cls.module)

    def test_custom_token_exchange_requires_matching_firebase_identity(self):
        auth = self.firebase.auth.return_value
        auth.sign_in_with_custom_token.return_value = {"idToken": "user-id-token"}
        with patch.object(self.module.firebase_auth, "create_custom_token", return_value=b"custom-token"), \
             patch.object(self.module.firebase_auth, "verify_id_token", return_value={"uid": "customer"}) as verify:
            self.assertEqual(self.module.user_id_token("customer"), "user-id-token")
            auth.sign_in_with_custom_token.assert_called_with("custom-token")
            verify.assert_called_once_with("user-id-token", check_revoked=True)
        with patch.object(self.module.firebase_auth, "create_custom_token", return_value=b"custom-token"), \
             patch.object(self.module.firebase_auth, "verify_id_token", return_value={"uid": "victim"}):
            with self.assertRaises(RuntimeError):
                self.module.user_id_token("customer")


if __name__ == "__main__":
    unittest.main()
