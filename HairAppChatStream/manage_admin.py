import argparse

import firebase_admin
from firebase_admin import auth, credentials, db
from dotenv import load_dotenv


DATABASE_URL = "https://hair-app-464511-default-rtdb.europe-west1.firebasedatabase.app"


def set_admin(uid: str, enabled: bool) -> None:
    if enabled:
        configured_uid = db.reference("admin_user").get()
        if configured_uid != uid:
            raise RuntimeError("The UID must match the protected admin_user database setting.")
        if db.reference("backend_user").get() == uid:
            raise RuntimeError("The backend account cannot be granted administrator access.")
        for existing in auth.list_users().iterate_all():
            if existing.uid != uid and (existing.custom_claims or {}).get("admin") is True:
                raise RuntimeError("Another administrator claim exists; revoke it before granting a new one.")

    user = auth.get_user(uid)
    claims = dict(user.custom_claims or {})
    if enabled:
        claims["admin"] = True
    else:
        claims.pop("admin", None)
    auth.set_custom_user_claims(uid, claims)
    auth.revoke_refresh_tokens(uid)


def main() -> None:
    load_dotenv()
    parser = argparse.ArgumentParser(description="Grant or revoke the Firebase administrator claim.")
    parser.add_argument("action", choices=("grant", "revoke"))
    parser.add_argument("uid", help="Firebase Authentication UID")
    args = parser.parse_args()
    firebase_admin.initialize_app(credentials.ApplicationDefault(), {"databaseURL": DATABASE_URL})
    set_admin(args.uid, args.action == "grant")
    print("Administrator claim updated. The affected user must sign in again.")


if __name__ == "__main__":
    main()
