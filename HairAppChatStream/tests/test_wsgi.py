import importlib.util
import sys
import types
import unittest
from pathlib import Path
from unittest.mock import patch


class WsgiTests(unittest.TestCase):
    def test_entry_point_exports_application_from_main(self):
        main = types.ModuleType("main")
        main.app = object()
        main.socketIO = object()
        spec = importlib.util.spec_from_file_location(
            "socket_wsgi_test", Path(__file__).resolve().parents[1] / "socket_wsgi.py"
        )
        module = importlib.util.module_from_spec(spec)
        with patch.dict(sys.modules, {"main": main}):
            spec.loader.exec_module(module)
        self.assertIs(module.app, main.app)


if __name__ == "__main__":
    unittest.main()
