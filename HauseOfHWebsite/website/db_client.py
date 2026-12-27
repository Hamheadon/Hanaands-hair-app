import os
import sys
import time
from threading import Thread

import firebase_admin
import pyrebase
from firebase_admin import auth as firebase_auth, credentials


def required_env(name):
    value = os.environ.get(name)
    if not value or not value.strip():
        raise RuntimeError(f"Required environment variable {name} is not set")
    return value


firebase_config = {
    "apiKey": "AIzaSyD7V1x3xy0R5CHe08W8oZyK7UomTWV5ODg",
    "authDomain": "hair-app-464511.firebaseapp.com",
    "databaseURL": "https://hair-app-464511-default-rtdb.europe-west1.firebasedatabase.app",
    "projectId": "hair-app-464511",
    "storageBucket": "hair-app-464511.firebasestorage.app",
}
firebase_admin.initialize_app(credentials.ApplicationDefault(), options=firebase_config)
firebase = pyrebase.initialize_app(firebase_config)
db = firebase.database()
storage = firebase.storage()
auth = firebase.auth()

email = required_env("FIREBASE_BACKEND_EMAIL")
password = required_env("FIREBASE_BACKEND_PASSWORD")
server_user = auth.sign_in_with_email_and_password(email, password)


def refresh_server_sign_in():
    delay = 3500
    while True:
        time.sleep(delay)
        try:
            server_user.update(auth.sign_in_with_email_and_password(email, password))
        except Exception as exc:
            print(f"Website Firebase session refresh failed: {type(exc).__name__}", file=sys.stderr)
            delay = 60
        else:
            delay = 3500


def get_admin_uid():
    uid = db.child("admin_user").get(token=server_user["idToken"]).val()
    if not isinstance(uid, str) or not uid.strip():
        raise RuntimeError("The Firebase admin_user setting must contain the administrator's UID")
    return uid


def user_id_token(uid):
    custom_token = firebase_auth.create_custom_token(uid)
    if isinstance(custom_token, bytes):
        custom_token = custom_token.decode("utf-8")
    result = auth.sign_in_with_custom_token(custom_token)
    token = result.get("idToken")
    if not token or firebase_auth.verify_id_token(token, check_revoked=True).get("uid") != uid:
        raise RuntimeError("Unable to authenticate the website user with Firebase")
    return token


Thread(target=refresh_server_sign_in, daemon=True).start()
