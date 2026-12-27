"""Hosted checkout and atomic Firebase booking updates."""

import time
from copy import deepcopy
from uuid import UUID, uuid4

import stripe

from booking_quotes import InvalidBooking, quote_booking
from booking_reservations import (
    PaymentMismatch, ReservationConflict, ReservationLedgerError, _valid_key,
    confirm_paid, confirm_refund,
)


class BookingNotFound(Exception):
    pass


class _Ledger:
    """Run existing state transitions alongside their client-visible projections."""

    def __init__(self, root, owner):
        self.root, self.owner = root, owner

    def transaction(self, change):
        def update(data):
            ledger = data.get("booking_ledger")
            updated = change(ledger)
            for key, record in updated["reservations"].items():
                previous = ledger["reservations"][key]
                if record["status"] == previous["status"]:
                    continue
                customer = record["customer_id"]
                if record["status"] == "confirmed":
                    data.setdefault("Appointments", {})[key] = {
                        "ID": key, "CustomerID": customer, "HairDoID": record["hairdo_id"],
                        "StartTime": record["start"], "EndTime": record["end"],
                        "PricePaid": record["payment"]["amount_pence"] / 100, "BookmarkID": key,
                    }
                    for uid in (customer, self.owner):
                        data.setdefault("Bookmarks", {}).setdefault(uid, {})[key] = {
                            "ID": key, "Title": "Hair Appointment", "Description": record["name"],
                            "StartTime": record["start"], "Duration": (record["end"] - record["start"]) // 60,
                            "HasBeenAddedToCalendar": False,
                            "NavigationData": {"PageName": "AppointmentDetails", "AppointmentID": key},
                        }
                elif record.get("refund", {}).get("status") == "succeeded":
                    data.get("Appointments", {}).pop(key, None)
                    for uid in (customer, self.owner):
                        data.get("Bookmarks", {}).get(uid, {}).pop(key, None)
                    requests = data.get("refund_requests")
                    if requests is not None:
                        if not isinstance(requests, list):
                            raise ReservationLedgerError("Invalid refund request list")
                        data["refund_requests"] = [item for item in requests if item != key]
            data["booking_ledger"] = updated
            return data

        return self.root.transaction(update)["booking_ledger"]


def _records(data):
    ledger = data.setdefault("booking_ledger", {"version": 1})
    if not isinstance(ledger, dict) or ledger.get("version") != 1:
        raise ReservationLedgerError("Unsupported booking ledger")
    return ledger.setdefault("reservations", {})


def start_checkout(root, owner, customer, requested, request_id, account, base_url, livemode):
    if not _valid_key(customer) or not isinstance(requested, dict):
        raise InvalidBooking("Invalid booking request")
    try:
        if str(UUID(request_id)) != request_id:
            raise ValueError()
    except (ValueError, TypeError, AttributeError) as exc:
        raise InvalidBooking("A booking request ID is required") from exc
    key = f"booking-{request_id}"
    now = int(time.time())

    def hold(data):
        records = _records(data)
        if key in records:
            record = records[key]
            if (record["customer_id"] != customer or record["hairdo_id"] != requested.get("HairDoID")
                    or record["start"] != requested.get("StartTime") or requested.get("CustomerID") != customer):
                raise ReservationConflict("Booking request ID already in use")
            return data
        hairdo_id = requested.get("HairDoID")
        if not _valid_key(hairdo_id):
            raise InvalidBooking("Invalid hairdo")
        quote = quote_booking(requested, customer, data.get("HairDos", {}).get(hairdo_id),
                              data.get("BlackListedDates"), now + 2400)
        start, end = quote["start"], quote["end"]
        for booking in data.get("Appointments", {}).values():
            if booking["StartTime"] < end and start < booking["EndTime"]:
                raise ReservationConflict("Appointment time is unavailable")
        for record in records.values():
            if record["status"] == "held" and record["end"] > now:
                if record["customer_id"] == customer:
                    raise ReservationConflict("Finish your existing checkout before starting another")
                if record["start"] < end and start < record["end"]:
                    raise ReservationConflict("Appointment time is unavailable")
        records[key] = {
            "customer_id": customer, "hairdo_id": hairdo_id, "name": quote["hairdo_name"],
            "start": start, "end": end, "status": "held", "expires_at": now + 2400,
            "return_url": base_url + "/appointments/show_message",
            "checkout_version": "2026-12-16.endive",
            "payment": {"account_id": account, "livemode": livemode, "currency": "gbp",
                        "amount_pence": quote["amount_pence"]},
        }
        return data

    record = root.transaction(hold)["booking_ledger"]["reservations"][key]
    if record["status"] != "held":
        return {"booking_id": key, "status": record["status"]}
    payment = record["payment"]
    if payment["livemode"] is not livemode:
        raise PaymentMismatch("Booking has a different Stripe mode")
    account = payment["account_id"]
    if payment.get("session_id"):
        session = stripe.checkout.Session.retrieve(payment["session_id"], stripe_account=account).to_dict()
    else:
        if record.get("checkout_version") != "2026-12-16.endive":
            raise ReservationConflict("This checkout requires reconciliation before it can be retried")
        if record["expires_at"] - int(time.time()) <= 1860:
            raise ReservationConflict("Checkout creation window has closed; the hold needs reconciliation")
        session = stripe.checkout.Session.create(
            stripe_account=account, stripe_version=record["checkout_version"], idempotency_key=key,
            mode="payment", allowed_payment_method_types=["card"],
            client_reference_id=key, metadata={"reservation_id": key},
            expires_at=record["expires_at"], success_url=record["return_url"], cancel_url=record["return_url"],
            line_items=[{"quantity": 1, "price_data": {"currency": "gbp",
                         "unit_amount": payment["amount_pence"], "product_data": {"name": record["name"]}}}],
        ).to_dict()
        def attach(data):
            stored = _records(data)[key]["payment"]
            if stored.get("session_id", session["id"]) != session["id"]:
                raise PaymentMismatch("Booking already has a different checkout session")
            stored["session_id"] = session["id"]
            return data
        root.transaction(attach)
    if session.get("status") == "expired" or session.get("payment_status") == "paid":
        record = apply_checkout(root, owner, account, session)
        return {"booking_id": key, "status": record["status"]}
    if session.get("status") != "open" or not session.get("url"):
        return {"booking_id": key, "status": "processing"}
    return {"booking_id": key, "status": "held", "url": session["url"]}


def apply_checkout(root, owner, account, session):
    key = session.get("client_reference_id")
    if not isinstance(key, str) or not key.startswith("booking-") or not _valid_key(key):
        raise PaymentMismatch("Invalid booking reference")
    ledger = _Ledger(root, owner)
    if session.get("status") == "expired" and session.get("payment_status") == "unpaid":
        def expire(current):
            record = current["reservations"][key]
            payment = record["payment"]
            if (account != payment["account_id"] or session.get("livemode") is not payment["livemode"]
                    or (session.get("metadata") or {}).get("reservation_id") != key
                    or payment.get("session_id", session["id"]) != session["id"]):
                raise PaymentMismatch("Expired session does not match the booking")
            if record["status"] == "held":
                record["status"] = "released"
                payment["session_id"] = session["id"]
            return current
        # Copy the callback input so the projection sees the previous state.
        return ledger.transaction(lambda current: expire(deepcopy(current)))["reservations"][key]
    return confirm_paid(ledger, key, account, session)


def refund_booking(root, owner, key, livemode):
    if not isinstance(key, str) or not key.startswith("booking-") or not _valid_key(key):
        raise BookingNotFound()
    now, operation = int(time.time()), uuid4().hex

    def request_refund(data):
        record = _records(data).get(key)
        if not record:
            raise BookingNotFound()
        if record["payment"]["livemode"] is not livemode:
            raise PaymentMismatch("Booking has a different Stripe mode")
        if record.get("refund", {}).get("status") == "succeeded":
            return data
        if record["status"] != "confirmed":
            raise ReservationConflict("Booking is not confirmed")
        if "refund" not in record:
            record["refund"] = {"status": "requested", "operation": operation, "created_at": now}
        return data

    record = root.transaction(request_refund)["booking_ledger"]["reservations"][key]
    refund, payment = record["refund"], record["payment"]
    if refund["status"] == "succeeded":
        return True
    if now - refund["created_at"] >= 20 * 3600:
        raise ReservationConflict("Refund requires reconciliation before it can be retried")
    result = stripe.Refund.create(
        stripe_account=payment["account_id"], payment_intent=payment["payment_intent_id"],
        amount=payment["amount_pence"], idempotency_key=f"refund-{refund['operation']}",
        metadata={"reservation_id": key},
    ).to_dict()
    if result.get("status") != "succeeded":
        return False
    apply_refund(root, owner, key, payment["account_id"], livemode, result)
    return True


def apply_refund(root, owner, key, account, livemode, refund):
    return confirm_refund(_Ledger(root, owner), key, account,
                          {**refund, "livemode": refund.get("livemode", livemode)})


def handle_event(root, owner, event):
    kind = event.get("type")
    if kind not in ("checkout.session.completed", "checkout.session.expired",
                    "checkout.session.async_payment_succeeded", "refund.created", "refund.updated"):
        return
    snapshot = event["data"]["object"]
    key = (snapshot.get("metadata") or {}).get("reservation_id")
    if not isinstance(key, str) or not key.startswith("booking-") or not _valid_key(key):
        return
    record = root.child("booking_ledger").child("reservations").child(key).get()
    if not record:
        raise BookingNotFound()
    account, livemode = event.get("account"), event.get("livemode")
    payment = record["payment"]
    if account != payment["account_id"] or livemode is not payment["livemode"]:
        raise PaymentMismatch("Event account or mode does not match the booking")
    if kind.startswith("refund."):
        refund = stripe.Refund.retrieve(snapshot["id"], stripe_account=account).to_dict()
        if refund.get("status") == "succeeded":
            apply_refund(root, owner, key, account, livemode, refund)
        elif refund.get("status") in ("failed", "canceled"):
            raise PaymentMismatch("Refund failed and needs operator review")
    else:
        session = stripe.checkout.Session.retrieve(snapshot["id"], stripe_account=account).to_dict()
        if session.get("id") != snapshot["id"] or session.get("client_reference_id") != key:
            raise PaymentMismatch("Retrieved checkout session does not match the event")
        if session.get("status") == "expired" or session.get("payment_status") == "paid":
            apply_checkout(root, owner, account, session)
        elif kind == "checkout.session.async_payment_succeeded":
            raise PaymentMismatch("Successful event has no paid session")


def recover_booking(root, owner, key, livemode):
    if not isinstance(key, str) or not key.startswith("booking-") or not _valid_key(key):
        raise BookingNotFound()
    record = root.child("booking_ledger").child("reservations").child(key).get()
    if not record:
        raise BookingNotFound()
    payment = record["payment"]
    if payment["livemode"] is not livemode:
        raise PaymentMismatch("Booking has a different Stripe mode")
    account = payment["account_id"]
    if record["status"] == "held":
        if payment.get("session_id"):
            session = stripe.checkout.Session.retrieve(payment["session_id"], stripe_account=account).to_dict()
        else:
            matches = [
                candidate.to_dict()
                for candidate in stripe.checkout.Session.list(
                    stripe_account=account, created={"gte": record["expires_at"] - 2400,
                                                     "lte": record["expires_at"]},
                ).auto_paging_iter()
                if candidate.client_reference_id == key
            ]
            if len(matches) != 1:
                raise ReservationConflict("No unique Stripe session found; the booking remains held")
            session = matches[0]
        if session.get("client_reference_id") != key:
            raise PaymentMismatch("Checkout session does not match the booking")
        if session.get("status") == "expired" or session.get("payment_status") == "paid":
            record = apply_checkout(root, owner, account, session)
    if record.get("refund", {}).get("status") == "requested":
        matches = [
            item.to_dict() for item in stripe.Refund.list(
                stripe_account=account, payment_intent=payment["payment_intent_id"],
            ).auto_paging_iter()
            if (item.to_dict().get("metadata") or {}).get("reservation_id") == key
        ]
        if len(matches) != 1:
            raise ReservationConflict("No unique Stripe refund found; refund requires review")
        if matches[0].get("status") == "succeeded":
            record = apply_refund(root, owner, key, account, livemode, matches[0])
        elif matches[0].get("status") in ("failed", "canceled"):
            raise ReservationConflict("Stripe refund failed or was canceled; appointment remains booked")
    return {"booking_id": key, "status": record["status"],
            "refund_status": record.get("refund", {}).get("status")}
