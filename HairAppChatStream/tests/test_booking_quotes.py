import unittest
from datetime import datetime, timezone

from booking_quotes import InvalidBooking, InvalidCatalogue, UnavailableDate, quote_booking


def stamp(value):
    return int(datetime.fromisoformat(value).replace(tzinfo=timezone.utc).timestamp())


class BookingQuoteTests(unittest.TestCase):
    def setUp(self):
        self.start = stamp("2026-03-29T22:30:00")
        self.request = {"CustomerID": "customer", "HairDoID": "style", "StartTime": self.start, "PricePaid": 1}
        self.style = {"Name": "Style", "Duration": 60, "Price": 19.99}
        self.now = self.start - 3600

    def test_quote_uses_catalogue_price_and_duration_not_client_values(self):
        result = quote_booking(self.request, "customer", self.style, [], self.now)
        self.assertEqual((result["amount_pence"], result["end"]), (1999, self.start + 3600))

    def test_blocked_london_date_includes_overnight_appointments(self):
        monday_ticks = (datetime(2026, 3, 30).toordinal() - 1) * 864_000_000_000
        with self.assertRaises(UnavailableDate):
            quote_booking(self.request, "customer", self.style, [monday_ticks], self.now)
        result = quote_booking(self.request, "customer", {**self.style, "Duration": 30}, [monday_ticks], self.now)
        self.assertEqual(result["end"], self.start + 1800)

    def test_invalid_input_fails_closed(self):
        for request in (
            {**self.request, "CustomerID": "other"},
            {**self.request, "HairDoID": "bad/id"},
            {**self.request, "StartTime": self.now},
            {**self.request, "StartTime": True},
        ):
            with self.subTest(request=request), self.assertRaises(InvalidBooking):
                quote_booking(request, "customer", self.style, [], self.now)
        for price in (True, None, 0, float("nan"), -1):
            with self.subTest(price=price), self.assertRaises(InvalidCatalogue):
                quote_booking(self.request, "customer", {**self.style, "Price": price}, [], self.now)
        for dates in (["bad"], [True], [-1], [1], {}):
            with self.subTest(dates=dates), self.assertRaises(InvalidCatalogue):
                quote_booking(self.request, "customer", self.style, dates, self.now)
