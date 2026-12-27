import importlib.util
import unittest
from pathlib import Path
from unittest.mock import MagicMock, call, patch


class BackendTokenRefreshTests(unittest.TestCase):
    def load_backend(self, firebase):
        firebase.database.return_value.child.return_value.get.return_value.val.return_value = "owner"
        spec = importlib.util.spec_from_file_location(
            "chatstream_db_client_test", Path(__file__).resolve().parents[1] / "db_client.py"
        )
        module = importlib.util.module_from_spec(spec)
        with patch("config.required_env", return_value="test"), \
             patch("pyrebase.initialize_app", return_value=firebase), \
             patch("firebase_admin.credentials.ApplicationDefault"), \
             patch("firebase_admin.initialize_app"), \
             patch("threading.Thread.start"):
            spec.loader.exec_module(module)
        return module

    def test_owner_is_loaded_with_backend_credentials(self):
        firebase = MagicMock()
        firebase.auth.return_value.sign_in_with_email_and_password.return_value = {"idToken": "backend-token"}
        module = self.load_backend(firebase)
        self.assertEqual(module.APP_OWNER_UID, "owner")
        firebase.database.return_value.child.return_value.get.assert_called_once_with(token="backend-token")

    def test_failed_initial_login_does_not_create_account(self):
        firebase = MagicMock()
        auth = firebase.auth.return_value
        auth.sign_in_with_email_and_password.side_effect = ConnectionError("temporary")
        with self.assertRaises(ConnectionError):
            self.load_backend(firebase)
        auth.create_user_with_email_and_password.assert_not_called()

    def test_backend_cannot_sign_in_as_administrator(self):
        firebase = MagicMock()
        firebase.auth.return_value.sign_in_with_email_and_password.return_value = {
            "idToken": "backend-token", "localId": "owner"
        }
        with self.assertRaisesRegex(RuntimeError, "separate from the administrator"):
            self.load_backend(firebase)

    def test_refresh_retries_failures_and_updates_session(self):
        firebase = MagicMock()
        auth = firebase.auth.return_value
        auth.sign_in_with_email_and_password.return_value = {"idToken": "initial"}
        module = self.load_backend(firebase)
        auth.sign_in_with_email_and_password.side_effect = [
            ConnectionError("temporary"), {"idToken": "refreshed"}
        ]
        with patch.object(module.time, "sleep", side_effect=[None, None, KeyboardInterrupt]) as sleep:
            with self.assertRaises(KeyboardInterrupt):
                module.refresh_server_sign_in()
        self.assertEqual(module.server_user["idToken"], "refreshed")
        self.assertEqual(sleep.call_args_list, [call(3500), call(60), call(3500)])


if __name__ == "__main__":
    unittest.main()
