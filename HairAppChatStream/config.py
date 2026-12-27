import os

from dotenv import load_dotenv

load_dotenv()


def required_env(name: str) -> str:
    value = os.environ.get(name)
    if not value or not value.strip():
        raise RuntimeError(f"Required environment variable {name} is not set")
    return value
