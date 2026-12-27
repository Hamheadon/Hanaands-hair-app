from threading import Thread
import time
import sys
import pyrebase
import firebase_admin
from firebase_admin import credentials, messaging, storage as fbs, auth as firebase_auth
from firebase_admin.auth import UserRecord
import json
from google.cloud import storage as gcs
import requests
import stripe
from config import required_env

stripe.api_key = required_env("STRIPE_SECRET_KEY")
stripe.api_version = "2022-11-15"
client_secret = required_env("GOOGLE_OAUTH_CLIENT_SECRET")

CONNECT_ACCOUNT_ID = "acct_1RgadVRrPVVmpPgr"
cred = credentials.ApplicationDefault()

firebaseConfig = {
  'apiKey': "AIzaSyD7V1x3xy0R5CHe08W8oZyK7UomTWV5ODg",
  "authDomain": "hair-app-464511.firebaseapp.com",
  "databaseURL": "https://hair-app-464511-default-rtdb.europe-west1.firebasedatabase.app",
  "projectId": "hair-app-464511",
  "storageBucket": "hair-app-464511.firebasestorage.app",
  "messagingSenderId": "571629681586",
  "appId": "1:571629681586:web:e3e84f67bf7a2c20b842ab",
  "measurementId": "G-VNS9H3GV65"
}
        


firebase_admin.initialize_app(cred, options=firebaseConfig)

def send_to_topic(topic, title, body, data=None, evaded_fb_users: list[str] = None):
    condition_string = ""
    if evaded_fb_users:
        for user in evaded_fb_users:
            evaded_user_fcm_tokens: list[str] = db.child("fcm_data").child(user).child("tokens").get().val()
            if evaded_user_fcm_tokens:
                for token in evaded_user_fcm_tokens:
                    if condition_string:
                        condition_string += " && "
                    condition_string += f"'{token}' != '{user}'"
    condition_string += f"'{topic}' in topics"
    message = messaging.Message(
        notification=messaging.Notification(
            title=title,
            body=body
        ),
        data=data or {},
        topic=topic
    )
    response = messaging.send(message)
    return response

def send_to_device(device_token, title, body, data=None, page_name=None, page_data=None, image_url=None):
    """
    Sends a notification to a specific device.
    Supply either 'data' or both 'page_name' and 'page_data' to include additional information.
    """
    message = messaging.Message(
        notification=messaging.Notification(
            title=title,
            body=body,
            image=image_url
        ),
        data=data or {"page": page_name, "pageData": json.dumps(page_data)},
        token=device_token
    )
    response = messaging.send(message)
    return response

# Example condition: "'news' in topics && ('sports' in topics || 'entertainment' in topics)"

def connect_to_fire(purpose="db"):
    
    
        
    firebase = pyrebase.initialize_app(firebaseConfig)
    if purpose == "db":
        db = firebase.database()
        return db
    elif purpose == "storage":
        store = firebase.storage()
        return store
    if purpose == "auth":
        author = firebase.auth()
        return author


def refresh_server_sign_in():
    delay = 3500
    while True:
        time.sleep(delay)
        try:
            server_user.update(auth.sign_in_with_email_and_password(email, password))
        except Exception as exc:
            print(f"Backend token refresh failed: {type(exc).__name__}; retrying in 60 seconds", file=sys.stderr)
            delay = 60
        else:
            delay = 3500

db = connect_to_fire()
storage = connect_to_fire("storage")
auth = connect_to_fire("auth")
email = required_env("FIREBASE_BACKEND_EMAIL")
password = required_env("FIREBASE_BACKEND_PASSWORD")
server_user = auth.sign_in_with_email_and_password(email, password)
print(f"Authenticated as backend user: {server_user['localId']}")
# to authenticate db queries, use token=server_user['idToken']
APP_OWNER_UID = db.child("admin_user").get(token=server_user["idToken"]).val()
if not isinstance(APP_OWNER_UID, str) or not APP_OWNER_UID.strip():
    raise RuntimeError("The Firebase admin_user setting must contain the administrator's UID")
if server_user.get("localId") == APP_OWNER_UID:
    raise RuntimeError("The backend Firebase account must be separate from the administrator")
Thread(target=refresh_server_sign_in, daemon=True).start()

def delete_in_storage(path):
    """ This method should use the requests library to delete a file in Firebase Storage."""
    # URL encode the path to handle special characters like '/'
    import urllib.parse
    encoded_path = urllib.parse.quote(path, safe='')
    
    url = f"https://firebasestorage.googleapis.com/v0/b/hair-app-464511.firebasestorage.app/o/{encoded_path}"
    headers = {
        "Authorization": f"Bearer {server_user['idToken']}",
        "Content-Type": "application/json"
    }
    response = requests.delete(url, headers=headers)
    if response.status_code == 204:
        print("File deleted successfully.")
    else:
        print(f"Failed to delete file: {response.status_code} - {response.text}")

def delete_storage_directory(directory_path):
    # Ensure directory path ends with '/'
    if not directory_path.endswith('/'):
        directory_path += '/'

    # bucket = client.bucket(firebaseConfig['storageBucket'])
    bucket = fbs.bucket()
    
    # List and delete all blobs in the directory
    blobs = bucket.list_blobs(prefix=directory_path)
    delete_count = 0
    
    for blob in blobs:
        print(f"Deleting {blob.name}")
        blob.delete()
        delete_count += 1
    
    print(f"Deleted {delete_count} files in directory: {directory_path}")
    return delete_count


# Example usage of delete_in_storage
# delete_storage_directory("users/jeremiah")


