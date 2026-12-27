import os
import hmac
import hashlib
import re
import sys
import time
from urllib.parse import urlencode, urlsplit

import firebase_admin
import requests
from firebase_admin import auth, credentials, db, messaging, storage
from firebase_admin.exceptions import FirebaseError
from flask import Blueprint, request
from google.api_core.exceptions import GoogleAPIError, NotFound

from chat_merge import GuestTransferConflict, merge_customer_chats, records, stored_ids
from db_client import APP_OWNER_UID, firebaseConfig, server_user
from profile_images import valid_uid
from utils import header_is_complete

deletion_view = Blueprint("account_deletion", __name__)
APPLE_PROVIDER = "apple.com"
DELETION_TEST_PROVIDERS = {"apple": APPLE_PROVIDER, "google": "google.com", "email": "password", "guest": "password"}
GUEST_EMAIL_PATTERN = r"[0-9a-f-]{36}[0-9]+@improvised\.auth"
APPLE_LIVE_BUNDLE_ID = "com.hamheadon.hairapp"
APPLE_SANDBOX_BUNDLE_ID = "com.hamheadon.hairapp.deletionsandbox"
APPLE_SANDBOX_SIGN_IN_ERRORS = {
    "INVALID_IDP_RESPONSE", "OPERATION_NOT_ALLOWED", "UNAUTHORIZED_DOMAIN",
    "INVALID_OAUTH_CLIENT_ID", "INVALID_OAUTH_CLIENT_SECRET", "MISSING_OR_INVALID_NONCE",
    "CONFIGURATION_NOT_FOUND", "INVALID_CONTINUE_URI", "OPERATION_NOT_SUPPORTED",
}
APPLE_REVOCATION_ERRORS = APPLE_SANDBOX_SIGN_IN_ERRORS | {
    "INVALID_ID_TOKEN", "INVALID_AUTHORIZATION_CODE", "INVALID_PROVIDER_ID",
    "INVALID_TOKEN_TYPE", "MISSING_REDIRECT_URI", "TOKEN_EXPIRED",
}
APPLE_OAUTH_ERRORS = {"invalid_client", "invalid_grant", "invalid_request", "unauthorized_client"}


class UnresolvedRecords(Exception):
    pass


def refund_ids(value):
    return set(stored_ids(value))


def deletion_appointments(data, uid, now):
    appointments = {
        key: item for key, item in records(data.get("Appointments")).items()
        if records(item).get("CustomerID") == uid
    }
    intents = records(records(data.get("payment_intents")).get(uid))
    pending_refunds = refund_ids(data.get("refund_requests"))
    if (appointments.keys() | intents.keys()) & pending_refunds or intents.keys() - appointments.keys():
        raise UnresolvedRecords
    for appointment in appointments.values():
        end = appointment.get("EndTime")
        if type(end) is not int or end > now:
            raise UnresolvedRecords
    # A newer booking ledger must be reconciled by its own workflow first.
    reservations = records(records(data.get("booking_ledger")).get("reservations"))
    if any(records(item).get("customer_id") == uid for item in reservations.values()):
        raise UnresolvedRecords
    return appointments


def remove_database_data(data, uid, now, owner_uid=APP_OWNER_UID):
    data = records(data)
    pending = records(data.get("account_deletions"))
    if uid in pending:
        return data
    appointments = deletion_appointments(data, uid, now)
    data["account_deletions"] = pending
    pending[uid] = {"started_at": now}
    for path in ("users", "Bookmarks", "payment_intents"):
        records(data.get(path)).pop(uid, None)
    for path in ("chats", "chat_redirects"):
        entries = records(data.get(path))
        for key, entry in list(entries.items()):
            if records(entry).get("CustomerID") == uid:
                del entries[key]
    owner_bookmarks = records(records(data.get("Bookmarks")).get(owner_uid))
    for key, bookmark in list(owner_bookmarks.items()):
        if records(records(bookmark).get("NavigationData")).get("AppointmentID") in appointments:
            del owner_bookmarks[key]
    for key in appointments:
        del data["Appointments"][key]
        records(data.get("appointment_receipts")).pop(key, None)
    return data


def remove_external_data(root, uid, *, app=None, transfer_to=None):
    registration = root.child("fcm_data").child(uid)
    device_data = records(registration.get())
    # A device can already be registered to the destination when cleanup retries.
    destination = records(root.child("fcm_data").child(transfer_to).get()) if transfer_to else {}
    retained_topics = set(destination.get("tags") or [])
    retained_tokens = set(destination.get("tokens") or [])
    for topic in device_data.get("tags") or []:
        for token in device_data.get("tokens") or []:
            if topic in retained_topics and token in retained_tokens:
                continue
            result = messaging.unsubscribe_from_topic([token], topic, **({"app": app} if app else {}))
            legacy_unsubscribe = getattr(messaging, "unsubscribe_from_topic_legacy", None)
            if result.failure_count == 1 and [error.reason for error in result.errors] == ["PERMISSION_DENIED"] and legacy_unsubscribe:
                print("FCM topic removal denied by current API; trying legacy topic API.", file=sys.stderr)
                result = legacy_unsubscribe([token], topic, **({"app": app} if app else {}))
                if result.failure_count or result.success_count != 1:
                    raise RuntimeError("Device topic removal was not confirmed by the legacy API")
            if result.failure_count and any(
                error.reason not in ("NOT_FOUND", "UNREGISTERED", "INVALID_ARGUMENT")
                for error in result.errors
            ):
                raise RuntimeError("Device topic removal failed")
    registration.delete()
    try:
        storage.bucket(app=app).blob(f"users/{uid}/pfp.png").delete()
    except NotFound:
        pass
    try:
        auth.delete_user(uid, **({"app": app} if app else {}))
    except auth.UserNotFoundError:
        pass


def revoke_apple(token, code, api_key=None, *, ios_bundle_id=None):
    # The native Firebase iOS SDK sends the authorization-code type as "3".
    response = requests.post(
        "https://identitytoolkit.googleapis.com/v2/accounts:revokeToken",
        params={"key": api_key or firebaseConfig["apiKey"]},
        headers={"X-Ios-Bundle-Identifier": ios_bundle_id} if ios_bundle_id else None,
        json={"providerId": APPLE_PROVIDER, "tokenType": "3", "token": code, "idToken": token},
        timeout=(3, 10),
    )
    response.raise_for_status()


def apple_revocation_error(response):
    if response is None:
        return "unknown", "PROVIDER_REJECTED"
    try:
        body = response.json()
    except ValueError:
        body = None
    error = body.get("error") if isinstance(body, dict) else None
    message = error.get("message") if isinstance(error, dict) else None
    reason, _, detail = message.partition(" : ") if isinstance(message, str) else ("", "", "")
    if reason not in APPLE_REVOCATION_ERRORS:
        reason = "PROVIDER_REJECTED"
    elif reason == "INVALID_IDP_RESPONSE":
        matches = APPLE_OAUTH_ERRORS.intersection(re.findall(r"\b[a-z_]+\b", detail))
        if len(matches) == 1:
            reason = f"{reason}/{matches.pop()}"
    return response.status_code, reason


@deletion_view.route("/deletion", methods=["GET", "POST"])
def delete_account():
    if os.getenv("ACCOUNT_DELETION_ENABLED") != "1":
        test_uid = os.getenv("ACCOUNT_DELETION_TEST_UID")
        test_kind = os.getenv("ACCOUNT_DELETION_TEST_KIND", "apple")
        identity = (header_is_complete(request.headers)
                    if valid_uid(test_uid) and test_kind in DELETION_TEST_PROVIDERS else None)
        if not identity or identity[1] != test_uid:
            return {"error": "Account deletion is not enabled."}, 503
        return run_deletion(identity=identity, test_kind=test_kind)
    return run_deletion()


def transfer_guest_data(snapshot, guest_uid, target_uid, now):
    data = records(snapshot)
    pending = records(data.get("account_deletions"))
    if guest_uid in pending:
        if records(pending[guest_uid]).get("guest_transfer_to") != target_uid:
            raise GuestTransferConflict
        return data
    users = records(data.get("users"))
    if target_uid not in users or target_uid in pending:
        raise GuestTransferConflict
    if (deletion_appointments(data, guest_uid, now)
            or guest_uid in records(data.get("Bookmarks"))):
        raise GuestTransferConflict
    merge_customer_chats(data, target_uid, guest_uid)
    users.pop(guest_uid, None)
    data["account_deletions"] = pending
    pending[guest_uid] = {"started_at": now, "guest_transfer_to": target_uid}
    return data


@deletion_view.post("/guest-transfer")
def transfer_guest():
    identity = header_is_complete(request.headers)
    if not identity:
        return {"error": "Sign in to transfer temporary chats."}, 401
    _, target_uid = identity
    body = request.get_json(silent=True)
    guest_uid = body.get("guest_uid") if isinstance(body, dict) else None
    if (not valid_uid(guest_uid) or not valid_uid(target_uid) or guest_uid == target_uid
            or {guest_uid, target_uid} & {APP_OWNER_UID, server_user.get("localId")}):
        return {"error": "These accounts are not eligible for temporary chat transfer."}, 403
    try:
        root = db.reference("/")
        target = auth.get_user(target_uid)
        if ((target.email or "").lower().endswith("@improvised.auth")
                or not target.provider_data or (target.custom_claims or {}).get("admin")):
            return {"error": "A regular customer account is required."}, 403
        marker = root.child("account_deletions").child(guest_uid).get()
        if marker is None:
            guest_token = body.get("guest_token")
            if not isinstance(guest_token, str) or not header_is_complete({
                "X-User-Id": guest_uid, "Authorization": f"Bearer {guest_token}",
            }):
                return {"error": "The temporary session could not be verified."}, 403
            guest = auth.get_user(guest_uid)
            if (not re.fullmatch(GUEST_EMAIL_PATTERN, guest.email or "")
                    or [provider.provider_id for provider in guest.provider_data] != ["password"]
                    or (guest.custom_claims or {}).get("admin")):
                return {"error": "The source is not a temporary account."}, 403
            now = int(time.time())
            root.transaction(lambda snapshot: transfer_guest_data(snapshot, guest_uid, target_uid, now))
        elif records(marker).get("guest_transfer_to") != target_uid:
            raise GuestTransferConflict
        remove_external_data(root, guest_uid, transfer_to=target_uid)
        return {"transferred": True}, 200
    except (GuestTransferConflict, UnresolvedRecords):
        return {"error": "Temporary chats could not be transferred safely. They were not deleted."}, 409
    except (FirebaseError, GoogleAPIError, RuntimeError, ValueError) as exc:
        print(f"Temporary account transfer could not finish: {type(exc).__name__}", file=sys.stderr)
        return {"error": "Temporary chat transfer could not finish. Retry by reopening the app."}, 503


@deletion_view.route("/deletion-sandbox", methods=["GET", "POST"])
def delete_sandbox_account():
    gate = os.getenv("DELETION_SANDBOX_ACCESS_CODE", "")
    if not gate or not hmac.compare_digest(request.headers.get("X-Deletion-Test-Code", "").encode(), gate.encode()):
        return {"error": "Deletion sandbox is not available."}, 404
    project = os.getenv("DELETION_SANDBOX_PROJECT", "")
    location = os.getenv("DELETION_SANDBOX_DATABASE_URL", "")
    key = os.getenv("DELETION_SANDBOX_API_KEY", "")
    certificate = os.getenv("DELETION_SANDBOX_SERVICE_ACCOUNT", "")
    url = urlsplit(location)
    if (not all((project, location, key, certificate))
            or re.fullmatch(r"[a-z][a-z0-9-]+[a-z0-9]", project) is None
            or project == firebaseConfig["projectId"]
            or key == firebaseConfig["apiKey"]
            or url.scheme != "https" or url.path not in ("", "/") or url.query or url.fragment
            or not (url.netloc == f"{project}-default-rtdb.firebaseio.com"
                    or re.fullmatch(rf"{re.escape(project)}-default-rtdb\.[a-z0-9-]+\.firebasedatabase\.app", url.netloc))):
        return {"error": "Deletion sandbox Firebase configuration is incomplete."}, 503
    try:
        try:
            app = firebase_admin.get_app("account-deletion-sandbox")
        except ValueError:
            credential = credentials.Certificate(certificate)
            if credential.project_id != project:
                raise ValueError("Deletion sandbox credential belongs to another project")
            options = {"projectId": project, "databaseURL": location}
            try:
                app = firebase_admin.initialize_app(credential, options, name="account-deletion-sandbox")
            except ValueError:
                app = firebase_admin.get_app("account-deletion-sandbox")
        if app.project_id != project or app.options.get("databaseURL") != location:
            raise ValueError("Deletion sandbox configuration changed; restart the service")
        run_id = os.getenv("DELETION_SANDBOX_RUN_ID") or hashlib.sha256(gate.encode()).hexdigest()
        if re.fullmatch(r"[a-f0-9]{64}", run_id) is None:
            raise ValueError("Invalid deletion test run identifier")
        root = db.reference(f"deletion_iphone_tests/{run_id}", app=app)
        identity = header_is_complete(request.headers, app=app)
        if identity:
            return run_deletion(app=app, api_key=key, sandbox_root=root, identity=identity)
        if request.headers.get("Authorization") or request.headers.get("X-Authorization"):
            return {"error": "Sign in again to delete the test account."}, 401
        if request.method == "GET":
            current = root.get()
            ready = current is None or resumable_sandbox_uid(current) is not None
            return {"ready": ready}, 200, {"Cache-Control": "no-store"}
        return enroll_sandbox_account(root, project, key)
    except (FirebaseError, OSError, ValueError, requests.RequestException) as exc:
        print(f"Account deletion sandbox unavailable: {type(exc).__name__}", file=sys.stderr)
        return {"error": "Deletion sandbox is not available."}, 503


def resumable_sandbox_uid(current):
    if isinstance(current, dict) and not current.get("verified_deleted") and valid_uid(current.get("test_uid")):
        return current["test_uid"]
    return None


def enroll_sandbox_account(root, project, api_key):
    data = request.get_json(silent=True)
    token = data.get("apple_id_token") if isinstance(data, dict) else None
    if not isinstance(token, str) or not token or len(token) > 8192:
        return {"error": "An Apple identity token is required."}, 400
    claimed = False
    current = root.get()
    enrolled_uid = resumable_sandbox_uid(current)

    def claim(current):
        nonlocal claimed
        claimed = current is None
        return {"enrolling": True} if claimed else current

    if enrolled_uid is None:
        root.transaction(claim)
        if not claimed:
            return {"error": "This test code has already been used."}, 409
    response = requests.post(
        "https://identitytoolkit.googleapis.com/v1/accounts:signInWithIdp",
        params={"key": api_key},
        json={
            "requestUri": f"https://{project}.firebaseapp.com/__/auth/handler",
            "postBody": urlencode({"providerId": APPLE_PROVIDER, "id_token": token}),
            "returnSecureToken": True,
            "autoCreate": enrolled_uid is None,
        },
        timeout=(3, 10),
    )
    if not response.ok:
        if claimed:
            root.delete()
        try:
            body = response.json()
        except ValueError:
            body = None
        error = body.get("error") if isinstance(body, dict) else None
        message = error.get("message") if isinstance(error, dict) else None
        reason, _, detail = message.partition(" : ") if isinstance(message, str) else ("", "", "")
        if reason not in APPLE_SANDBOX_SIGN_IN_ERRORS:
            reason = "PROVIDER_REJECTED"
        elif reason == "INVALID_IDP_RESPONSE" and re.search(r"\baudience\b|\baud\b", detail, re.IGNORECASE):
            reason = "APPLE_TOKEN_AUDIENCE_MISMATCH"
        print(f"Sandbox Apple sign-in failed: HTTP {response.status_code} {reason}", file=sys.stderr)
        return {"error": f"Apple sign-in was not accepted by the sandbox ({reason})."}, 502
    login = response.json()
    uid = login.get("localId")
    if enrolled_uid is not None:
        if uid != enrolled_uid or login.get("isNewUser") is True or not login.get("idToken"):
            return {"error": "Resume with the same Apple account used to start this test."}, 409
        return {"uid": uid, "id_token": login["idToken"]}, 200, {"Cache-Control": "no-store"}
    if login.get("isNewUser") is not True or not valid_uid(uid) or not login.get("idToken"):
        root.delete()
        return {"error": "The test requires a newly created Apple account, not an existing sandbox user."}, 409
    root.set({
        "test_uid": uid,
        "users": {uid: {"Uid": uid, "Username": "iphone-deletion-test"}},
        "chats": {"fixture": {"CustomerID": uid, "messages": {"example": {"text": "Deletion test fixture"}}}},
    })
    return {"uid": uid, "id_token": login["idToken"]}, 201, {"Cache-Control": "no-store"}


def run_deletion(*, app=None, api_key=None, sandbox_root=None, identity=None, test_kind=None):
    firebase_app = {"app": app} if app else {}
    identity = identity or header_is_complete(request.headers, **firebase_app)
    if not identity:
        return {"error": "Sign in again to delete your account."}, 401
    token, uid = identity
    if not valid_uid(uid) or (not app and uid in (APP_OWNER_UID, server_user.get("localId"))):
        return {"error": "This account cannot be deleted through the app."}, 403
    try:
        root = sandbox_root if sandbox_root is not None else db.reference("/")
        if sandbox_root is not None and root.child("test_uid").get() != uid:
            return {"error": "This account is not enrolled in the deletion test."}, 403
        owner_uid = None if sandbox_root is not None else APP_OWNER_UID
        if uid == owner_uid:
            return {"error": "This account cannot be deleted through the app."}, 403
        pending = root.child("account_deletions").child(uid).get()
        user = auth.get_user(uid, **firebase_app)
        providers = [provider.provider_id for provider in user.provider_data]
        apple = APPLE_PROVIDER in providers
        if test_kind is not None:
            email = (user.email or "").lower()
            if (providers != [DELETION_TEST_PROVIDERS[test_kind]] or (user.custom_claims or {}).get("admin")
                    or (test_kind == "guest" and not re.fullmatch(GUEST_EMAIL_PATTERN, email))
                    or (test_kind == "email" and (not email or email.endswith("@improvised.auth")))):
                return {"error": "The account does not match the configured deletion test type."}, 403
        if sandbox_root is not None and providers != [APPLE_PROVIDER]:
            return {"error": "The test account must use only Sign in with Apple."}, 403
        if (apple and not pending and not app and test_kind != "apple"
                and os.getenv("ACCOUNT_DELETION_APPLE_VERIFIED") != "1"):
            return {"error": "Deletion for Apple-linked accounts is not enabled. No data was deleted."}, 503
        if request.method == "GET":
            if not pending:
                deletion_appointments(root.get(), uid, int(time.time()))
            return {"apple_revocation_required": apple and not pending}, 200

        data = request.get_json(silent=True)
        if not isinstance(data, dict) or data.get("confirm") is not True:
            return {"error": "Confirm account deletion to continue."}, 400
        now = int(time.time())
        if not pending:
            deletion_appointments(root.get(), uid, now)
            if apple:
                code = data.get("apple_authorization_code")
                if not isinstance(code, str) or not code.strip() or len(code) > 4096:
                    return {"error": "Confirm with Apple again before deleting this account."}, 400
                try:
                    if sandbox_root is not None:
                        revoke_apple(token, code, api_key, ios_bundle_id=APPLE_SANDBOX_BUNDLE_ID)
                    else:
                        revoke_apple(token, code, ios_bundle_id=APPLE_LIVE_BUNDLE_ID)
                except requests.HTTPError as exc:
                    status, reason = apple_revocation_error(exc.response)
                    scope = "sandbox" if sandbox_root is not None else "live"
                    print(f"Apple revocation failed ({scope}): HTTP {status} {reason}", file=sys.stderr)
                    if sandbox_root is not None:
                        return {"error": f"Apple revocation failed (HTTP {status}, {reason}). No test data was deleted."}, 503
                    raise
            root.transaction(lambda snapshot: remove_database_data(snapshot, uid, now, owner_uid))
        if sandbox_root is not None:
            after = records(root.get())
            if (uid in records(after.get("users")) or after.get("chats")
                    or uid not in records(after.get("account_deletions"))):
                raise RuntimeError("Sandbox database cleanup was not verified")
            auth.delete_user(uid, app=app)
            try:
                auth.get_user(uid, app=app)
            except auth.UserNotFoundError:
                root.child("verified_deleted").set(True)
            else:
                raise RuntimeError("Sandbox Auth deletion was not verified")
        else:
            remove_external_data(root, uid)
        return {"deleted": True}, 200
    except UnresolvedRecords:
        return {"error": "Resolve outstanding appointments or refunds before deleting your account."}, 409
    except (FirebaseError, GoogleAPIError, requests.RequestException, RuntimeError, ValueError) as exc:
        print(f"Account deletion could not finish: {type(exc).__name__}", file=sys.stderr)
        return {"error": "Account deletion could not finish. Retry from Settings."}, 503
