import argparse

from dotenv import load_dotenv
from firebase_admin import db

from booking_sandbox import BOOKING_KEYS, BOOKING_PATH, migrate_booking_layout, sandbox_app


def main():
    parser = argparse.ArgumentParser(description="Move isolated sandbox booking data atomically")
    parser.add_argument("--project", required=True, help="Exact sandbox Firebase project ID")
    parser.add_argument("--rollback", action="store_true", help="Move current booking data back to the root")
    args = parser.parse_args()
    load_dotenv()
    app = sandbox_app()
    if app.project_id != args.project:
        parser.error("Configured sandbox Firebase project does not match --project")
    result = db.reference("/", app=app).transaction(
        lambda data: migrate_booking_layout(data, rollback=args.rollback))
    booking = result if args.rollback else result[BOOKING_PATH]
    print("Moved booking data:", ", ".join(key for key in BOOKING_KEYS if key in booking))


if __name__ == "__main__":
    main()
