import hashlib
import os
import sys
from urllib.parse import urlsplit

from flask import Blueprint, request

from db_client import APP_OWNER_UID, CONNECT_ACCOUNT_ID, stripe
from utils import header_is_complete, is_verified_owner

onboarding_view = Blueprint("onboarding", __name__)


class AmbiguousAccountsError(Exception):
    pass


class AccountNotReadyError(Exception):
    pass


class PaymentAccountNotFoundError(Exception):
    pass


def find_onboarding_account():
    matches = []
    for account in stripe.Account.list(limit=100).auto_paging_iter():
        if not isinstance(account, dict):
            account = account.to_dict()
        metadata = account.get("metadata") or {}
        if metadata.get("hairapp_connect") == "v1" and metadata.get("hairapp_owner") == APP_OWNER_UID:
            matches.append(account)
    if len(matches) > 1:
        raise AmbiguousAccountsError("Multiple HairApp connected accounts require review")
    return matches[0] if matches else None


def get_checkout_account():
    account = find_onboarding_account()
    if account is None or (account.get("metadata") or {}).get("hairapp_active") != "true":
        raise AccountNotReadyError("The new connected account is not active")
    if not account.get("charges_enabled"):
        raise AccountNotReadyError("Active connected account cannot accept charges")
    return account["id"]


def find_payment_account(payment_intent_id):
    account = find_onboarding_account()
    candidates = [CONNECT_ACCOUNT_ID]
    if account and account["id"] != CONNECT_ACCOUNT_ID:
        candidates.append(account["id"])
    for account_id in candidates:
        try:
            stripe.PaymentIntent.retrieve(payment_intent_id, stripe_account=account_id)
            return account_id
        except stripe.error.InvalidRequestError as exc:
            if exc.code != "resource_missing":
                raise
    raise PaymentAccountNotFoundError("Payment intent was not found on a connected account")


def onboarding_base_url():
    url = os.environ.get("STRIPE_ONBOARDING_BASE_URL", "").rstrip("/")
    parsed = urlsplit(url)
    if (parsed.scheme != "https" or not parsed.hostname or parsed.username or parsed.password
            or parsed.query or parsed.fragment):
        raise ValueError("STRIPE_ONBOARDING_BASE_URL must be an HTTPS URL")
    return url


def authorize_owner():
    authenticated = header_is_complete(request.headers)
    if not authenticated:
        return {"error": "Unauthorized"}, 401
    if not is_verified_owner(authenticated[0], authenticated[1], APP_OWNER_UID):
        return {"error": "Forbidden"}, 403
    return None


@onboarding_view.route("/create", methods=["POST"])
def create_onboarding():
    error = authorize_owner()
    if error:
        return error
    try:
        base_url = onboarding_base_url()
        account = find_onboarding_account()
        if account is None:
            owner_hash = hashlib.sha256(APP_OWNER_UID.encode("utf-8")).hexdigest()
            account = stripe.Account.create(
                type="standard",
                metadata={"hairapp_connect": "v1", "hairapp_owner": APP_OWNER_UID, "hairapp_active": "false"},
                idempotency_key=f"hairapp-connect-v1-{owner_hash}",
            )
        link = stripe.AccountLink.create(
            account=account["id"],
            refresh_url=f"{base_url}/onboarding/refresh",
            return_url=f"{base_url}/onboarding/return",
            type="account_onboarding",
        )
        return {"url": link["url"]}, 200
    except ValueError as exc:
        print(f"Stripe onboarding configuration error: {exc}", file=sys.stderr)
        return {"error": "Stripe onboarding is not configured"}, 503
    except AmbiguousAccountsError:
        print("Stripe onboarding has multiple matching accounts", file=sys.stderr)
        return {"error": "Multiple onboarding accounts require review"}, 409
    except stripe.error.StripeError as exc:
        print(f"Stripe onboarding failed: {type(exc).__name__}", file=sys.stderr)
        return {"error": "Unable to start Stripe onboarding"}, 502


@onboarding_view.route("/complete", methods=["POST"])
def complete_onboarding():
    error = authorize_owner()
    if error:
        return error
    try:
        account = find_onboarding_account()
        if account is None:
            return {"error": "No onboarding account found"}, 404
        account = stripe.Account.retrieve(account["id"])
        if not isinstance(account, dict):
            account = account.to_dict()
        if not account.get("details_submitted") or not account.get("charges_enabled"):
            return {"active": False, "message": "Stripe onboarding is not complete"}, 200
        stripe.Account.modify(account["id"], metadata={"hairapp_active": "true"})
        return {
            "active": True,
            "message": "Stripe has enabled charges. App payment processing still requires setup.",
        }, 200
    except AmbiguousAccountsError:
        print("Stripe onboarding has multiple matching accounts", file=sys.stderr)
        return {"error": "Multiple onboarding accounts require review"}, 409
    except stripe.error.StripeError as exc:
        print(f"Stripe onboarding verification failed: {type(exc).__name__}", file=sys.stderr)
        return {"error": "Unable to verify Stripe onboarding"}, 502


@onboarding_view.route("/return", methods=["GET"])
def onboarding_return():
    return "Return to the app to check your Stripe account status."


@onboarding_view.route("/refresh", methods=["GET"])
def onboarding_refresh():
    return "Return to the app to request a new Stripe onboarding link."
