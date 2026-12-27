"""Atomic booking state; not connected to checkout until integration is ready."""


class ReservationConflict(Exception):
    pass


class ReservationLedgerError(Exception):
    pass


class PaymentMismatch(Exception):
    pass


def _valid_key(value):
    return (isinstance(value, str) and bool(value)
            and not any(char in value for char in ".#$[]/")
            and not any(ord(char) < 32 or ord(char) == 127 for char in value))


def _valid_reservation_key(value):
    # Firebase may deserialize maps with numeric-only keys as arrays.
    return _valid_key(value) and not value.isdigit()


def _valid_record(record):
    return (isinstance(record, dict)
            and _valid_key(record.get("customer_id"))
            and _valid_key(record.get("hairdo_id"))
            and type(record.get("start")) is int
            and type(record.get("end")) is int
            and 0 < record["start"] < record["end"]
            and record.get("status") in ("held", "confirmed", "released"))


def reserve(reference, reservation_id, customer_id, hairdo_id, start, end):
    """Reserve [start, end) using one Firebase transaction at the ledger root.

    The ledger must already have been initialized and populated with every
    existing appointment. A hold never expires automatically: payment state must
    be reconciled before a future implementation can safely release it.
    """
    proposed = {
        "customer_id": customer_id, "hairdo_id": hairdo_id,
        "start": start, "end": end, "status": "held",
    }
    if not _valid_reservation_key(reservation_id) or not _valid_record(proposed):
        raise ValueError("Invalid reservation")

    def update(current):
        if (not isinstance(current, dict) or type(current.get("version")) is not int
                or current["version"] != 1):
            raise ReservationLedgerError("Reservation ledger is not initialized")
        records = current.get("reservations")
        if records is None:
            records = {}
        if not isinstance(records, dict):
            raise ReservationLedgerError("Invalid reservation ledger")
        for key, record in records.items():
            if not _valid_reservation_key(key) or not _valid_record(record):
                raise ReservationLedgerError("Invalid reservation record")

        existing = records.get(reservation_id)
        if existing is not None:
            if any(existing.get(key) != value for key, value in proposed.items()):
                raise ReservationConflict("Reservation ID is already in use")
            return current

        for record in records.values():
            if (record["status"] != "released"
                    and record["start"] < end and start < record["end"]):
                raise ReservationConflict("Appointment time is unavailable")
        return {**current, "reservations": {**records, reservation_id: proposed}}

    return reference.transaction(update)["reservations"][reservation_id]


def _update_reservation(reference, reservation_id, change):
    if not _valid_reservation_key(reservation_id):
        raise ValueError("Invalid reservation ID")

    def update(current):
        if (not isinstance(current, dict) or type(current.get("version")) is not int
                or current["version"] != 1
                or not isinstance(current.get("reservations"), dict)):
            raise ReservationLedgerError("Invalid reservation ledger")
        records = current["reservations"]
        record = records.get(reservation_id)
        if not _valid_record(record):
            raise ReservationLedgerError("Reservation not found or invalid")
        return {**current, "reservations": {
            **records, reservation_id: change(record),
        }}

    return reference.transaction(update)["reservations"][reservation_id]


def prepare_payment(reference, reservation_id, account_id, amount_pence, livemode):
    """Persist the authoritative quote and connected account before contacting Stripe."""
    if (not _valid_key(account_id) or not account_id.startswith("acct_")
            or type(amount_pence) is not int or amount_pence <= 0
            or type(livemode) is not bool):
        raise ValueError("Invalid payment quote")
    quote = {"account_id": account_id, "amount_pence": amount_pence,
             "currency": "gbp", "livemode": livemode}

    def change(record):
        if record["status"] != "held":
            raise ReservationConflict("Reservation is not held")
        existing = record.get("payment")
        if existing is not None and existing != quote:
            raise ReservationConflict("Reservation already has a different payment quote")
        return {**record, "payment": quote}

    return _update_reservation(reference, reservation_id, change)


def confirm_paid(reference, reservation_id, account_id, session):
    """Confirm a payment from a session retrieved directly from Stripe.

    The caller must verify the webhook signature, use its connected-account
    context to retrieve the session from Stripe, and pass that same account.
    Never call this with a webhook snapshot or client-provided session object.
    """
    if not isinstance(session, dict):
        raise PaymentMismatch("Invalid checkout session")
    session_id = session.get("id")
    intent_id = session.get("payment_intent")
    if (not _valid_key(session_id) or not session_id.startswith("cs_")
            or not _valid_key(intent_id) or not intent_id.startswith("pi_")
            or session.get("mode") != "payment" or session.get("status") != "complete"
            or session.get("payment_status") != "paid"
            or session.get("client_reference_id") != reservation_id
            or not isinstance(session.get("metadata"), dict)
            or session["metadata"].get("reservation_id") != reservation_id):
        raise PaymentMismatch("Checkout session is not a paid reservation")

    def change(record):
        payment = record.get("payment")
        if (not isinstance(payment, dict) or payment.get("account_id") != account_id
                or type(session.get("livemode")) is not bool
                or payment.get("livemode") is not session["livemode"]
                or type(session.get("amount_total")) is not int
                or payment.get("amount_pence") != session["amount_total"]
                or payment.get("currency") != session.get("currency")):
            raise PaymentMismatch("Payment does not match the reservation quote")
        expected = {**payment, "session_id": session_id, "payment_intent_id": intent_id}
        if record["status"] == "confirmed" or (
                record["status"] == "released"
                and isinstance(record.get("refund"), dict)
                and record["refund"].get("status") == "succeeded"):
            if payment != expected:
                raise PaymentMismatch("Reservation was confirmed with another payment")
            return record
        if (record["status"] != "held" or payment.get("session_id", session_id) != session_id
                or "payment_intent_id" in payment):
            raise ReservationConflict("Reservation cannot be confirmed")
        return {**record, "status": "confirmed", "payment": expected}

    return _update_reservation(reference, reservation_id, change)


def begin_refund(reference, reservation_id):
    """Persist the refund intent before making a provider request."""
    def change(record):
        if record["status"] != "confirmed":
            raise ReservationConflict("Reservation is not confirmed")
        if not isinstance(record.get("payment"), dict) or not record["payment"].get("payment_intent_id"):
            raise ReservationLedgerError("Confirmed reservation has no payment")
        refund = record.get("refund")
        if refund is not None and refund != {"status": "requested"}:
            raise ReservationConflict("Reservation has another refund state")
        return {**record, "refund": {"status": "requested"}}

    return _update_reservation(reference, reservation_id, change)


def confirm_refund(reference, reservation_id, account_id, refund):
    """Record a full refund retrieved directly from the connected Stripe account."""
    if not isinstance(refund, dict):
        raise PaymentMismatch("Invalid refund")
    refund_id = refund.get("id")
    if (not _valid_key(refund_id) or not refund_id.startswith("re_")
            or refund.get("status") != "succeeded"
            or not isinstance(refund.get("metadata"), dict)
            or refund["metadata"].get("reservation_id") != reservation_id):
        raise PaymentMismatch("Refund is not a successful reservation refund")

    def change(record):
        payment = record.get("payment")
        if (not isinstance(payment, dict) or payment.get("account_id") != account_id
                or refund.get("payment_intent") != payment.get("payment_intent_id")
                or type(refund.get("amount")) is not int
                or refund["amount"] != payment.get("amount_pence")
                or refund.get("currency") != payment.get("currency")
                or type(refund.get("livemode")) is not bool
                or refund["livemode"] is not payment.get("livemode")):
            raise PaymentMismatch("Refund does not match the confirmed payment")
        completed = {"status": "succeeded", "refund_id": refund_id}
        if record["status"] == "released":
            if record.get("refund") != completed:
                raise PaymentMismatch("Reservation was released by another refund")
            return record
        if record["status"] != "confirmed" or record.get("refund", {}).get("status") != "requested":
            raise ReservationConflict("Refund was not requested")
        return {**record, "status": "released", "refund": completed}

    return _update_reservation(reference, reservation_id, change)
