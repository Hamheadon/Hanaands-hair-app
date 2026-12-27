from flask import Blueprint, request
from firebase_admin.exceptions import FirebaseError
import sys
from utils import header_is_complete, is_verified_owner
from db_client import db, send_to_device, send_to_topic, APP_OWNER_UID, messaging, server_user
import traceback

notif_view = Blueprint("notifications", __name__)

@notif_view.route("/register", methods=["POST"])
def register_notification():
    print("POST request for notification registration", file=sys.stdout)
    auth_tuple = header_is_complete(request.headers)
    if not auth_tuple:
        return {"error": "Unauthorized"}, 401
    auth_token, user_id = auth_tuple
    data = request.get_json(silent=True)
    if not isinstance(data, dict):
        return {"error": "JSON object is required"}, 400
    fcm_token = data.get("token")
    if not user_id or not fcm_token:
        return {"error": "User ID and FCM token are required"}, 400
    try:

        # Update the user's FCM token
        current_fcm_tokens = db.child("fcm_data").child(user_id).child("tokens").get(token=auth_token).val()
        if not current_fcm_tokens:
            current_fcm_tokens = []
        if fcm_token not in current_fcm_tokens:
            current_fcm_tokens.append(fcm_token)
        if user_id != APP_OWNER_UID: # Don't subscribe the app owner to topics
            current_tags = db.child("fcm_data").child(user_id).child("tags").get(token=auth_token).val() or ["hairDo"]
            if current_tags:
                for tag in current_tags:
                    messaging.subscribe_to_topic(fcm_token, tag)
          
            if len(current_tags) == 1:
                db.child("fcm_data").child(user_id).child("tags").set(current_tags, token=auth_token)
            print(f"Subscribed {user_id} to topics: {current_tags}", file=sys.stdout)
        else:
            print("App owner does not subscribe to topics", file=sys.stdout)
        db.child("fcm_data").child(user_id).child("tokens").set(current_fcm_tokens, token=auth_token)
        return {"message": "FCM token registered successfully"}, 200
    except Exception as e:
        print(f"Error registering FCM token: {e}", file=sys.stderr)
        return {"error": "Error registering FCM token"}, 500

@notif_view.route("/unregister", methods=["POST"])
def unregister_notification():
    print("POST request for notification unregistration", file=sys.stdout)
    auth_tuple = header_is_complete(request.headers)
    if not auth_tuple:
        return {"error": "Unauthorized"}, 401
    auth_token, user_id = auth_tuple
    data = request.get_json(silent=True)
    if not isinstance(data, dict):
        return {"error": "JSON object is required"}, 400
    fcm_token = data.get("token")
    if not fcm_token:
        return {"error": "FCM token is required"}, 400
    try:
        
        # Remove the user's FCM token
        current_fcm_data = db.child("fcm_data").child(user_id).get(token=auth_token).val()
        if not current_fcm_data:
            return {"error": "FCM data not found for user"}, 404
        current_fcm_tokens = current_fcm_data.get("tokens", [])
        if current_fcm_tokens and fcm_token in current_fcm_tokens:
            # Unsubscribe from all topics
            for topic in current_fcm_data.get("tags", []):
                messaging.unsubscribe_from_topic(fcm_token, topic)
            current_fcm_tokens.remove(fcm_token)
            db.child("fcm_data").child(user_id).child("tokens").set(current_fcm_tokens, token=auth_token)
            return {"message": "FCM token unregistered successfully"}, 200
        else:
            return {"error": "FCM token not found"}, 404
    except Exception as e:
        print(f"Error unregistering FCM token: {e}", file=sys.stderr)
        return {"error": "Error unregistering FCM token"}, 500


@notif_view.route("/publish", methods=["POST"])
def publish_notification():
    print("POST request for notification publishing", file=sys.stdout)
    auth_tuple = header_is_complete(request.headers)
    if not auth_tuple:
        return {"error": "Unauthorized"}, 401
    auth_token, user_id = auth_tuple
    data = request.get_json(silent=True)
    if not isinstance(data, dict):
        return {"error": "JSON object is required"}, 400
    title = data.get("title")
    body = data.get("body")
    topic = data.get("topic")
    toAdmin = data.get("toAdmin", False)
    if not isinstance(toAdmin, bool):
        return {"error": "toAdmin must be a boolean"}, 400

    target_user_id = data.get("target_user_id")
    if not title or not body:
        return {"error": "Title and body are required"}, 400
    if not target_user_id and not topic and not toAdmin:
        return {"error": "No notification target specified"}, 400
    if not toAdmin and not is_verified_owner(auth_token, user_id, APP_OWNER_UID):
        return {"error": "Forbidden"}, 403
    notif_data = data.get("data", {})
    try:
        recipient_id = APP_OWNER_UID if toAdmin else target_user_id
        if not recipient_id and not toAdmin:
            send_to_topic(topic, title, body, data=notif_data)
        else:
            # Socket presence is account-wide and does not tell us which devices can display an alert.
            device_tokens = (db.child("fcm_data").child(recipient_id).child("tokens")
                             .get(token=server_user["idToken"]).val() or [])
            if not device_tokens:
                return ({"error": "No device tokens found for the app owner"}, 404) if toAdmin else ("", 204)
            failed = 0
            for token in device_tokens:
                try:
                    send_to_device(token, title, body, data=notif_data)
                except FirebaseError as exc:
                    failed += 1
                    print(f"Notification send to a registered device failed: {type(exc).__name__}", file=sys.stderr)
            if failed == len(device_tokens):
                return {"error": "No registered device accepted the notification"}, 502
            if failed:
                return {"message": "Notification accepted by some registered devices",
                        "accepted": len(device_tokens) - failed, "failed": failed}, 200
        return {"message": "Notification sent successfully"}, 200
    except Exception as e:
        traceback.print_exc(file=sys.stderr)
        print(f"Error sending notification: {e}", file=sys.stderr)
        return {"error": "Error sending notification"}, 500