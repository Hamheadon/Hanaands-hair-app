import threading
import unittest
from concurrent.futures import ThreadPoolExecutor

from refund_requests import DuplicateRefundRequest, InvalidRefundRequests, add_refund_request


class Reference:
    def __init__(self, value=None):
        self.value = value
        self.lock = threading.Lock()

    def transaction(self, update):
        with self.lock:
            self.value = update(self.value)
            return self.value


class RefundRequestTests(unittest.TestCase):
    def test_concurrent_requests_are_not_lost(self):
        reference = Reference()
        barrier = threading.Barrier(8)

        def request(index):
            barrier.wait(timeout=5)
            add_refund_request(reference, f"appointment_{index}")

        with ThreadPoolExecutor(max_workers=8) as pool:
            list(pool.map(request, range(8)))
        self.assertEqual(set(reference.value), {f"appointment_{i}" for i in range(8)})

    def test_duplicate_and_invalid_data_do_not_modify_the_list(self):
        reference = Reference(["existing"])
        with self.assertRaises(DuplicateRefundRequest):
            add_refund_request(reference, "existing")
        with self.assertRaises(ValueError):
            add_refund_request(reference, "bad/id")
        self.assertEqual(reference.value, ["existing"])
        with self.assertRaises(InvalidRefundRequests):
            add_refund_request(Reference({"bad": "value"}), "another")


if __name__ == "__main__":
    unittest.main()
