import csv
import io
import sys
from datetime import date, datetime, time, timedelta, timezone

from flask import Blueprint, Response, request

from db_client import APP_OWNER_UID, stripe
from onboarding import get_checkout_account
from utils import header_is_complete, is_verified_owner

reports_view = Blueprint("reports", __name__)


def authorize_owner():
    authenticated = header_is_complete(request.headers)
    if not authenticated:
        return {"error": "Unauthorized"}, 401
    if not is_verified_owner(authenticated[0], authenticated[1], APP_OWNER_UID):
        return {"error": "Forbidden"}, 403
    return None


def parse_range(start_text, end_text):
    try:
        start, end = date.fromisoformat(start_text), date.fromisoformat(end_text)
    except (TypeError, ValueError):
        raise ValueError("Dates must use YYYY-MM-DD") from None
    if start > end:
        raise ValueError("The start date must not be after the end date")
    if end - start > timedelta(days=366):
        raise ValueError("Reports are limited to 366 days")
    return start, end


def timestamp(value):
    if not isinstance(value, (int, float)):
        return ""
    return datetime.fromtimestamp(value, timezone.utc).isoformat(timespec="seconds")


@reports_view.route("/transactions", methods=["GET"])
def transaction_report():
    error = authorize_owner()
    if error:
        return error
    try:
        start, end = parse_range(request.args.get("start"), request.args.get("end"))
        account = get_checkout_account()
        start_unix = int(datetime.combine(start, time.min, timezone.utc).timestamp())
        end_unix = int(datetime.combine(end + timedelta(days=1), time.min, timezone.utc).timestamp()) - 1
        transactions = stripe.BalanceTransaction.list(
            created={"gte": start_unix, "lte": end_unix},
            limit=100,
            stripe_account=account,
        ).auto_paging_iter()

        output = io.StringIO(newline="")
        writer = csv.writer(output)
        writer.writerow([
            "created", "transaction_id", "type", "source", "status",
            "currency", "amount", "fee", "net", "available_on",
        ])
        for item in transactions:
            if not isinstance(item, dict):
                item = item.to_dict()
            writer.writerow([
                timestamp(item.get("created")),
                item.get("id", ""),
                item.get("type", ""),
                item.get("source", ""),
                item.get("status", ""),
                item.get("currency", ""),
                item.get("amount", ""),
                item.get("fee", ""),
                item.get("net", ""),
                timestamp(item.get("available_on")),
            ])
        filename = f"hauseofh-transactions-{start.isoformat()}-{end.isoformat()}.csv"
        return Response(
            output.getvalue(),
            mimetype="text/csv",
            headers={"Content-Disposition": f'attachment; filename="{filename}"'},
        )
    except ValueError as exc:
        return {"error": str(exc)}, 400
    except stripe.error.StripeError as exc:
        print(f"Transaction report failed: {type(exc).__name__}", file=sys.stderr)
        return {"error": "Unable to generate the transaction report"}, 502
