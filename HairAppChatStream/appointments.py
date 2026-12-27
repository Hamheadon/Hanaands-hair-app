import sys
import math
import os
from datetime import date, datetime
from zoneinfo import ZoneInfo
from flask import Blueprint, request
from firebase_admin import db as admin_db
from firebase_admin.exceptions import FirebaseError
from utils import header_is_complete, is_verified_owner
from db_client import APP_OWNER_UID, db, server_user, send_to_device, stripe, firebase_auth
from refund_requests import add_refund_request, DuplicateRefundRequest, InvalidRefundRequests, refund_request_list
from booking_checkout import BookingNotFound, handle_event, recover_booking, refund_booking, start_checkout
from booking_quotes import InvalidBooking, UnavailableDate
from booking_reservations import ReservationConflict, _valid_key
from booking_sandbox import sandbox_app, sandbox_booking_root, sandbox_owner
from onboarding import onboarding_base_url

appointment_view = Blueprint("appointments", __name__)
sandbox_view = Blueprint("booking_sandbox", __name__)
_CLOSURE_TICKS_PER_DAY = 864_000_000_000
_LONDON = ZoneInfo("Europe/London")


def checkout_enabled():
    return os.environ.get("BOOKING_SANDBOX_ENABLED") == "1" and sandbox_configured()


def sandbox_configured():
    return ((stripe.api_key or "").startswith("sk_test_")
            and os.environ.get("STRIPE_WEBHOOK_SECRET", "").startswith("whsec_"))


def sandbox_account():
    account_id = os.environ.get("BOOKING_SANDBOX_STRIPE_ACCOUNT", "")
    if not account_id.startswith("acct_"):
        raise ValueError("A Stripe test connected account must be selected explicitly")
    account = stripe.Account.retrieve(account_id).to_dict()
    if account.get("charges_enabled") is not True or account.get("details_submitted") is not True:
        raise ValueError("Stripe test connected account is not ready")
    return account_id


@appointment_view.route("/availability", methods=["GET"])
def availability():
    if not header_is_complete(request.headers):
        return {"error": "Unauthorized"}, 401
    return _read_availability()


def closure_dates(values):
    if values is None:
        return set()
    if not isinstance(values, list) or any(
        type(value) is not int or value < 0 or value % _CLOSURE_TICKS_PER_DAY
        or value // _CLOSURE_TICKS_PER_DAY >= date.max.toordinal()
        for value in values
    ):
        raise ValueError("Invalid blocked dates")
    return set(values)


def closure_reasons(values):
    if values is None:
        return {}
    if not isinstance(values, dict) or any(not isinstance(value, str) for value in values.values()):
        raise ValueError("Invalid closure reasons")
    return values


@appointment_view.route("/closures", methods=["GET", "POST"])
def calendar_closures():
    identity = header_is_complete(request.headers)
    if not identity:
        return {"error": "Unauthorized"}, 401
    if request.method == "POST":
        if not is_verified_owner(*identity, APP_OWNER_UID):
            return {"error": "Forbidden"}, 403
        body = request.get_json(silent=True)
        if not isinstance(body, dict) or not isinstance(body.get("date"), str) or "reason" not in body:
            return {"error": "Specify a London date and a closure reason (or null to reopen)."}, 400
        try:
            day = date.fromisoformat(body["date"])
        except ValueError:
            return {"error": "Use a date in YYYY-MM-DD format."}, 400
        reason = body["reason"]
        if day.isoformat() != body["date"] or day < datetime.now(_LONDON).date():
            return {"error": "Choose today or a future London date."}, 400
        if reason is not None:
            if not isinstance(reason, str) or not 1 <= len(reason.strip()) <= 240:
                return {"error": "Enter a public closure reason of 1 to 240 characters."}, 400
            reason = reason.strip()
        ticks = (day.toordinal() - 1) * _CLOSURE_TICKS_PER_DAY

        def update(snapshot):
            if not isinstance(snapshot, dict):
                raise ValueError("Invalid booking database")
            blocked = closure_dates(snapshot.get("BlackListedDates"))
            reasons = closure_reasons(snapshot.get("calendar_closure_reasons"))
            if reason is None:
                blocked.discard(ticks)
                reasons.pop(day.isoformat(), None)
            else:
                blocked.add(ticks)
                reasons[day.isoformat()] = reason
            snapshot["BlackListedDates"] = sorted(blocked)
            snapshot["calendar_closure_reasons"] = reasons
            return snapshot

        try:
            admin_db.reference("/").transaction(update)
            return {"saved": True}, 200
        except (FirebaseError, ValueError) as exc:
            print(f"Unable to update calendar closure: {type(exc).__name__}", file=sys.stderr)
            return {"error": "Unable to update the calendar. Please try again."}, 503

    try:
        blocked = closure_dates(admin_db.reference("BlackListedDates").get())
        reasons = closure_reasons(admin_db.reference("calendar_closure_reasons").get())
        dates = (date.fromordinal(ticks // _CLOSURE_TICKS_PER_DAY + 1) for ticks in sorted(blocked))
        today = datetime.now(_LONDON).date()
        return {"closures": {day.isoformat(): reasons.get(day.isoformat()) for day in dates if day >= today}}, 200
    except (FirebaseError, ValueError) as exc:
        print(f"Unable to read calendar closures: {type(exc).__name__}", file=sys.stderr)
        return {"error": "Unable to load calendar closures. Please try again."}, 503


@sandbox_view.route("/availability", methods=["GET"])
def sandbox_availability():
    if not checkout_enabled():
        return {"error": "Appointment payments are temporarily unavailable"}, 503
    try:
        app = sandbox_app()
        identity = header_is_complete(request.headers, app=app)
        if not identity:
            return {"error": "Unauthorized"}, 401
        if identity[1] != os.environ.get("BOOKING_SANDBOX_CUSTOMER_UID"):
            return {"error": "This account is not enrolled for sandbox checkout"}, 403
    except Exception as exc:
        print(f"Sandbox availability authorization failed: {type(exc).__name__}", file=sys.stderr)
        return {"error": "Unable to load availability"}, 503
    return _read_availability(app)


def _read_availability(sandbox=None):
    try:
        start = int(request.args.get("start", ""))
        end = int(request.args.get("end", ""))
    except ValueError:
        return {"error": "Invalid time range"}, 400
    if start < 0 or end <= start or end - start > 172800:
        return {"error": "Invalid time range"}, 400
    try:
        result = {}
        if sandbox is None:
            bookings = db.child("Appointments").order_by_child("StartTime").end_at(end - 1).get(
                token=server_user["idToken"]).val() or {}
        else:
            snapshot = sandbox_booking_root(sandbox).get()
            bookings = snapshot.get("Appointments", {})
            blocked = snapshot.get("BlackListedDates")
            if blocked is not None and (not isinstance(blocked, list) or
                                        any(type(ticks) is not int for ticks in blocked)):
                raise ValueError("Invalid blocked dates")
            result["blocked_dates"] = [] if blocked is None else blocked
        if not isinstance(bookings, dict):
            raise ValueError("Invalid appointment data")
        slots = []
        for booking in bookings.values():
            if not isinstance(booking, dict):
                raise ValueError("Invalid appointment")
            booking_start, booking_end = booking.get("StartTime"), booking.get("EndTime")
            if (type(booking_start) not in (int, float) or type(booking_end) not in (int, float)
                    or not math.isfinite(booking_start) or not math.isfinite(booking_end)
                    or booking_start != int(booking_start) or booking_end != int(booking_end)
                    or booking_end <= booking_start):
                raise ValueError("Invalid appointment time")
            if booking_start < end and booking_end > start:
                slots.append({"start": int(booking_start), "end": int(booking_end)})
        return {**result, "slots": slots}, 200
    except Exception as exc:
        print(f"Unable to load availability: {type(exc).__name__}", file=sys.stderr)
        return {"error": "Unable to load availability"}, 503


@appointment_view.route("/", methods=["POST"])
def appointments():
    if not header_is_complete(request.headers):
        return {"error": "Unauthorized"}, 401
    return {"error": "Appointment payments are temporarily unavailable"}, 503


@sandbox_view.route("/", methods=["POST"])
def sandbox_checkout():
    if not checkout_enabled():
        return {"error": "Appointment payments are temporarily unavailable"}, 503
    data = request.get_json(silent=True)
    if not isinstance(data, dict):
        return {"error": "Invalid booking request"}, 400
    try:
        app = sandbox_app()
        identity = header_is_complete(request.headers, app=app)
        if not identity:
            return {"error": "Unauthorized"}, 401
        token, uid = identity
        owner = sandbox_owner(app)
        if uid == owner:
            return {"error": "Only customers can book appointments"}, 403
        if uid != os.environ.get("BOOKING_SANDBOX_CUSTOMER_UID"):
            return {"error": "This account is not enrolled for sandbox checkout"}, 403
        claims = firebase_auth.verify_id_token(token, check_revoked=True, app=app)
        if claims.get("firebase", {}).get("sign_in_provider") in (None, "anonymous"):
            return {"error": "Sign in with a permanent account to book"}, 403
        account = sandbox_account()
        return start_checkout(sandbox_booking_root(app), owner, uid,
                              data.get("appointment"), data.get("request_id"),
                              account, onboarding_base_url(), False)
    except InvalidBooking as exc:
        return {"error": str(exc)}, 400
    except (ReservationConflict, UnavailableDate) as exc:
        return {"error": str(exc)}, 409
    except Exception as exc:
        print(f"Checkout could not start: {type(exc).__name__}", file=sys.stderr)
        return {"error": "Checkout is unavailable. Retry the same booking before starting another."}, 503


@appointment_view.route("/stripe_webhook", methods=["POST"])
def booking_webhook():
    secret = os.environ.get("STRIPE_WEBHOOK_SECRET")
    if not sandbox_configured():
        return {"error": "Booking reconciliation is not configured"}, 503
    payload = request.stream.read(262145)
    if len(payload) > 262144:
        return {"error": "Stripe webhook too large"}, 413
    try:
        event = stripe.Webhook.construct_event(
            payload, request.headers.get("Stripe-Signature"), secret).to_dict()
    except (ValueError, stripe.error.SignatureVerificationError):
        return {"error": "Invalid Stripe webhook"}, 400
    if event.get("livemode") is not False:
        return {"error": "Unexpected Stripe mode"}, 400
    try:
        app = sandbox_app()
        handle_event(sandbox_booking_root(app), sandbox_owner(app), event)
    except Exception as exc:
        print(f"Booking reconciliation needs retry: {type(exc).__name__}", file=sys.stderr)
        return {"error": "Booking reconciliation failed"}, 503
    return "", 204


@appointment_view.route("/reconcile/<booking_id>", methods=["POST"])
def reconcile_disabled(booking_id):
    if not header_is_complete(request.headers):
        return {"error": "Unauthorized"}, 401
    return {"error": "Booking reconciliation is not available on this endpoint"}, 503


@sandbox_view.route("/reconcile/<booking_id>", methods=["POST"])
def reconcile(booking_id):
    if not sandbox_configured():
        return {"error": "Booking reconciliation is not configured"}, 503
    try:
        app = sandbox_app()
        identity = header_is_complete(request.headers, app=app)
        if not identity:
            return {"error": "Unauthorized"}, 401
        owner = sandbox_owner(app)
        if not is_verified_owner(*identity, owner, app=app):
            return {"error": "Forbidden"}, 403
        return recover_booking(sandbox_booking_root(app), owner, booking_id, False)
    except BookingNotFound:
        return {"error": "Booking not found"}, 404
    except ReservationConflict as exc:
        return {"error": str(exc)}, 409
    except Exception as exc:
        print(f"Manual booking reconciliation failed: {type(exc).__name__}", file=sys.stderr)
        return {"error": "Booking could not be reconciled"}, 503

@appointment_view.route("/show_message", methods=["GET"])
def show_message():
    return "Return to the app and refresh Appointments to check your booking."


    
@appointment_view.route("/refund/<appointment_id>", methods=["GET"])
def refund_appointment(appointment_id):
    if not header_is_complete(request.headers):
        return {"error": "Unauthorized"}, 401
    return {"error": "Direct refunds are unavailable. Please request a refund in the app."}, 503

@appointment_view.route("/request_refund/<appointment_id>", methods=["POST"])
def request_refund(appointment_id):
    if not _valid_key(appointment_id):
        return {"error": "Invalid appointment ID"}, 400
    print(f"POST request for refunding appointment {appointment_id}", file=sys.stdout)
    auth_tuple = header_is_complete(request.headers)
    if not auth_tuple:
        return {"error": "Unauthorized"}, 401
    auth_token, user_id = auth_tuple
    try:
        appointment = db.child("Appointments").child(appointment_id).get(token=server_user["idToken"]).val()
        if not appointment:
            return {"error": "Appointment not found"}, 404
        if appointment.get("CustomerID") != user_id:
            return {"error": "Forbidden"}, 403
        add_refund_request(admin_db.reference("refund_requests"), appointment_id)
    except DuplicateRefundRequest:
        return {"message": "A refund request has already been submitted."}, 200
    except Exception as e:
        print(f"Error saving refund request: {type(e).__name__}", file=sys.stderr)
        return {"error": "Error requesting refund"}, 500
    try:
        owner_device_tokens = db.child("fcm_data").child(APP_OWNER_UID).child("tokens").get(token=server_user["idToken"]).val() or []
        if not owner_device_tokens:
            return {"message": "Refund request submitted, but the notification could not be sent."}, 200
        username = db.child("users").child(user_id).child("Username").get(token=auth_token).val()
        hairDo = db.child("HairDos").child(appointment["HairDoID"]).get(token=auth_token).val()
        
        if owner_device_tokens:
            for token in owner_device_tokens:
                send_to_device(token, "Refund Request", f"User {username} has requested a refund for their {hairDo['Name']} appointment.", page_name="AppointmentDetails", page_data={"AppointmentID": appointment_id})
        return {"message": "Refund request submitted successfully"}, 200
    except Exception as e:
        print(f"Refund request saved but notification failed: {type(e).__name__}", file=sys.stderr)
        return {"message": "Refund request submitted, but the notification could not be sent."}, 200


@appointment_view.post("/retract_refund_request/<appointment_id>")
def retract_refund_request(appointment_id):
    if not _valid_key(appointment_id):
        return {"error": "Invalid appointment ID"}, 400
    identity = header_is_complete(request.headers)
    if not identity:
        return {"error": "Unauthorized"}, 401
    _, uid = identity

    def update(snapshot):
        appointments = (snapshot or {}).get("Appointments")
        if appointments is not None and not isinstance(appointments, dict):
            raise ValueError("Invalid appointment data")
        appointment = (appointments or {}).get(appointment_id)
        if appointment is None:
            raise BookingNotFound()
        if not isinstance(appointment, dict):
            raise ValueError("Invalid appointment data")
        if appointment.get("CustomerID") != uid:
            raise PermissionError()
        pending = refund_request_list(snapshot.get("refund_requests"))
        if appointment_id in pending:
            snapshot["refund_requests"] = [item for item in pending if item != appointment_id]
        return snapshot

    try:
        admin_db.reference("/").transaction(update)
    except BookingNotFound:
        return {"error": "Appointment not found"}, 404
    except PermissionError:
        return {"error": "Forbidden"}, 403
    except (FirebaseError, InvalidRefundRequests, ValueError) as exc:
        print(f"Unable to withdraw refund request: {type(exc).__name__}", file=sys.stderr)
        return {"error": "Unable to withdraw refund request. Please try again."}, 503
    return {"message": "No refund request is pending for this appointment."}, 200


@appointment_view.route("/issue_refund/<appointment_id>", methods=["POST"])
def issue_refund(appointment_id):
    print(f"POST request for issuing refund for appointment {appointment_id}", file=sys.stdout)
    auth_tuple = header_is_complete(request.headers)
    if not auth_tuple:
        return {"error": "Unauthorized"}, 401
    auth_token, user_id = auth_tuple
    if not is_verified_owner(auth_token, user_id, APP_OWNER_UID):
        return {"error": "Forbidden"}, 403
    return {"error": "Refund processing is temporarily unavailable"}, 503


@sandbox_view.route("/issue_refund/<appointment_id>", methods=["POST"])
def sandbox_refund(appointment_id):
    if not checkout_enabled():
        return {"error": "Refund processing is temporarily unavailable"}, 503
    try:
        app = sandbox_app()
        identity = header_is_complete(request.headers, app=app)
        if not identity:
            return {"error": "Unauthorized"}, 401
        owner = sandbox_owner(app)
        if not is_verified_owner(*identity, owner, app=app):
            return {"error": "Forbidden"}, 403
        succeeded = refund_booking(sandbox_booking_root(app), owner, appointment_id, False)
    except BookingNotFound:
        return {"error": "No managed payment was found for this appointment"}, 404
    except ReservationConflict as exc:
        return {"error": str(exc)}, 409
    except Exception as exc:
        print(f"Refund reconciliation needs retry: {type(exc).__name__}", file=sys.stderr)
        return {"error": "Refund could not be verified. Retry the same appointment."}, 503
    if succeeded:
        return {"message": "Refund confirmed by Stripe"}, 200
    return {"message": "Refund submitted; Stripe has not confirmed it yet."}, 202