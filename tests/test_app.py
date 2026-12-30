import io
import wave

import numpy as np
import pytest
from fastapi.testclient import TestClient

from app import audio, auth, config, speech
from app.main import app


@pytest.fixture
def client(monkeypatch):
    monkeypatch.setattr(config, "PASSWORD", "test-passwort")
    monkeypatch.setattr(config, "SECRET", "x" * 40)
    monkeypatch.setattr(speech, "laden", lambda: setattr(speech, "_modell", object()))
    monkeypatch.setattr(speech, "erkennen", lambda ton: "Hallo Welt.")
    auth._fehler.clear()
    with TestClient(app) as c:
        yield c


def wav(sekunden, rate=48000):
    t = np.arange(int(sekunden * rate)) / rate
    b = io.BytesIO()
    with wave.open(b, "wb") as w:
        w.setnchannels(1), w.setsampwidth(2), w.setframerate(rate)
        w.writeframes((np.sin(t * 2764) * 9000).astype("<i2").tobytes())
    return b.getvalue()


def test_ohne_anmeldung_gesperrt(client):
    assert client.get("/api/me").status_code == 401
    assert client.post("/api/transcribe", content=wav(1)).status_code == 401


def test_anmelden_und_umwandeln(client):
    assert client.post("/api/login", json={"password": "test-passwort"}).status_code == 200
    r = client.post("/api/transcribe", content=wav(2)).json()
    assert r["text"] == "Hallo Welt." and r["audio_seconds"] == 2.0
    client.post("/api/logout")
    assert client.get("/api/me").status_code == 401


def test_durchprobieren_wird_gebremst(client):
    for _ in range(auth.VERSUCHE):
        assert client.post("/api/login", json={"password": "falsch"}).status_code == 401
    assert client.post("/api/login", json={"password": "test-passwort"}).status_code == 429


def test_gefaelschtes_cookie(client):
    wert = auth.cookie_wert()
    assert auth.gueltig(wert)
    assert not auth.gueltig("9" + wert)
    assert not auth.gueltig("1." + auth._signatur("1"))  # abgelaufen
    assert not auth.gueltig(None) and not auth.gueltig("ä.ü")


def test_kaputte_und_zu_lange_aufnahme(client, monkeypatch):
    client.post("/api/login", json={"password": "test-passwort"})
    assert client.post("/api/transcribe", content=b"kein Audio").status_code == 400
    assert client.post("/api/transcribe", content=b"").status_code == 400
    monkeypatch.setattr(config, "MAX_SECONDS", 1)
    assert client.post("/api/transcribe", content=wav(8)).status_code == 413
    monkeypatch.setattr(config, "MAX_BYTES", 1000)
    assert client.post("/api/transcribe", content=wav(1)).status_code == 413


def test_abschnitte_verlieren_nichts():
    ton = np.random.default_rng(1).normal(0, 0.1, 95 * audio.RATE).astype(np.float32)
    teile = audio.abschnitte(ton)
    assert np.array_equal(np.concatenate(teile), ton)
    assert max(t.size for t in teile) <= audio.ABSCHNITT * audio.RATE


def test_stille():
    assert audio.still(np.zeros(audio.RATE, dtype=np.float32))
