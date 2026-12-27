from flask import Blueprint, request
from flask_restful import reqparse
import requests
import sys
from urllib.parse import urlencode
from utils import *
from db_client import *
account_view = Blueprint("accounts", __name__)



APPLE_PROVIDER = "apple.com"
FIREBASE_TOKEN_TIMEOUT = (3, 10)


def _firebase_token_exchange(url, **payload):
    try:
        response = requests.post(url, timeout=FIREBASE_TOKEN_TIMEOUT, **payload)
        if response.status_code in (400, 401):
            return None, 401
        response.raise_for_status()
        result = response.json()
    except requests.RequestException as exc:
        print(f"Firebase token exchange failed: {type(exc).__name__}", file=sys.stderr)
        return None, 502
    if not isinstance(result, dict):
        print("Firebase token exchange returned an invalid response", file=sys.stderr)
        return None, 502
    return result, 200


@account_view.route("/role", methods=["GET"])
def account_role():
    authenticated = header_is_complete(request.headers)
    if not authenticated:
        return {"error": "Unauthorized"}, 401
    token, uid = authenticated
    return {"is_admin": is_verified_owner(token, uid, APP_OWNER_UID)}, 200


@account_view.route("/apple/sign_in", methods=["POST"])
def apple_sign_in():
    data = request.get_json(silent=True)
    apple_id_token = data.get("id_token") if isinstance(data, dict) else None
    if not isinstance(apple_id_token, str) or not apple_id_token.strip():
        return {"error": "Apple ID token is required"}, 400

    url = f"https://identitytoolkit.googleapis.com/v1/accounts:signInWithIdp?key={firebaseConfig['apiKey']}"
    result, status = _firebase_token_exchange(url, json={
        "requestUri": "http://localhost",
        "postBody": urlencode({"id_token": apple_id_token, "providerId": APPLE_PROVIDER}),
        "returnSecureToken": True,
    })
    if result is None:
        return {"error": "Apple sign-in was rejected" if status == 401 else "Apple sign-in is unavailable"}, status
    try:
        expires_in = int(result["expiresIn"])
    except (KeyError, TypeError, ValueError, OverflowError):
        expires_in = 0
    if expires_in <= 0 or not all(
        isinstance(result.get(key), str) and result[key] for key in ("refreshToken", "localId", "idToken")
    ):
        print("Firebase sign-in returned incomplete credentials", file=sys.stderr)
        return {"error": "Apple sign-in is unavailable"}, 502
    return {
        "refresh_token": result["refreshToken"],
        "local_id": result["localId"],
        "expires_in": expires_in,
        "db_token": result["idToken"],
        "user_id": result["localId"],
    }, 200, {"Cache-Control": "no-store"}


@account_view.route('/apple/refresh', methods=['POST'])
def refresh_token():
    data = request.get_json(silent=True)
    token = data.get("refresh_token") if isinstance(data, dict) else None
    if not isinstance(token, str) or not token.strip():
        return {"error": "A Firebase refresh token is required"}, 400

    url = f"https://securetoken.googleapis.com/v1/token?key={firebaseConfig['apiKey']}"
    result, status = _firebase_token_exchange(url, data={"grant_type": "refresh_token", "refresh_token": token})
    if result is None:
        return {"error": "Token refresh was rejected" if status == 401 else "Token refresh is unavailable"}, status
    id_token, refresh = result.get("id_token"), result.get("refresh_token", token)
    if not isinstance(id_token, str) or not id_token or not isinstance(refresh, str) or not refresh:
        print("Firebase refresh returned incomplete credentials", file=sys.stderr)
        return {"error": "Token refresh is unavailable"}, 502
    return {"db_token": id_token, "refresh_token": refresh}, 200, {"Cache-Control": "no-store"}


access_token_args = reqparse.RequestParser()
access_token_args.add_argument("code", type=str, help="Authorization code is required", required=True)
access_token_args.add_argument("client_id", type=str, help="Client ID is required", required=True)
access_token_args.add_argument("redirect_uri", type=str, help="Redirect URI is required", required=True)
access_token_args.add_argument("code_verifier", type=str, help="Code verifier is required", required=True)

@account_view.route("/oauth/token", methods=["POST"])
def oauth_token():
    print("POST for token", file=sys.stdout)
    args = access_token_args.parse_args()
    args.update({"client_secret": client_secret, "grant_type": "authorization_code"})
    response = requests.post("https://oauth2.googleapis.com/token", data=args)  
    resp_json = response.json()
    return resp_json, response.status_code


@account_view.route("/reset_password", methods=["POST"])
def reset_password():
    data = request.get_json(silent=True)
    email = data.get("email") if isinstance(data, dict) else None
    if not isinstance(email, str) or not email.strip():
        return {"error": "Email is required"}, 400
    try:
        auth.send_password_reset_email(email.strip())
    except requests.RequestException as exc:
        print(f"Password reset request failed: {type(exc).__name__}", file=sys.stderr)
        return {"error": "Unable to send password reset email"}, 502
    return {"message": "Password reset email sent"}, 200