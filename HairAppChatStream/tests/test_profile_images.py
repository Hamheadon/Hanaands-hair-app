import unittest
from unittest.mock import MagicMock, patch

from flask import Flask
from google.api_core.exceptions import NotFound, ServiceUnavailable

import profile_images


PNG = b"\x89PNG\r\n\x1a\nimage"


class ProfileImageTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        app = Flask(__name__)
        app.register_blueprint(profile_images.profile_images_view, url_prefix="/accounts/profile-images")
        cls.client = app.test_client()

    def setUp(self):
        self.blob = MagicMock()
        self.bucket = MagicMock()
        self.bucket.blob.return_value = self.blob
        self.storage = patch.object(profile_images.storage, "bucket", return_value=self.bucket)
        self.storage.start()
        self.addCleanup(self.storage.stop)
        database = patch.object(profile_images.db, "reference")
        self.deletion = database.start().return_value
        self.deletion.get.return_value = None
        self.addCleanup(database.stop)
        self.identity = patch.object(profile_images, "header_is_complete", return_value=("token", "customer"))
        self.auth = self.identity.start()
        self.addCleanup(self.identity.stop)

    def test_requires_verified_identity_and_forbids_other_user_upload(self):
        self.auth.return_value = False
        self.assertEqual(self.client.get("/accounts/profile-images/customer").status_code, 401)
        self.assertEqual(self.client.put("/accounts/profile-images/customer", data=PNG).status_code, 401)
        self.auth.return_value = ("token", "customer")
        self.assertEqual(self.client.put("/accounts/profile-images/victim", data=PNG).status_code, 403)
        self.assertEqual(self.client.get("/accounts/profile-images/a..b").status_code, 400)
        self.bucket.blob.assert_not_called()

    def test_upload_uses_token_free_storage_and_enforces_size_and_type(self):
        response = self.client.put("/accounts/profile-images/customer", data=PNG)
        self.assertEqual(response.status_code, 204)
        self.bucket.blob.assert_called_once_with("users/customer/pfp.png")
        self.assertEqual(self.blob.metadata, {})
        self.assertEqual(self.blob.cache_control, "private, no-store")
        self.blob.upload_from_string.assert_called_once_with(PNG, content_type="image/png")
        self.blob.reset_mock()
        self.assertEqual(self.client.put("/accounts/profile-images/customer", data=b"<svg/>").status_code, 415)
        with patch.object(profile_images, "MAX_PROFILE_IMAGE_BYTES", 8):
            self.assertEqual(self.client.put("/accounts/profile-images/customer", data=PNG).status_code, 413)
        self.blob.upload_from_string.assert_not_called()

    def test_download_is_bounded_private_and_accepts_authenticated_users(self):
        self.blob.download_as_bytes.return_value = PNG
        response = self.client.get("/accounts/profile-images/other")
        self.assertEqual(response.status_code, 200)
        self.assertEqual(response.data, PNG)
        self.assertEqual(response.content_type, "image/png")
        self.assertEqual(response.headers["Cache-Control"], "private, no-store")
        self.assertEqual(response.headers["X-Content-Type-Options"], "nosniff")
        self.bucket.blob.assert_called_with("users/other/pfp.png")
        self.blob.download_as_bytes.assert_called_once_with(
            start=0, end=profile_images.MAX_PROFILE_IMAGE_BYTES
        )
        self.blob.download_as_bytes.return_value = b"invalid"
        self.assertEqual(self.client.get("/accounts/profile-images/other").status_code, 502)

    def test_upload_removed_if_account_deletion_begins_during_upload(self):
        self.deletion.get.side_effect = [None, {"started_at": 100}]
        self.blob.generation = 123
        response = self.client.put("/accounts/profile-images/customer", data=PNG)
        self.assertEqual(response.status_code, 409)
        self.blob.delete.assert_called_once_with(if_generation_match=123)
        with patch.object(profile_images, "MAX_PROFILE_IMAGE_BYTES", 8):
            self.blob.download_as_bytes.return_value = PNG
            self.assertEqual(self.client.get("/accounts/profile-images/other").status_code, 502)

    def test_missing_and_storage_failures_do_not_report_success(self):
        self.blob.download_as_bytes.side_effect = NotFound("missing")
        self.assertEqual(self.client.get("/accounts/profile-images/customer").status_code, 404)
        self.blob.download_as_bytes.side_effect = ServiceUnavailable("down")
        self.assertEqual(self.client.get("/accounts/profile-images/customer").status_code, 503)
        self.blob.upload_from_string.side_effect = ServiceUnavailable("down")
        self.assertEqual(self.client.put("/accounts/profile-images/customer", data=PNG).status_code, 503)


if __name__ == "__main__":
    unittest.main()
