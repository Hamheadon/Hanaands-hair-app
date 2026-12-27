import argparse
import os

import firebase_admin
from firebase_admin import auth, credentials, db

from chat_merge import merge_customer_chats, records
from manage_admin import DATABASE_URL

PROJECT_ID = "hair-app-464511"


def merge_existing_chats(snapshot, uid, expected_count):
    snapshot = records(snapshot)
    if (uid in (snapshot.get("admin_user"), snapshot.get("backend_user"))
            or uid not in (snapshot.get("users") or {})
            or uid in (snapshot.get("account_deletions") or {})):
        raise ValueError("The UID is not eligible for a chat merge.")
    count = sum(chat.get("CustomerID") == uid for chat in (snapshot.get("chats") or {}).values())
    if count != expected_count:
        raise ValueError(f"Expected {expected_count} conversations; found {count}. No changes saved.")
    merge_customer_chats(snapshot, uid)
    return snapshot


def main():
    parser = argparse.ArgumentParser(description="Preview or merge chats for one Firebase customer.")
    parser.add_argument("uid", help="Exact Firebase Authentication UID of the test customer")
    parser.add_argument("--expect-chats", type=int, required=True)
    parser.add_argument("--apply", action="store_true", help="Commit the merge; otherwise, only preview")
    args = parser.parse_args()
    if args.expect_chats < 2 or not args.uid or any(c in ".#$[]/\\" or ord(c) < 32 for c in args.uid):
        parser.error("Supply a valid UID and at least two expected conversations.")
    if any(os.getenv(name) for name in ("FIREBASE_AUTH_EMULATOR_HOST", "FIREBASE_DATABASE_EMULATOR_HOST")):
        parser.error("This production-only command cannot run with Firebase emulators enabled.")

    app = firebase_admin.initialize_app(credentials.ApplicationDefault(), {
        "projectId": PROJECT_ID, "databaseURL": DATABASE_URL,
    })
    user = auth.get_user(args.uid, app=app)
    if (user.disabled or not user.provider_data or (user.custom_claims or {}).get("admin")
            or (user.email or "").lower().endswith("@improvised.auth")):
        parser.error("The UID must belong to an active, non-admin customer.")
    root = db.reference("/", app=app)
    if args.apply:
        root.transaction(lambda snapshot: merge_existing_chats(snapshot, args.uid, args.expect_chats))
        print(f"Merged {args.expect_chats} conversations into one.")
    else:
        preview = {
            "admin_user": root.child("admin_user").get(),
            "backend_user": root.child("backend_user").get(),
            "users": {args.uid: True} if root.child("users").child(args.uid).get() is not None else {},
            "account_deletions": {args.uid: True} if root.child("account_deletions").child(args.uid).get() is not None else {},
            "chats": root.child("chats").order_by_child("CustomerID").equal_to(args.uid).get(),
        }
        merge_existing_chats(preview, args.uid, args.expect_chats)
        print(f"Would merge {args.expect_chats} conversations into one. No changes saved.")


if __name__ == "__main__":
    main()
