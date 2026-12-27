from flask import Flask
from flask_login import LoginManager
from flask_limiter import Limiter
from flask_limiter.util import get_remote_address
from flask import abort, request, session
from datetime import timedelta
import hmac
import os
import secrets
from dotenv import load_dotenv

load_dotenv()

def create_app():
    app = Flask(__name__)
    Limiter(get_remote_address, app=app, default_limits=[f"{os.getenv('RATE_LIMIT_PER_MINUTE', '25')} per minute"]) # rate limit to 25 requests per minute for security
    secret_key = os.getenv("SECRET_KEY")
    if not secret_key or secret_key == "default_secret_key":
        raise RuntimeError("A strong SECRET_KEY must be configured")
    app.config.update(
        SECRET_KEY=secret_key,
        SESSION_COOKIE_HTTPONLY=True,
        SESSION_COOKIE_SECURE=True,
        SESSION_COOKIE_SAMESITE="Lax",
        REMEMBER_COOKIE_HTTPONLY=True,
        REMEMBER_COOKIE_SECURE=True,
        REMEMBER_COOKIE_SAMESITE="Lax",
        PERMANENT_SESSION_LIFETIME=timedelta(days=7),
    )

    def csrf_token():
        if "csrf_token" not in session:
            session["csrf_token"] = secrets.token_urlsafe(32)
        return session["csrf_token"]

    app.jinja_env.globals["csrf_token"] = csrf_token

    @app.before_request
    def verify_csrf():
        if request.method in ("POST", "PUT", "PATCH", "DELETE"):
            expected = session.get("csrf_token")
            supplied = request.headers.get("X-CSRF-Token") or request.form.get("csrf_token")
            if not isinstance(expected, str) or not isinstance(supplied, str) or not hmac.compare_digest(expected, supplied):
                abort(400, description="Invalid or missing request token")

    from .models import User
    from .db_client import firebase_auth
    from .views import views
    from .auth import auth
    app.register_blueprint(views, url_prefix="/")
    app.register_blueprint(auth, url_prefix="/")

    login_manager = LoginManager()
    login_manager.login_view = "auth.login"
    login_manager.init_app(app)

    @login_manager.user_loader
    def load_user(id):
        issued_at = session.get("firebase_token_issued_at")
        if type(issued_at) is not int:
            return None
        try:
            record = firebase_auth.get_user(id)
        except firebase_auth.UserNotFoundError:
            return None
        if record.disabled or issued_at * 1000 < record.tokens_valid_after_timestamp:
            return None
        return User.load_user(id)

    return app

app = create_app()