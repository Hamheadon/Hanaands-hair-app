from datetime import datetime, timezone
import re


def normalize_username(value):
    if not isinstance(value, str):
        return None
    username = value.strip().lower()
    return username if re.fullmatch(r"[a-z0-9_]{3,20}", username) else None


def get_start_of_day_unix(unix_timestamp):
    """Convert Unix timestamp to start of day Unix timestamp"""
    # Convert to datetime (UTC)
    dt = datetime.fromtimestamp(unix_timestamp, tz=timezone.utc)
    
    # Get start of day
    start_of_day = dt.replace(hour=0, minute=0, second=0, microsecond=0)
    
    # Convert back to Unix timestamp
    return int(start_of_day.timestamp())

def timestamp_to_HHMM(unix_timestamp):
    """Convert Unix timestamp to 'HH:MM' format"""
    dt = datetime.fromtimestamp(unix_timestamp)
    return dt.strftime("%H:%M")