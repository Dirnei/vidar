"""Stub the network dependencies so the unit tests import dyson2mqtt without
paho-mqtt / requests installed. The tests below exercise pure config logic, so the
real clients are never called - they only need to exist at import time.
"""
import sys
import types


class _HTTPError(Exception):
    def __init__(self, *args, response=None):
        super().__init__(*args)
        self.response = response


def _install_requests_stub():
    if "requests" in sys.modules:
        return
    mod = types.ModuleType("requests")
    mod.HTTPError = _HTTPError

    def _unavailable(*_a, **_kw):
        raise AssertionError("network access is not available in unit tests")

    mod.get = _unavailable
    mod.post = _unavailable
    sys.modules["requests"] = mod


def _install_paho_stub():
    if "paho.mqtt.client" in sys.modules:
        return

    class _CallbackAPIVersion:
        VERSION2 = 2

    class _Client:
        def __init__(self, *_a, **_kw):
            pass

    paho = types.ModuleType("paho")
    mqtt_pkg = types.ModuleType("paho.mqtt")
    client = types.ModuleType("paho.mqtt.client")
    client.Client = _Client
    client.CallbackAPIVersion = _CallbackAPIVersion
    mqtt_pkg.client = client
    paho.mqtt = mqtt_pkg

    sys.modules.setdefault("paho", paho)
    sys.modules.setdefault("paho.mqtt", mqtt_pkg)
    sys.modules["paho.mqtt.client"] = client


_install_requests_stub()
_install_paho_stub()
