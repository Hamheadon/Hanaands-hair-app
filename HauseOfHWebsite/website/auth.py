from datetime import timedelta
import traceback
from flask import Blueprint, render_template, request, redirect, session, url_for, make_response, jsonify, flash
from flask_login import login_user, login_required, logout_user, current_user
from requests import HTTPError 
from .models import User
from .db_client import auth as fb_auth, db, server_user, firebase_config
from .utils import normalize_username
from firebase_admin import auth as firebase_admin_auth
import secrets
import base64
import hashlib
import hmac
import os
import re
import requests
from urllib.parse import urlencode
from google.auth.transport import requests as google_requests
from google.oauth2 import id_token as google_id_token


auth = Blueprint('auth', __name__)
COOKIE_AGE = 60 * 60 * 24 * 7  # 1 week
GOOGLE_CLIENT_ID = "571629681586-hls48iac5pncmsf5uvhtp6u6gan59t2h.apps.googleusercontent.com"
GOOGLE_CLIENT_SECRET = os.environ.get("GOOGLE_OAUTH_WEB_CLIENT_SECRET")


def start_user_session(user, firebase_user):
    claims = firebase_admin_auth.verify_id_token(firebase_user["idToken"], check_revoked=True)
    issued_at = claims.get("iat")
    if claims.get("uid") != user.get_id() or type(issued_at) is not int:
        raise ValueError("Firebase identity does not match the profile")
    session.clear()
    session.permanent = True
    session["firebase_token_issued_at"] = issued_at
    login_user(user)


@auth.route('/login', methods=['GET', 'POST'])
def login():
    if request.method == 'POST':
        try:
            data = request.get_json(force=True) if request.is_json else request.form
            email = data.get('email')
            password = data.get('password')

            if not email or not password:
                return jsonify({"message": "Please fill in all fields"}), 401
            
            fb_user = fb_auth.sign_in_with_email_and_password(email, password)
            user = User.load_user(fb_user['localId'])
            if not user.get_id():
                return jsonify({"message": "Your profile is unavailable. Please contact support."}), 403
            start_user_session(user, fb_user)
            return jsonify({"message": "success"}), 200
        except HTTPError:
            return jsonify({"message": "Invalid credentials"}), 401
        except Exception as e:
            print(f"Login error: {type(e).__name__}")
            return jsonify({"message": "Server error. Please try again."}), 500
    else:
        if current_user.is_authenticated:
            return redirect(url_for('views.home', is_admin=current_user.is_admin))
    
    return render_template("login.html", last_login_email=request.cookies.get("last_login_email"))

@auth.route("/sign_up", methods=['GET', 'POST'])
def sign_up():
    if request.method == 'POST':
        try:
            data = request.get_json(force=True) if request.is_json else request.form
            email = data.get('email')
            password = data.get('password')
            username = data.get('username')

            if not email or not password or not username:
                return jsonify({"message": "Please fill in all fields"}), 401
            
            if len(password) < 6:
                return jsonify({"message": "Password must be at least 6 characters"}), 401
            username = normalize_username(username)
            if username is None:
                return jsonify({"message": "Username must be 3-20 letters, numbers, or underscores"}), 400
            existing = db.child("users").order_by_child("Username").equal_to(username).get(
                token=server_user["idToken"]).val()
            if existing:
                return jsonify({"message": "That username is taken"}), 409
            
            fb_user = fb_auth.create_user_with_email_and_password(email, password)
            db.child("users").child(fb_user["localId"]).set(
                {"Uid": fb_user["localId"], "Username": username}, token=fb_user["idToken"])
            # update_display_name(fb_user, username)
            # fb_auth.send_email_verification(fb_user['idToken'])
            response = make_response(jsonify({"message": "success"}), 200)
            # response.set_cookie("user_uid", fb_user['localId'], max_age=COOKIE_AGE) # 1 week
            response.set_cookie("last_login_email", email, max_age=COOKIE_AGE) # 1 week
            return response

        except HTTPError:
            return jsonify({"message": "Unable to create the account with those details"}), 400
        except Exception as e:
            print(f"Sign up error: {type(e).__name__}")
            return jsonify({"message": "Unable to create your profile. Please contact support."}), 500

    return render_template("sign_up.html")

@auth.route('/forgot-password', methods=['GET', 'POST'])
def forgot_password():
    if request.method == 'POST':
        try:
            data = request.get_json(force=True) if request.is_json else request.form
            email = data.get('email')

            if not email:
                return jsonify({"message": "Please provide an email address"}), 400
            
            # Firebase admin SDK to send password reset email
            try:
                # Send password reset email
                fb_auth.send_password_reset_email(email)
                
                return jsonify({
                    "message": "Password reset email sent successfully",
                    "success": True
                }), 200
            except Exception as e:
                print(f"Password reset error: {e}")
                # Don't reveal if email exists for security reasons
                return jsonify({
                    "message": "If an account with this email exists, you will receive a password reset link.",
                    "success": True
                }), 200
                
        except Exception as e:
            print(f"Forgot password error: {e}")
            return jsonify({"message": "An error occurred. Please try again."}), 500
    
    return render_template("forgot_password.html")

@auth.route('/reset-password', methods=['GET', 'POST'])
def reset_password():
    """
    This route handles the reset password page.
    Firebase sends a link like: /reset-password?oobCode=ABC123&mode=resetPassword
    """
    if request.method == 'GET':
        oob_code = request.args.get('oobCode')
        mode = request.args.get('mode')
        
        if not oob_code or mode != 'resetPassword':
            return redirect(url_for('auth.login'))
        
        return render_template("reset_password.html", oob_code=oob_code)
    
    elif request.method == 'POST':
        try:
            data = request.get_json(force=True) if request.is_json else request.form
            oob_code = data.get('oob_code')
            new_password = data.get('new_password')
            confirm_password = data.get('confirm_password')
            
            if not oob_code or not new_password or not confirm_password:
                return jsonify({"message": "All fields are required"}), 400
            
            if new_password != confirm_password:
                return jsonify({"message": "Passwords do not match"}), 400
            
            if len(new_password) < 6:
                return jsonify({"message": "Password must be at least 6 characters"}), 400
            
            try:
                response = requests.post(
                    "https://identitytoolkit.googleapis.com/v1/accounts:resetPassword",
                    params={"key": firebase_config["apiKey"]},
                    json={"oobCode": oob_code, "newPassword": new_password},
                    timeout=15,
                )
                response.raise_for_status()
                return jsonify({
                    "message": "Password reset successfully",
                    "success": True
                }), 200
            except requests.HTTPError as exc:
                try:
                    error_code = exc.response.json().get("error", {}).get("message")
                except (AttributeError, ValueError):
                    error_code = None
                if error_code in ("INVALID_OOB_CODE", "EXPIRED_OOB_CODE"):
                    return jsonify({"message": "Reset link has expired or is invalid. Please request a new one."}), 400
                print(f"Password reset failed: {type(exc).__name__}")
                return jsonify({"message": "Failed to reset password. Please try again."}), 502
            except requests.RequestException as exc:
                print(f"Password reset request failed: {type(exc).__name__}")
                return jsonify({"message": "Failed to reset password. Please try again."}), 502
                
        except Exception as e:
            print(f"Reset password error: {e}")
            return jsonify({"message": "An error occurred. Please try again."}), 500
        
@auth.route("/google-login", methods=['POST'])
def google_login():
    if not GOOGLE_CLIENT_SECRET:
        return jsonify({"message": "Google sign-in is not configured"}), 503
    code_verifier = secrets.token_urlsafe(64)
    hashed = hashlib.sha256(code_verifier.encode('ascii')).digest()
    code_challenge = base64.urlsafe_b64encode(hashed).decode('utf-8').replace('=', '')
    session['code_verifier'] = code_verifier
    state = secrets.token_urlsafe(32)
    session['google_oauth_state'] = state
    
    oauth={
        "client_id": GOOGLE_CLIENT_ID,
        "redirect_uri": url_for('auth.google_auth_callback', _external=True),
        "response_type": "code",
        "scope": "openid email profile",
        "code_challenge": code_challenge,
        "code_challenge_method": "S256",
        "state": state,
        "prompt": "select_account"
    }
    google_auth_url = "https://accounts.google.com/o/oauth2/v2/auth?" + urlencode(oauth)
    return jsonify({"auth_url": google_auth_url}), 200

@auth.route('/auth/google/callback', methods=['GET'])
def google_auth_callback():
    code = request.args.get('code')
    state = request.args.get('state')
    expected_state = session.pop('google_oauth_state', None)
    verifier = session.pop('code_verifier', None)
    if not code or not state or not expected_state or not verifier or not hmac.compare_digest(state, expected_state):
        flash("Google sign-in could not be verified.", "error")
        return redirect(url_for('auth.login'))
    # Exchange code for tokens and authenticate user
    
    fb_user = None
    try:
        # Exchange code for tokens
        token_url = "https://oauth2.googleapis.com/token"
        data = {
            "code": code,
            "code_verifier": verifier,
            "client_id": GOOGLE_CLIENT_ID,
            "client_secret": GOOGLE_CLIENT_SECRET,
            "redirect_uri": url_for('auth.google_auth_callback', _external=True),
            "grant_type": "authorization_code"
        }
        token_response = requests.post(token_url, data=data, timeout=15)
        token_response.raise_for_status()
        tokens = token_response.json()
        id_token = tokens.get("id_token")
        
        if not id_token:
            return redirect(url_for('auth.login'))
        
        decoded_google_token = google_id_token.verify_oauth2_token(
            id_token, google_requests.Request(), GOOGLE_CLIENT_ID)
        email = decoded_google_token.get('email')
        google_uid = decoded_google_token.get('sub')
        
        if not email or not google_uid or decoded_google_token.get("email_verified") is not True:
            flash("Google did not verify the account email.", "error")
            return redirect(url_for('auth.login'))
        
        firebase_response = requests.post(
            "https://identitytoolkit.googleapis.com/v1/accounts:signInWithIdp",
            params={"key": firebase_config["apiKey"]},
            json={
                "postBody": urlencode({"id_token": id_token, "providerId": "google.com"}),
                "requestUri": url_for('auth.google_auth_callback', _external=True),
                "returnSecureToken": True,
            },
            timeout=15,
        )
        firebase_response.raise_for_status()
        fb_user = firebase_response.json()
        uid = fb_user["localId"]
        user = User.load_user(uid)
        if not user.get_id():
            for _ in range(5):
                username = "user_" + secrets.token_hex(6)
                existing = db.child("users").order_by_child("Username").equal_to(username).get(
                    token=server_user["idToken"]).val()
                if not existing:
                    break
            else:
                raise RuntimeError("Unable to create a unique profile")
            db.child("users").child(uid).set(
                {"Uid": uid, "Username": username}, token=fb_user["idToken"])
            user = User.load_user(uid)
        start_user_session(user, fb_user)
        return redirect(url_for('views.home'))
    except Exception as e:
        print(f"Google sign-in failed: {type(e).__name__}")
        flash("Google sign-in could not be completed.", "error")
        return redirect(url_for('auth.login'))

@auth.route('/logout', methods=['POST'])
@login_required
def logout():
    # if type(current_user) == User:
    #     print(f"Logging out user ID: {current_user.get_id()}")
    #     current_user.user_id = None  # Invalidate user ID
    # print(f"{type(current_user)} is logging out.")
    logout_user()
    session.clear()
    response = redirect(url_for('views.home'))
    response.delete_cookie("remember_token", secure=True, httponly=True, samesite="Lax")
    return response