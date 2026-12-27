"""Server-side appointment quote validation, not yet exposed to checkout."""

import math
from datetime import datetime
from decimal import Decimal, ROUND_HALF_UP
from zoneinfo import ZoneInfo

from booking_reservations import _valid_key

_TICKS_PER_DAY = 864_000_000_000
_LONDON = ZoneInfo("Europe/London")


class InvalidBooking(ValueError):
    pass


class InvalidCatalogue(ValueError):
    pass


class UnavailableDate(ValueError):
    pass


def quote_booking(requested, customer_id, hairdo, blocked_dates, now):
    if (not isinstance(requested, dict) or not _valid_key(customer_id)
            or requested.get("CustomerID") != customer_id
            or not _valid_key(requested.get("HairDoID"))
            or type(requested.get("StartTime")) is not int
            or type(now) is not int or requested["StartTime"] <= now):
        raise InvalidBooking("Invalid appointment request")
    if not isinstance(hairdo, dict):
        raise InvalidCatalogue("Invalid hairdo")
    duration, price, name = hairdo.get("Duration"), hairdo.get("Price"), hairdo.get("Name")
    if (type(duration) is not int or duration <= 0
            or type(price) not in (int, float)
            or (isinstance(price, float) and not math.isfinite(price)) or price <= 0
            or not isinstance(name, str) or not name.strip()):
        raise InvalidCatalogue("Invalid hairdo")
    amount = int((Decimal(str(price)) * 100).to_integral_value(rounding=ROUND_HALF_UP))
    if amount <= 0:
        raise InvalidCatalogue("Invalid hairdo price")

    start = requested["StartTime"]
    end = start + duration * 60
    try:
        start_day = datetime.fromtimestamp(start, _LONDON).date().toordinal()
        last_day = datetime.fromtimestamp(end - 1, _LONDON).date().toordinal()
    except (ValueError, OverflowError, OSError) as exc:
        raise InvalidBooking("Appointment time is out of range") from exc

    if blocked_dates is None:
        blocked_dates = []
    if not isinstance(blocked_dates, list):
        raise InvalidCatalogue("Invalid blocked dates")
    for ticks in blocked_dates:
        if (type(ticks) not in (int, float)
                or (isinstance(ticks, float) and not math.isfinite(ticks))
                or int(ticks) != ticks or ticks < 0 or int(ticks) % _TICKS_PER_DAY):
            raise InvalidCatalogue("Invalid blocked date")
        ordinal = int(ticks) // _TICKS_PER_DAY + 1
        if not 1 <= ordinal <= datetime.max.toordinal():
            raise InvalidCatalogue("Invalid blocked date")
        if start_day <= ordinal <= last_day:
            raise UnavailableDate("Appointment overlaps a blocked London date")

    return {
        "customer_id": customer_id, "hairdo_id": requested["HairDoID"],
        "start": start, "end": end, "amount_pence": amount,
        "currency": "gbp", "hairdo_name": name,
    }
