import sys

from firebase_admin import db, storage
from firebase_admin.exceptions import FirebaseError
from flask import Blueprint, Response, request
from google.api_core.exceptions import GoogleAPIError, NotFound

from utils import header_is_complete


profile_images_view = Blueprint("profile_images", __name__)
MAX_PROFILE_IMAGE_BYTES = 10 * 1024 * 1024 - 1


def valid_uid(uid):
    return (
        isinstance(uid, str) and 0 < len(uid) <= 128
        and not any(char in ".#$[]/\\" or ord(char) < 32 or ord(char) == 127 for char in uid)
    )


def image_content_type(data):
    if data.startswith(b"\x89PNG\r\n\x1a\n"):
        return "image/png"
    if data.startswith(b"\xff\xd8\xff"):
        return "image/jpeg"
    if data.startswith((b"GIF87a", b"GIF89a")):
        return "image/gif"
    if len(data) >= 12 and data[:4] == b"RIFF" and data[8:12] == b"WEBP":
        return "image/webp"
    if len(data) >= 12 and data[4:8] == b"ftyp" and data[8:12] in (
        b"heic", b"heix", b"hevc", b"hevx", b"mif1", b"msf1",
    ):
        return "image/heic"
    return None


@profile_images_view.route("/<uid>", methods=["GET", "PUT"])
def profile_image(uid):
    authenticated = header_is_complete(request.headers)
    if not authenticated:
        return {"error": "Unauthorized"}, 401
    if not valid_uid(uid):
        return {"error": "Invalid user ID"}, 400
    if request.method == "PUT" and uid != authenticated[1]:
        return {"error": "Forbidden"}, 403

    if request.method == "PUT":
        if request.content_length is None:
            return {"error": "Content length is required"}, 411
        if request.content_length > MAX_PROFILE_IMAGE_BYTES:
            return {"error": "Profile image is too large"}, 413
        data = request.stream.read(MAX_PROFILE_IMAGE_BYTES + 1)
        if len(data) > MAX_PROFILE_IMAGE_BYTES:
            return {"error": "Profile image is too large"}, 413
        content_type = image_content_type(data)
        if not content_type:
            return {"error": "Unsupported profile image"}, 415
        try:
            deletion = db.reference(f"account_deletions/{uid}")
            if deletion.get():
                return {"error": "Account deletion in progress"}, 409
            blob = storage.bucket().blob(f"users/{uid}/pfp.png")
            blob.metadata = {}
            blob.cache_control = "private, no-store"
            blob.upload_from_string(data, content_type=content_type)
            if deletion.get():
                try:
                    blob.delete(if_generation_match=int(blob.generation))
                except NotFound:
                    pass
                return {"error": "Account deletion in progress"}, 409
        except (FirebaseError, GoogleAPIError, OSError) as exc:
            print(f"Profile image upload failed: {type(exc).__name__}", file=sys.stderr)
            return {"error": "Unable to save profile image"}, 503
        return "", 204

    try:
        blob = storage.bucket().blob(f"users/{uid}/pfp.png")
        data = blob.download_as_bytes(start=0, end=MAX_PROFILE_IMAGE_BYTES)
    except NotFound:
        return {"error": "Profile image not found"}, 404
    except (GoogleAPIError, OSError) as exc:
        print(f"Profile image download failed: {type(exc).__name__}", file=sys.stderr)
        return {"error": "Unable to load profile image"}, 503
    if len(data) > MAX_PROFILE_IMAGE_BYTES:
        return {"error": "Profile image is too large"}, 502
    content_type = image_content_type(data)
    if not content_type:
        return {"error": "Unsupported profile image"}, 502
    response = Response(data, content_type=content_type)
    response.headers["Cache-Control"] = "private, no-store"
    response.headers["X-Content-Type-Options"] = "nosniff"
    return response
