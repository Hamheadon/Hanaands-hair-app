import random
import string
import sys
from firebase_admin import auth as firebase_auth

generate_string = lambda n: ''.join(random.choice(string.ascii_uppercase + string.digits) for _ in range(n))

def header_is_complete(header, *, app=None):
    """Return the verified token and matching user ID, or False."""
    if not header:
        return False
    auth_header = header.get("Authorization") or header.get("X-Authorization", "")
    parts = auth_header.split()
    user_id = header.get("X-User-Id")
    if len(parts) != 2 or parts[0].lower() != "bearer" or not user_id:
        return False
    token = parts[1]
    try:
        kwargs = {"app": app} if app is not None else {}
        claims = firebase_auth.verify_id_token(token, check_revoked=True, **kwargs)
    except (ValueError, firebase_auth.InvalidIdTokenError, firebase_auth.RevokedIdTokenError,
            firebase_auth.UserDisabledError) as exc:
        print(f"Error checking token validity: {type(exc).__name__}", file=sys.stderr)
        return False
    return (token, user_id) if claims.get("uid") == user_id else False


def is_verified_owner(token, user_id, owner_uid, *, app=None):
    if user_id != owner_uid or not isinstance(token, str) or not token:
        return False
    try:
        kwargs = {"app": app} if app is not None else {}
        claims = firebase_auth.verify_id_token(token, check_revoked=True, **kwargs)
    except (ValueError, firebase_auth.InvalidIdTokenError, firebase_auth.RevokedIdTokenError,
            firebase_auth.UserDisabledError) as exc:
        print(f"Administrator authentication failed: {type(exc).__name__}", file=sys.stderr)
        return False
    return claims.get("uid") == owner_uid and claims.get("admin") is True