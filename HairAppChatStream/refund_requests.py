class DuplicateRefundRequest(Exception):
    pass


class InvalidRefundRequests(Exception):
    pass


def refund_request_list(current):
    if current is None:
        return []
    if not isinstance(current, list) or not all(isinstance(item, str) and item for item in current):
        raise InvalidRefundRequests("Invalid refund request list")
    return current


def add_refund_request(reference, appointment_id):
    if (not isinstance(appointment_id, str) or not appointment_id
            or any(c in appointment_id for c in ".#$[]/")
            or any(ord(c) < 32 or ord(c) == 127 for c in appointment_id)):
        raise ValueError("Invalid appointment ID")

    def update(current):
        current = refund_request_list(current)
        if appointment_id in current:
            raise DuplicateRefundRequest()
        return [*current, appointment_id]

    reference.transaction(update)
