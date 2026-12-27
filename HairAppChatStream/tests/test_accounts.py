import importlib
import sys
import types
import unittest
from unittest.mock import MagicMock, patch
from urllib.parse import parse_qs

import requests
from flask import Flask


class OAuthTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        db_module = types.ModuleType("db_client")
        db_module.client_secret = "fake-client-secret"
        db_module.auth = MagicMock()
        db_module.firebaseConfig = {"apiKey": "test-api-key"}
        db_module.APP_OWNER_UID = "owner"
        cls.modules_patch = patch.dict(sys.modules, {"db_client": db_module})
        cls.modules_patch.start()
        cls.accounts = importlib.import_module("accounts")
        app = Flask(__name__)
        app.register_blueprint(cls.accounts.account_view, url_prefix="/accounts")
        cls.client = app.test_client()

    @classmethod
    def tearDownClass(cls):
        sys.modules.pop("accounts", None)
        cls.modules_patch.stop()

    def test_oauth_forwards_pkce_verifier_without_logging_tokens(self):
        response = MagicMock(status_code=200)
        response.json.return_value = {"access_token": "fake-access-token"}
        with patch.object(self.accounts.requests, "post", return_value=response) as post, \
             patch("builtins.print") as log:
            result = self.client.post("/accounts/oauth/token", json={
                "code": "fake-code", "client_id": "client",
                "redirect_uri": "http://localhost", "code_verifier": "fake-verifier",
            })
        self.assertEqual(result.status_code, 200)
        self.assertEqual(post.call_args.kwargs["data"]["code_verifier"], "fake-verifier")
        self.assertNotIn("fake-code", str(log.call_args_list))
        self.assertNotIn("fake-access-token", str(log.call_args_list))

    def test_role_requires_authentication_and_verified_admin_status(self):
        with patch.object(self.accounts, "header_is_complete", return_value=False):
            self.assertEqual(self.client.get("/accounts/role").status_code, 401)
        with patch.object(self.accounts, "header_is_complete", return_value=("token", "owner")), \
             patch.object(self.accounts, "is_verified_owner", return_value=False):
            self.assertEqual(self.client.get("/accounts/role").json, {"is_admin": False})
        with patch.object(self.accounts, "header_is_complete", return_value=("token", "owner")), \
             patch.object(self.accounts, "is_verified_owner", return_value=True):
            self.assertEqual(self.client.get("/accounts/role").json, {"is_admin": True})

    def test_apple_auth_rejects_malformed_requests_without_contacting_firebase(self):
        with patch.object(self.accounts.requests, "post") as post:
            for route, field in (("sign_in", "id_token"), ("refresh", "refresh_token")):
                path = "/accounts/apple/" + route
                for body in ([], {}, {field: 123}, {field: " "}):
                    self.assertEqual(self.client.post(path, json=body).status_code, 400)
            post.assert_not_called()

    def test_apple_sign_in_encodes_token_and_preserves_the_client_response(self):
        response = MagicMock(status_code=200)
        response.json.return_value = {
            "idToken": "firebase-token", "refreshToken": "firebase-refresh", "localId": "uid", "expiresIn": "3600",
        }
        token = "apple-token&providerId=unexpected"
        with patch.object(self.accounts.requests, "post", return_value=response) as post:
            result = self.client.post("/accounts/apple/sign_in", json={"id_token": token})
        self.assertEqual(result.status_code, 200)
        self.assertEqual(result.json, {"db_token": "firebase-token", "refresh_token": "firebase-refresh",
                                       "user_id": "uid", "local_id": "uid", "expires_in": 3600})
        self.assertEqual(result.headers["Cache-Control"], "no-store")
        self.assertEqual(parse_qs(post.call_args.kwargs["json"]["postBody"]),
                         {"id_token": [token], "providerId": ["apple.com"]})
        self.assertIn("timeout", post.call_args.kwargs)

    def test_apple_refresh_returns_the_rotated_token_without_caching(self):
        response = MagicMock(status_code=200)
        response.json.return_value = {"id_token": "new-id-token", "refresh_token": "new-refresh-token"}
        with patch.object(self.accounts.requests, "post", return_value=response) as post:
            result = self.client.post("/accounts/apple/refresh", json={"refresh_token": "old-refresh-token"})
        self.assertEqual(result.status_code, 200)
        self.assertEqual(result.json, {"db_token": "new-id-token", "refresh_token": "new-refresh-token"})
        self.assertEqual(result.headers["Cache-Control"], "no-store")
        self.assertEqual(post.call_args.kwargs["data"],
                         {"grant_type": "refresh_token", "refresh_token": "old-refresh-token"})

    def test_apple_auth_fails_closed_without_exposing_provider_details(self):
        rejected = MagicMock(status_code=400)
        rejected.json.return_value = {"error": {"message": "private"}}
        incomplete = MagicMock(status_code=200)
        incomplete.json.return_value = {"id_token": "private", "refresh_token": ""}
        cases = ((rejected, 401), (requests.Timeout("private"), 502), (incomplete, 502))
        for route, field in (("sign_in", "id_token"), ("refresh", "refresh_token")):
            for provider_result, expected_status in cases:
                with self.subTest(route=route, status=expected_status), \
                     patch.object(self.accounts.requests, "post", side_effect=[provider_result]), \
                     patch("builtins.print") as log:
                    response = self.client.post("/accounts/apple/" + route, json={field: "token"})
                    self.assertEqual(response.status_code, expected_status)
                    self.assertNotIn("private", response.get_data(as_text=True))
                    self.assertNotIn("private", str(log.call_args_list))

    def test_password_reset_validates_input_and_sends_request(self):
        auth = self.accounts.auth
        auth.reset_mock()
        self.assertEqual(self.client.post("/accounts/reset_password", json={}).status_code, 400)
        auth.send_password_reset_email.assert_not_called()
        response = self.client.post("/accounts/reset_password", json={"email": " user@example.invalid "})
        self.assertEqual(response.status_code, 200)
        auth.send_password_reset_email.assert_called_once_with("user@example.invalid")

    def test_password_reset_reports_provider_failure(self):
        with patch.object(self.accounts.auth, "send_password_reset_email",
                          side_effect=self.accounts.requests.RequestException("private")):
            response = self.client.post("/accounts/reset_password", json={"email": "user@example.invalid"})
        self.assertEqual(response.status_code, 502)
        self.assertNotIn("private", response.get_data(as_text=True))


if __name__ == "__main__":
    unittest.main()
