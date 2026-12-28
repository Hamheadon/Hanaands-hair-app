import sys
from urllib.parse import urlsplit
from flask import Flask, request, jsonify, session
from flask_socketio import SocketIO, disconnect
from db_client import *
from threading import Lock
from appointments import appointment_view, sandbox_view
from notifications import notif_view
from accounts import account_view
from onboarding import onboarding_view
from reports import reports_view
from profile_images import profile_images_view
from account_deletion import deletion_view
from utils import header_is_complete, is_verified_owner



app = Flask(__name__)
socketIO = SocketIO(app, cors_allowed_origins="*")

app.register_blueprint(appointment_view, url_prefix="/appointments")
app.register_blueprint(sandbox_view, url_prefix="/booking-sandbox/appointments")
app.register_blueprint(notif_view, url_prefix="/notifications")
app.register_blueprint(account_view, url_prefix="/accounts")
app.register_blueprint(deletion_view, url_prefix="/accounts")
app.register_blueprint(onboarding_view, url_prefix="/onboarding")
app.register_blueprint(reports_view, url_prefix="/reports")
app.register_blueprint(profile_images_view, url_prefix="/accounts/profile-images")
ADMIN_UID = APP_OWNER_UID

online_users = {}
socket_users = {}
socket_auth_tokens = {}
users_lock = Lock()


def publish_online_users():
    try:
        db.child("online_users").set(list(online_users), token=server_user["idToken"])
    except Exception as exc:
        print(f"Unable to update online users: {type(exc).__name__}", file=sys.stderr)


def valid_firebase_key(value):
    return (
        isinstance(value, str) and bool(value)
        and not any(char in value for char in ".#$[]/")
        and not any(ord(char) < 32 or ord(char) == 127 for char in value)
    )


def valid_socket_identity(token, uid):
    if uid == ADMIN_UID:
        return is_verified_owner(token, uid, ADMIN_UID)
    if not isinstance(token, str) or not token:
        return False
    try:
        return firebase_auth.verify_id_token(token, check_revoked=True).get("uid") == uid
    except Exception as exc:
        print(f"Socket authentication failed: {type(exc).__name__}", file=sys.stderr)
        return False


@app.route('/')
def index():
    return "WebSocket server is running!"

@app.route("/new_appointment", methods=["POST"])
def new_appointment():
    authenticated = header_is_complete(request.headers)
    if not authenticated:
        return jsonify({"error": "Unauthorized"}), 401
    backend_uid = server_user.get("localId")
    if not backend_uid or authenticated[1] != backend_uid:
        return jsonify({"error": "Forbidden"}), 403
    data = request.get_json(silent=True)
    if not isinstance(data, dict):
        return jsonify({"error": "Invalid appointment notification"}), 400
    user_id, appointment_id = data.get("user_id"), data.get("new_appointment_id")
    if not valid_firebase_key(user_id) or not valid_firebase_key(appointment_id):
        return jsonify({"error": "Invalid appointment notification"}), 400
    try:
        appointment = db.child("Appointments").child(appointment_id).get(token=server_user["idToken"]).val()
    except Exception as exc:
        print(f"Unable to verify appointment notification: {type(exc).__name__}", file=sys.stderr)
        return jsonify({"error": "Unable to verify appointment"}), 503
    if not isinstance(appointment, dict) or appointment.get("CustomerID") != user_id:
        return jsonify({"error": "Appointment not found"}), 404
    with users_lock:
        recipient_sids = [(sid, socket_auth_tokens.get(sid)) for sid in online_users.get(user_id, [])]
    recipient_sids = [sid for sid, token in recipient_sids if valid_socket_identity(token, user_id)]
    if not recipient_sids:
        return jsonify({"status": "error", "message": "User not online"}), 400
    payload = {"new_appointment_id": appointment_id, "user_id": user_id}
    for sid in recipient_sids:
        socketIO.emit(user_id, {"event": "new_appointment", "data": payload}, room=sid)
    return jsonify({"status": "success"}), 201

@socketIO.on('connect')
def handle_connect():
    print("Client connected: ", request.sid)

@socketIO.on("fb_auth")
def handle_authentication(data):
    if not isinstance(data, dict):
        disconnect()
        return
    user_id, token = data.get("user_id"), data.get("token")
    if not valid_firebase_key(user_id) or not isinstance(token, str) or not token:
        disconnect()
        return
    if not valid_socket_identity(token, user_id):
        print("Socket authentication failed: invalid identity or role", file=sys.stderr)
        disconnect()
        return
    with users_lock:
        existing_user = socket_users.get(request.sid)
        if existing_user and existing_user != user_id:
            print("Socket authentication failed: identity change", file=sys.stderr)
        else:
            socket_users[request.sid] = user_id
            socket_auth_tokens[request.sid] = token
            user_sids = online_users.setdefault(user_id, [])
            if request.sid not in user_sids:
                user_sids.append(request.sid)
            publish_online_users()
    if existing_user and existing_user != user_id:
        disconnect()
        return
    socketIO.emit(user_id, {"event": "auth_response", "status": "success"}, room=request.sid)


@socketIO.on("chat_message")
def handle_message(data):
    if not isinstance(data, dict):
        return {"error": "Invalid message"}
    with users_lock:
        sender_id = socket_users.get(request.sid)
        sender_token = socket_auth_tokens.get(request.sid)
    target_user = data.get("target_user")
    target_user = ADMIN_UID if target_user == "admin" else target_user
    chat_id, message = data.get("chatID"), data.get("message")
    if (not sender_id or data.get("sender_id") != sender_id
            or not valid_firebase_key(target_user) or not valid_firebase_key(chat_id)
            or not isinstance(message, dict) or not valid_firebase_key(message.get("messageID"))):
        print("Rejected invalid or unauthenticated chat message", file=sys.stderr)
        return {"error": "Invalid or unauthorized message"}
    if not valid_socket_identity(sender_token, sender_id):
        return {"error": "Invalid or unauthorized message"}
    try:
        customer_id = db.child("chats").child(chat_id).child("CustomerID").get(
            token=server_user["idToken"]).val()
        if not customer_id or not (
            (sender_id == customer_id and target_user == ADMIN_UID)
            or (sender_id == ADMIN_UID and target_user == customer_id)
        ):
            print("Rejected message from a nonparticipant", file=sys.stderr)
            return {"error": "Invalid or unauthorized message"}
        stored_message = db.child("chats").child(chat_id).child("messages").child(
            message["messageID"]).get(token=server_user["idToken"]).val()
        if (not isinstance(stored_message, dict) or stored_message.get("senderID") != sender_id
                or stored_message.get("chatID") != chat_id):
            print("Rejected unverified chat message", file=sys.stderr)
            return {"error": "Invalid or unauthorized message"}
        with users_lock:
            deliveries = [
                (uid, sid, socket_auth_tokens.get(sid))
                for uid in dict.fromkeys((target_user, sender_id))
                for sid in online_users.get(uid, [])
                if sid != request.sid
            ]
        delivered = False
        for uid, sid, token in deliveries:
            if not valid_socket_identity(token, uid):
                continue
            socketIO.emit(uid, {
                "event": "chat_message",
                "sender_id": sender_id,
                "message": stored_message,
                "chatID": chat_id,
            }, room=sid)
            delivered |= uid == target_user
        return {"status": "delivered" if delivered else "offline"}
    except requests.HTTPError as exc:
        original = exc.args[0] if exc.args else exc
        response = getattr(original, "response", None)
        status = getattr(response, "status_code", None)
        reason = getattr(response, "reason", None)
        url = getattr(response, "url", None)
        path = urlsplit(url).path if url else None
        print(f"Unable to deliver chat message: HTTPError status={status} reason={reason} path={path}",
              file=sys.stderr)
        return {"error": "Unable to deliver message"}
    except Exception as exc:
        print(f"Unable to deliver chat message: {type(exc).__name__}", file=sys.stderr)
        return {"error": "Unable to deliver message"}

@socketIO.on("disconnect")
def handle_disconnect():
    print("Client disconnected: ", request.sid)
    with users_lock:
        user_id = socket_users.pop(request.sid, None)
        socket_auth_tokens.pop(request.sid, None)
        if user_id:
            sids = online_users[user_id]
            sids.remove(request.sid)
            if not sids:
                del online_users[user_id]
            publish_online_users()


# def app(*args, **kwargs):
if __name__ == "__main__":
    print("Starting WebSocket server...")
    socketIO.run(app, port=5002, host='0.0.0.0')