import dyson2mqtt


# --- load_account must never kill the process -------------------------------
# Regression: dyson2mqtt used to sys.exit(2) when Mongo held no token, which made the
# container crash-loop forever before onboarding (the same bug dreo2mqtt documents at
# dreo2mqtt.py:402). It must instead report "nothing configured yet" and let main() wait.

def test_load_account_returns_empty_when_no_token(monkeypatch):
    monkeypatch.delenv("DYSON_TOKEN", raising=False)
    monkeypatch.delenv("DYSON_DEVICES", raising=False)
    monkeypatch.setattr(dyson2mqtt, "load_from_mongo", lambda: (None, []))

    token, devices = dyson2mqtt.load_account()

    assert token is None
    assert devices == []


def test_load_account_returns_token_without_devices_instead_of_exiting(monkeypatch):
    """A token with an empty manifest is a wait state, not a fatal error."""
    monkeypatch.delenv("DYSON_TOKEN", raising=False)
    monkeypatch.delenv("DYSON_DEVICES", raising=False)
    monkeypatch.setattr(dyson2mqtt, "load_from_mongo", lambda: ("tok", []))
    monkeypatch.setattr(dyson2mqtt, "fetch_devices_from_api", lambda _t: [])

    token, devices = dyson2mqtt.load_account()

    assert token == "tok"
    assert devices == []


def test_load_account_reads_token_and_manifest_from_mongo(monkeypatch):
    monkeypatch.delenv("DYSON_TOKEN", raising=False)
    monkeypatch.delenv("DYSON_DEVICES", raising=False)
    monkeypatch.setattr(dyson2mqtt, "load_from_mongo",
                        lambda: ("tok", [("SN1", "438")]))

    token, devices = dyson2mqtt.load_account()

    assert token == "tok"
    assert devices == [("SN1", "438")]


def test_load_account_env_token_wins_and_skips_mongo(monkeypatch):
    monkeypatch.setenv("DYSON_TOKEN", "from-env")
    monkeypatch.setenv("DYSON_DEVICES", "SN9:527")

    def _boom():
        raise AssertionError("Mongo must not be consulted when env supplies both")

    monkeypatch.setattr(dyson2mqtt, "load_from_mongo", _boom)

    token, devices = dyson2mqtt.load_account()

    assert token == "from-env"
    assert devices == [("SN9", "527")]


# --- load_from_mongo --------------------------------------------------------

def test_load_from_mongo_returns_empty_when_settings_have_no_token(monkeypatch):
    """The exact live failure: the dyson integration doc exists but Settings is {}."""
    monkeypatch.setattr(dyson2mqtt, "_mongo_integration",
                        lambda: {"_id": "dyson", "Enabled": True, "Settings": {}})

    token, devices = dyson2mqtt.load_from_mongo()

    assert token is None
    assert devices == []


def test_load_from_mongo_parses_token_and_manifest(monkeypatch):
    monkeypatch.setattr(dyson2mqtt, "_mongo_integration", lambda: {"Settings": {
        "account.token": "tok",
        "account.manifest": '[{"serial": "SN1", "productType": "438"},'
                            ' {"serial": "SN2", "productType": "527"}]',
    }})

    token, devices = dyson2mqtt.load_from_mongo()

    assert token == "tok"
    assert devices == [("SN1", "438"), ("SN2", "527")]


def test_load_from_mongo_survives_malformed_manifest(monkeypatch):
    monkeypatch.setattr(dyson2mqtt, "_mongo_integration", lambda: {"Settings": {
        "account.token": "tok",
        "account.manifest": "not json",
    }})

    token, devices = dyson2mqtt.load_from_mongo()

    assert token == "tok"
    assert devices == []
