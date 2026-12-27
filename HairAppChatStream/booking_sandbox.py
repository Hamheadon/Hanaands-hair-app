import os
import re
from threading import Lock
from urllib.parse import urlsplit

import firebase_admin
from firebase_admin import credentials, db

_NAME = "booking-sandbox"
_LOCK = Lock()
BOOKING_PATH = "booking_sandbox"
BOOKING_KEYS = ("HairDos", "BlackListedDates", "booking_ledger", "Appointments", "Bookmarks", "refund_requests")
_LAYOUT_VERSION = 1


def sandbox_app():
    project = os.environ.get("BOOKING_SANDBOX_FIREBASE_PROJECT", "")
    location = os.environ.get("DATABASE_URL", "")
    certificate = os.environ.get("SANDBOX_SERVICE_ACCOUNT", "")
    if not all((project, location, certificate)):
        raise ValueError("Sandbox Firebase configuration is incomplete")
    url = urlsplit(location)
    if (re.fullmatch(r"[a-z][a-z0-9-]+[a-z0-9]", project) is None
            or project == "hair-app-464511" or url.scheme != "https"
            or not re.fullmatch(rf"{re.escape(project)}-default-rtdb\.[a-z0-9-]+\.firebasedatabase\.app"
                                rf"|{re.escape(project)}-default-rtdb\.firebaseio\.com", url.netloc)
            or url.path not in ("", "/") or url.query or url.fragment):
        raise ValueError("Sandbox database must belong to the isolated Firebase project")
    with _LOCK:
        try:
            app = firebase_admin.get_app(_NAME)
        except ValueError:
            credential = credentials.Certificate(certificate)
            if credential.project_id != project:
                raise ValueError("Sandbox credential belongs to another Firebase project")
            return firebase_admin.initialize_app(
                credential, {"projectId": project, "databaseURL": location}, name=_NAME)
        if app.project_id != project or app.options.get("databaseURL") != location:
            raise ValueError("Sandbox configuration changed; restart the service")
        return app


def sandbox_owner(app):
    owner = db.reference("admin_user", app=app).get()
    if not isinstance(owner, str) or not owner:
        raise ValueError("Sandbox administrator is not configured")
    return owner


def sandbox_booking_root(app):
    root = db.reference(BOOKING_PATH, app=app)
    if root.child("layout_version").get() != _LAYOUT_VERSION:
        raise ValueError("Sandbox booking data has not been migrated")
    return root


def migrate_booking_layout(data, *, rollback=False):
    if not isinstance(data, dict):
        raise ValueError("Invalid sandbox database")
    updated = data.copy()
    if rollback:
        source = updated.get(BOOKING_PATH)
        if (not isinstance(source, dict) or source.get("layout_version") != _LAYOUT_VERSION
                or source.keys() - {*BOOKING_KEYS, "layout_version"}):
            raise ValueError("Unexpected sandbox booking layout")
        if any(key in updated for key in BOOKING_KEYS):
            raise ValueError("Booking data already exists at the database root")
        del updated[BOOKING_PATH]
        updated.update({key: source[key] for key in BOOKING_KEYS if key in source})
    else:
        if BOOKING_PATH in updated:
            raise ValueError("Sandbox booking destination already exists")
        updated[BOOKING_PATH] = {"layout_version": _LAYOUT_VERSION,
                                 **{key: updated.pop(key) for key in BOOKING_KEYS if key in updated}}
    return updated
