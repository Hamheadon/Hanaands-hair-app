"""Verified checkout reconciliation; not yet registered as a webhook endpoint."""

import stripe

from booking_reservations import PaymentMismatch, confirm_paid


def reconcile_checkout_event(reference, payload, signature, signing_secret):
    """Verify a Connect event, retrieve its session, and record a paid reservation.

    A future endpoint must not acknowledge the event until all booking projections
    are also durably updated. It must not recreate projections when the returned
    reservation has already been refunded. Failures must remain retryable.
    """
    if not isinstance(signing_secret, str) or not signing_secret:
        raise ValueError("A webhook signing secret is required")
    event = stripe.Webhook.construct_event(payload, signature, signing_secret).to_dict()
    if event.get("type") not in ("checkout.session.completed", "checkout.session.async_payment_succeeded"):
        raise ValueError("Unsupported checkout event")
    account = event.get("account")
    event_data = event.get("data")
    event_object = event_data.get("object") if isinstance(event_data, dict) else None
    session_id = event_object.get("id") if isinstance(event_object, dict) else None
    if (not isinstance(account, str) or not account.startswith("acct_")
            or not isinstance(session_id, str) or not session_id.startswith("cs_")
            or type(event.get("livemode")) is not bool):
        raise PaymentMismatch("Invalid connected-account checkout event")
    session = stripe.checkout.Session.retrieve(session_id, stripe_account=account).to_dict()
    if (session.get("id") != session_id or type(session.get("livemode")) is not bool
            or session["livemode"] is not event["livemode"]):
        raise PaymentMismatch("Retrieved checkout session does not match the event")
    metadata = session.get("metadata")
    reservation_id = metadata.get("reservation_id") if isinstance(metadata, dict) else None
    if not isinstance(reservation_id, str) or not reservation_id:
        raise PaymentMismatch("Checkout session has no reservation")
    return confirm_paid(reference, reservation_id, account, session)
