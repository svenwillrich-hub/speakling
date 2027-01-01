import base64
import io
import json
import wave

import numpy as np
import httpx
import pytest
from fastapi.testclient import TestClient

from app import audio, auth, config, polish, speech, store, terms
from app.main import app


@pytest.fixture
def client(monkeypatch, tmp_path):
    monkeypatch.setattr(config, "DATA_DIR", str(tmp_path))
    monkeypatch.setattr(config, "PASSWORD", "test-passwort")
    monkeypatch.setattr(config, "SECRET", "x" * 40)
    monkeypatch.setattr(speech, "laden", lambda: setattr(speech, "_modell", object()))
    monkeypatch.setattr(speech, "_zuletzt", speech.time.monotonic())
    monkeypatch.setattr(speech, "erkennen", lambda ton, _=False: ("Hallo Welt.", 4, [{"start": 0.5, "end": 1.5, "text": "Hallo Welt.", "voice": None}]))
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


def umwandeln(client, daten):
    r = client.post("/api/transcribe", content=daten)
    assert r.status_code == 200
    return [json.loads(z) for z in r.text.splitlines()]


def test_ohne_anmeldung_gesperrt(client):
    assert client.get("/api/me").status_code == 401
    assert client.post("/api/transcribe", content=wav(1)).status_code == 401


def test_anmelden_und_umwandeln(client):
    assert client.post("/api/login", json={"name": "Sven", "password": "test-passwort"}).status_code == 200
    r = umwandeln(client, wav(2))
    assert [e["step"] for e in r] == ["received", "decoded", "done"]
    assert r[1]["audio_seconds"] == 2.0 and r[2]["text"] == "Hallo Welt."
    lang = umwandeln(client, wav(40))
    assert [e["step"] for e in lang] == ["received", "decoded", "part", "done"]
    assert lang[2]["text"] == "Hallo Welt."  # entsteht schon sichtbar
    assert (lang[-1]["text"], lang[-1]["tokens"]) == ("Hallo Welt. Hallo Welt.", 8)
    client.post("/api/logout")
    assert client.get("/api/me").status_code == 401


def test_durchprobieren_wird_gebremst(client):
    for _ in range(auth.VERSUCHE):
        assert client.post("/api/login", json={"name": "Sven", "password": "falsch"}).status_code == 401
    assert client.post("/api/login", json={"name": "Sven", "password": "test-passwort"}).status_code == 429


def test_gefaelschtes_cookie(client):
    anmelden(client, "Jörg"), anmelden(client, "Lars")
    wert = auth.cookie_wert("Jörg")
    assert auth.person(wert) == "Jörg"
    name, ablauf, sig = wert.split(".")
    fremd = auth.cookie_wert("Lars").split(".")[0]
    assert auth.person(f"{fremd}.{ablauf}.{sig}") is None
    assert auth.person(f"{name}.1.{auth._signatur(name + '.1', store.passwort('Jörg'))}") is None  # abgelaufen
    for kaputt in (None, "", "a", "ä.ü.ö", "9." + wert):
        assert auth.person(kaputt) is None


def test_kaputte_und_zu_lange_aufnahme(client, monkeypatch):
    client.post("/api/login", json={"name": "Sven", "password": "test-passwort"})
    for kaputt in (b"kein Audio", b""):
        assert "kein lesbarer Ton" in umwandeln(client, kaputt)[-1]["detail"]
    monkeypatch.setattr(config, "MAX_SECONDS", 1)
    assert "höchstens" in umwandeln(client, wav(8))[-1]["detail"]
    monkeypatch.setattr(config, "MAX_BYTES", 1000)
    assert client.post("/api/transcribe", content=wav(1)).status_code == 413


def test_abschnitte_verlieren_nichts():
    ton = np.random.default_rng(1).normal(0, 0.1, 95 * audio.RATE).astype(np.float32)
    teile = audio.abschnitte(ton)
    assert np.array_equal(np.concatenate(teile), ton)
    assert max(t.size for t in teile) <= audio.ABSCHNITT * audio.RATE


def test_stille():
    assert audio.still(np.zeros(audio.RATE, dtype=np.float32))


def test_absturz_blockiert_nichts(client, monkeypatch):
    from app import main

    def kaputt(*_):
        raise RuntimeError

    client.post("/api/login", json={"name": "Sven", "password": "test-passwort"})
    monkeypatch.setattr(speech, "erkennen", kaputt)
    for _ in range(main.MAX_WARTEND + 1):
        assert umwandeln(client, wav(1))[-1]["step"] == "error"
    assert main._laufend == 0


@pytest.fixture
def leerlauf(monkeypatch):
    """Ein Modell, das nur zählt, wie oft es lief."""
    laeufe = []
    monkeypatch.setattr(speech, "_modell", type("M", (), {"recognize": lambda _, ton, sample_rate: laeufe.append((ton.size, speech.grund()))})())
    monkeypatch.setattr(speech, "_zuletzt", speech.time.monotonic())
    return laeufe


def test_modell_bleibt_wach(leerlauf, monkeypatch):
    assert not speech.aufwaermen(60) and not leerlauf and speech.grund() is None  # gerade erst benutzt
    monkeypatch.setattr(speech, "_zuletzt", speech.time.monotonic() - 2 * speech.KALT)
    assert speech.grund() == "cold"
    with speech._sperre:  # jemand ist dran: nicht dazwischendrängen
        assert not speech.aufwaermen(60)
    assert speech.aufwaermen(60) and leerlauf == [(5 * audio.RATE, "cold")]
    assert speech.grund() is None and not speech.aufwaermen(60)
    with speech._sperre:
        assert speech.grund() == "busy"


def test_vorwaermen_beim_sprechen(client, monkeypatch):
    assert client.post("/api/warm").status_code == 401
    anmelden(client, "Sven")
    gerufen, anfragen = [], []
    monkeypatch.setattr(speech, "aufwaermen", gerufen.append)
    monkeypatch.setattr(config, "POLISH_KEY", "test")
    monkeypatch.setattr(polish, "_zuletzt", float("-inf"))
    monkeypatch.setattr(polish, "_verbindung", httpx.AsyncClient(base_url="http://x", transport=httpx.MockTransport(lambda r: anfragen.append((r.method, r.content)) or httpx.Response(404))))
    assert client.post("/api/warm").status_code == 202 and not anfragen  # Glätten ist aus: keine Verbindung nach draußen
    for _ in range(2):
        client.post("/api/warm?polish=true")
    assert len(gerufen) == 3 and anfragen == [("HEAD", b"")]  # kein Text, und nur einmal


def test_sagt_warum_es_dauert(client, monkeypatch):
    anmelden(client, "Sven")
    monkeypatch.setattr(speech, "grund", lambda: "cold")
    assert umwandeln(client, wav(2))[2] == {"step": "slow", "reason": "cold"}


ZEITEN = {"record": 5000, "upload": 10, "decode": 20, "recognize": 300, "output": 5}
SCHRITTE = {"upload": 10, "decode": 20, "recognize": 300, "polish": 0, "output": 5}


def eintrag(text, **mehr):
    return {"text": text, "audio": 5, "parts": 1, "bytes": 900, "times": ZEITEN, **mehr}


def anmelden(client, name):
    """Legt das Konto beim ersten Mal an."""
    passwort = f"passwort von {' '.join(name.split()).casefold()}"
    if client.post("/api/login", json={"name": name, "password": passwort}).status_code != 200:
        assert store.person_anlegen(name, auth.verschluesseln(passwort), None)
        assert client.post("/api/login", json={"name": name, "password": passwort}).status_code == 200
    auth._fehler.clear()


def test_passwort_aendern(client):
    assert client.post("/api/password", json={"old": "x", "new": "lang genug 1"}).status_code == 401
    anmelden(client, "Lars")
    alt, bisher = client.cookies[auth.COOKIE], "passwort von lars"
    for old, new, code in ((bisher, "kurz", 400), ("falsch", "lang genug 1", 401), (bisher, bisher, 400), (bisher, "lang genug 1", 200)):
        assert client.post("/api/password", json={"old": old, "new": new}).status_code == code
    assert client.get("/api/me").json()["name"] == "Lars"
    client.cookies.clear()
    assert client.get("/api/me", headers={"cookie": f"{auth.COOKIE}={alt}"}).status_code == 401  # andere Geräte sind abgemeldet
    assert client.post("/api/login", json={"name": " lars ", "password": "lang genug 1"}).status_code == 200
    assert b"lang genug" not in (store.Path(config.DATA_DIR) / "speakling.db").read_bytes()
    assert not store.passwort_setzen("Lars", "salz$neu", "salz$veraltet")


def test_erste_anmeldung_wird_administrator(client):
    """Danach ist das Passwort aus der Umgebung wertlos, auch für Namen ohne Konto."""
    erste = lambda name: client.post("/api/login", json={"name": name, "password": "test-passwort"}).status_code
    assert erste("Sven") == 200 and client.get("/api/me").json()["admin"] is True
    nummer = store.speichern("Lars", eintrag("von früher"))
    assert erste("Lars") == erste("Gast") == 401 and erste("sven") == 200
    # Wer noch nie ein Passwort hatte, bekommt eins und findet seine Aufnahmen wieder
    assert [(p["name"], p["access"]) for p in client.get("/api/people").json()["people"]] == [("Lars", False), ("Sven", True)]
    assert client.put("/api/people", json={"name": "Lars", "admin": True}).status_code == 409
    neu = client.put("/api/people/password", json={"name": "lars"}).json()
    assert neu["name"] == "Lars" and client.post("/api/login", json=neu).status_code == 200
    assert [e["id"] for e in client.get("/api/recordings").json()["items"]] == [nummer]


def test_nutzerverwaltung(client):
    anmelden(client, "Lars")
    lars = client.post("/api/recordings", json=eintrag("geheim")).json()["id"]
    anmelden(client, "Sven")
    liste, passwort = "/api/people", "/api/people/password"
    for methode, pfad, daten in (("GET", liste, None), ("POST", liste, {"name": "Neu"}), ("PUT", liste, {"name": "Sven", "admin": True}), ("DELETE", liste, {"name": "Lars"}), ("PUT", passwort, {"name": "Lars"}), ("POST", passwort, {"name": "Lars"})):
        assert client.request(methode, pfad, json=daten).status_code == 403
    assert client.get("/api/me").json()["admin"] is False and store.admin_setzen("sven", True) and client.get("/api/me").json()["admin"] is True
    sven = client.cookies[auth.COOKIE]

    def als(cookie):
        client.cookies.clear()
        client.cookies.set(auth.COOKIE, cookie)

    for name, pw, code in (("lars", "", 409), ("  ", "", 400), ("x" * 41, "", 400), ("Neu", "kurz", 400)):
        assert client.post(liste, json={"name": name, "password": pw}).status_code == code
    demo = client.post(liste, json={"name": " Demo  Nutzer ", "password": "Standard-Demo"}).json()
    assert (demo["name"], demo["password"]) == ("Demo Nutzer", "Standard-Demo")
    zweite = client.post(liste, json={"name": "Zwei"}).json()
    assert len(zweite["password"]) == 14
    r = client.get(liste)
    assert [(p["name"], p["given"], p["admin"], p["count"]) for p in r.json()["people"]] == [("Demo Nutzer", True, False, 0), ("Lars", False, False, 1), ("Sven", False, True, 0), ("Zwei", True, False, 0)]
    assert not any(x in r.text for x in ("geheim", "Standard-Demo", zweite["password"]))
    assert client.post(passwort, json={"name": "demo nutzer"}).json() == demo
    assert client.post(passwort, json={"name": "Lars"}).status_code == client.post(passwort, json={"name": "Niemand"}).status_code == 409  # eigenes kennt niemand
    for datei in store.Path(config.DATA_DIR).glob("speakling.db*"):
        assert b"Standard-Demo" not in datei.read_bytes()

    # Mit dem vergebenen Passwort geht alles. Nach dem eigenen lässt es sich nicht mehr zeigen
    client.cookies.clear()
    assert client.post("/api/login", json={**demo, "name": "demo nutzer"}).status_code == 200 and client.get("/api/me").json()["given"] is True
    client.put("/api/words", json={"words": [{"word": "Demo"}]})
    bild = client.post("/api/images", content=b"\x89PNG\r\n\x1a\n").json()["id"]
    assert client.post("/api/password", json={"old": "Standard-Demo", "new": "ein eigenes 1"}).status_code == 200 and client.get("/api/me").json()["given"] is False
    cookie = client.cookies[auth.COOKIE]
    als(sven)
    assert client.post(passwort, json={"name": "Demo Nutzer"}).status_code == 409

    # Administratoren setzen jedes Passwort außer dem eigenen, auch das anderer Administratoren
    assert client.put(liste, json={"name": "Demo Nutzer", "admin": True}).status_code == 200
    assert client.put(passwort, json={"name": "SVEN"}).status_code == client.put(liste, json={"name": "SVEN", "admin": False}).status_code == 409
    assert client.put(passwort, json={"name": "Niemand"}).status_code == 404
    neu = client.put(passwort, json={"name": "Demo Nutzer"}).json()
    assert client.post(passwort, json={"name": "Demo Nutzer"}).json() == neu
    als(cookie)
    assert client.get("/api/me").status_code == 401
    client.cookies.clear()
    assert client.post("/api/login", json=neu).status_code == 200
    cookie = client.cookies[auth.COOKIE]

    als(sven)
    for name in ("Demo Nutzer", "Sven", "Niemand"):  # Administratoren sind geschützt
        assert client.request("DELETE", liste, json={"name": name}).status_code == 409
    client.put(liste, json={"name": "Demo Nutzer", "admin": False})
    for name in ("demo nutzer", "Zwei"):
        assert client.request("DELETE", liste, json={"name": name}).status_code == 200
    assert [p["name"] for p in client.get(liste).json()["people"]] == ["Lars", "Sven"]
    assert not store.woerter("Demo Nutzer") and not store.bild("Demo Nutzer", bild) and store.eine("Lars", lars)
    als(cookie)
    assert client.get("/api/me").status_code == 401 and client.post("/api/login", json=neu).status_code == 401


def test_verlauf_ist_privat(client):
    assert client.get("/api/recordings").status_code == 401
    assert client.post("/api/recordings", json=eintrag("x")).status_code == 401
    anmelden(client, "Sven")
    nr_sven = client.post("/api/recordings", json=eintrag("von Sven")).json()["id"]
    anmelden(client, "Lars")
    client.post("/api/recordings", json=eintrag("von Lars", person="Sven"))  # Name kommt nur aus der Anmeldung
    alle = client.get("/api/recordings?person=Sven").json()
    assert [(e["person"], e["text"]) for e in alle["items"]] == [("Lars", "von Lars")] and alle["found"] == 1
    assert alle["sum"] == {"count": 1, "timed": 1, "polished": 0, "audio": eintrag("x")["audio"], "wait": sum(SCHRITTE.values()), "ahead": 0, "steps": SCHRITTE, "tokens": {}}
    assert "von Sven" not in client.get("/api/recordings?query=Sven").text and len(client.get("/api/recordings.csv").text.splitlines()) == 2
    for methode, pfad, daten in (("PUT", "", eintrag("x")), ("DELETE", "", None), ("GET", "/notes", None), ("PUT", "/notes", {"blocks": []}), ("PUT", "/speaker", {"line": 0, "name": "x"})):
        assert client.request(methode, f"/api/recordings/{nr_sven}{pfad}", json=daten).status_code == 404
    assert client.delete("/api/recordings").json() == {"deleted": 1}
    anmelden(client, "  sven ")
    assert client.get("/api/me").json()["name"] == "Sven"
    assert client.delete(f"/api/recordings/{nr_sven}").status_code == 200


def test_suche(client):
    anmelden(client, "Sven")
    client.post("/api/recordings", json=eintrag("Der Termin mit der Straßenbaufirma ist am Dienstag um neun Uhr im Büro, danach essen wir etwas zusammen in der Stadt."))
    client.post("/api/recordings", json=eintrag("Hallo", kind="notes", lines=ZEILEN, title="Planung", summary={"text": "Es ging um Farben.", "decisions": ["Die Wand wird grün."]}))
    nummer = client.post("/api/recordings", json=eintrag("Nichts Besonderes")).json()["id"]
    client.put(f"/api/recordings/{nummer}/notes", json={"blocks": [{"text": "Schlüssel holen"}]})
    suche = lambda q, **mehr: client.get("/api/recordings", params={"query": q, **mehr}).json()
    d = suche("DIENSTAG termin")
    assert d["found"] == 1 and d["sum"]["count"] == 3 and "Straßenbaufirma" in d["items"][0]["hit"]
    assert [e["hit"] for e in suche("wand grün")["items"]] == ["Es ging um Farben. Entscheidungen · Die Wand wird grün."]
    assert [e["hit"] for e in suche("person 2")["items"]] == [None] and suche("schlüssel")["items"][0]["noted"] is True
    assert suche("e", limit=1)["found"] == 3 and len(suche("e", limit=1)["items"]) == 1 and suche("gibtesnicht")["items"] == []


def test_verlauf_prueft_eingaben(client):
    anmelden(client, "Sven")
    assert client.post("/api/login", json={"name": "  ", "password": "test-passwort"}).status_code == 400
    assert client.post("/api/recordings", json=eintrag("")).status_code == 422
    assert client.post("/api/recordings", json=eintrag("x", times={**ZEITEN, "upload": -1})).status_code == 422
    client.post("/api/recordings", json=eintrag("neu"))
    client.post("/api/recordings", json=eintrag("früher", at="2026-12-30T13:00:00+01:00"))
    items = client.get("/api/recordings").json()["items"]
    assert [e["text"] for e in items] == ["neu", "früher"] and items[1]["at"] == "2026-12-30T12:00:00+00:00"


def test_verlauf_laedt_nur_neues(client):
    anmelden(client, "Sven")
    client.post("/api/recordings", json=eintrag("Eins"))
    stand = client.get("/api/recordings").json()["stand"]
    assert client.get("/api/recordings", params={"known": stand}).json() == {"stand": stand, "same": True}
    client.post("/api/recordings", json=eintrag("Zwei"))
    neu = client.get("/api/recordings", params={"known": stand}).json()
    assert neu["stand"] != stand and len(neu["items"]) == 2


def test_uebernehmen_darf_man_wiederholen(client):
    anmelden(client, "Sven")
    alt = eintrag("Aus einem anderen Programm", kind="notes", at="2026-10-01T08:00:00+00:00", title="Planung", summary={"text": "Kurz."})
    nummer = client.post("/api/recordings", json=alt).json()["id"]
    assert client.post("/api/recordings", json=alt).json() == {"id": nummer, "known": True}
    assert client.get("/api/recordings").json()["found"] == 1
    client.delete(f"/api/recordings/{nummer}")
    assert client.post("/api/recordings", json={**alt, "restore": nummer}).json() == {"id": nummer}
    anmelden(client, "Lars")
    assert "known" not in client.post("/api/recordings", json=alt).json()


def test_dateiname_und_alte_datenbank(client):
    anmelden(client, "Sven")
    with store._db() as db:  # Stand vor den Dateinamen
        db.execute("ALTER TABLE recordings DROP COLUMN file")
        db.execute("ALTER TABLE recordings DROP COLUMN kind")
        db.execute("ALTER TABLE recordings DROP COLUMN client")
        db.execute("INSERT INTO recordings (person, at, text, audio, parts, bytes, times) VALUES ('Sven', '2026-01-01', 'alt', 1, 1, 1, '{}')")
    store.anlegen()
    client.post("/api/recordings", json=eintrag("neu", file="WhatsApp Audio.opus"))
    assert [(e["text"], e["file"]) for e in client.get("/api/recordings").json()["items"]] == [("neu", "WhatsApp Audio.opus"), ("alt", None)]


def test_laufende_notizen(client):
    anmelden(client, "Sven")
    nummer = client.post("/api/recordings", json=eintrag("Anfang", kind="notes")).json()["id"]
    assert client.put(f"/api/recordings/{nummer}", json=eintrag("Anfang und Ende", kind="notes", audio=7000)).status_code == 200
    d = client.get("/api/recordings").json()
    assert (d["items"][0]["text"], d["items"][0]["kind"], len(d["items"])) == ("Anfang und Ende", "notes", 1)
    assert d["sum"] == {"count": 1, "timed": 0, "polished": 0, "audio": 0, "wait": 0, "ahead": 0, "steps": dict.fromkeys(SCHRITTE, 0), "tokens": {}}
    anmelden(client, "Lars")
    assert client.put(f"/api/recordings/{nummer}", json=eintrag("fremd")).status_code == 404


def test_saetze_mit_zeiten(client):
    s = speech.saetze([" Ja", ".", " Gut", ",", " 3", ".5", " Euro", " dann"], [1, 1.2, 1.3, 1.5, 1.6, 1.8, 2, 4], [1.2, 1.3, 1.5, 1.6, 1.8, 2, 2.4, 4.2])
    assert [(x["start"], x["end"], x["text"]) for x in s] == [(1, 1.3, "Ja."), (1.3, 2.4, "Gut, 3.5 Euro"), (4, 4.2, "dann")]
    anmelden(client, "Sven")
    assert "lines" not in umwandeln(client, wav(2))[-1]
    fertig = json.loads(client.post("/api/transcribe?lines=1", content=wav(40)).text.splitlines()[-1])
    assert [z["text"] for z in fertig["lines"]] == ["Hallo Welt."] * 2 and fertig["lines"][1]["start"] > 18


def test_uebersprungenes_wird_gefunden(client, monkeypatch):
    laut, leise = np.random.default_rng(1).normal(0, 0.1, 3 * audio.RATE).astype(np.float32), np.zeros(audio.RATE, dtype=np.float32)
    ton = np.concatenate([laut, leise, laut, leise])
    assert speech.luecken(ton, [{"start": 0, "end": 7.0}]) == []
    ((von, bis),) = speech.luecken(ton, [{"start": 0.1, "end": 3.0}])
    assert 3.7 < von / audio.RATE < 4 and 7 < bis / audio.RATE < 7.3
    assert len(speech.luecken(ton, [])) == 2


ZEILEN = [{"at": 1.5, "who": "Sven", "text": "Hallo Lars."}, {"at": 4, "who": "Person 1", "text": "Hallo Sven."}, {"at": 9, "who": "Person 2", "text": "Guten Tag."}, {"at": 12, "who": "Person 1", "text": "Los."}]


def test_mitschrift_mit_sprechern(modell, client):
    anmelden(client, "Sven")
    modell.antwort = lambda t: "Person 1 = Lars\nPerson 2 = Sven\nPerson 3 = Lars\nSven = Ole" if "Person 1:" in t else "Kurzer Name"
    nummer = client.post("/api/recordings", json=eintrag("Hallo", kind="notes", lines=ZEILEN)).json()["id"]
    wer = lambda: [z["who"] for z in client.get("/api/recordings").json()["items"][0]["lines"]]
    assert not modell.anfragen and wer() == ["Sven", "Person 1", "Person 2", "Person 1"]
    client.put(f"/api/recordings/{nummer}", json=eintrag("Hallo", kind="notes", lines=ZEILEN, name=True))
    assert wer() == ["Sven", "Lars?", "Person 2", "Lars?"]
    assert client.put(f"/api/recordings/{nummer}/speaker", json={"line": 3, "name": " Lars  W "}).status_code == 200
    assert wer() == ["Sven", "Lars W", "Person 2", "Lars W"]
    assert client.put(f"/api/recordings/{nummer}/speaker", json={"line": 9, "name": "x"}).status_code == 404
    anmelden(client, "Lars")
    assert client.put(f"/api/recordings/{nummer}/speaker", json={"line": 0, "name": "x"}).status_code == 404


def test_anmeldung_verlaengert_sich(client, monkeypatch):
    anmelden(client, "Sven")
    assert "set-cookie" not in client.get("/api/me").headers
    frueher = auth.time.time() - 3 * 24 * 3600
    with monkeypatch.context() as m:
        m.setattr(auth.time, "time", lambda: frueher)
        alt = auth.cookie_wert("Sven")
    client.cookies.clear()
    r = client.get("/api/me", headers={"cookie": f"{auth.COOKIE}={alt}"})
    assert r.json()["name"] == "Sven" and auth.COOKIE in r.headers["set-cookie"]


def test_zeiten_als_csv(client):
    assert client.get("/api/recordings.csv").status_code == 401
    anmelden(client, "=Sven")
    client.post("/api/recordings", json=eintrag("streng geheim", client="windows"))
    r = client.get("/api/recordings.csv")
    kopf, zeile = r.text.lstrip("\ufeff").splitlines()
    assert "geheim" not in r.text and len(kopf.split(";")) == len(zeile.split(";"))
    assert zeile.split(";")[1] == "'=Sven" and zeile.split(";")[3] == "Windows-App" and zeile.endswith(";300,0;0,0;5,0;335,0;0,0;aus;;;;;;;")
    client.post("/api/recordings", json=eintrag("vom Mac", client="mac"))
    client.post("/api/recordings", json=eintrag("im Browser"))
    assert {z.split(";")[3] for z in client.get("/api/recordings.csv").text.splitlines()[1:]} == {"Windows-App", "Mac-App", "Website"}
    assert client.post("/api/recordings", json=eintrag("x", client="toaster")).status_code == 422


@pytest.fixture
def modell(monkeypatch):
    """Ersetzt den Dienst fürs Glätten. antwort(text) liefert den neuen Text oder einen Statuscode."""
    m = type("Modell", (), {"anfragen": [], "antwort": staticmethod(lambda text: text.replace("Ähm ", ""))})()

    def dienst(request):
        d = json.loads(request.content)
        m.anfragen.append(d)
        neu = m.antwort(d["messages"][0]["content"].removeprefix("<diktat>\n").removesuffix("\n</diktat>"))
        if isinstance(neu, int):
            return httpx.Response(neu, json={})
        return httpx.Response(200, json={"content": [{"type": "text", "text": neu}], "stop_reason": "end_turn", "usage": {"input_tokens": 300, "output_tokens": 20}})

    monkeypatch.setattr(polish, "_transport", lambda: httpx.MockTransport(dienst))
    monkeypatch.setattr(config, "POLISH_KEY", "test")
    return m


def test_glaetten(modell, client):
    assert client.post("/api/polish", json={"text": "x"}).status_code == 401
    anmelden(client, "Sven")
    assert client.get("/api/me").json()["polish"] is True
    liste = [{"word": " Hostinger "}, {"word": ""}, {"word": "Hostinger", "wrong": ["Ostinger ", "Hostinger"]}, {"word": "Speakling"}]
    assert client.put("/api/words", json={"words": liste}).json() == {"words": [{"word": "Hostinger", "wrong": ["Ostinger"]}, {"word": "Speakling", "wrong": []}]}
    assert client.post("/api/polish", json={"text": "Ähm Hallo Lars."}).json() == {"text": "Hallo Lars.", "tokens_in": 300, "tokens_out": 20}
    assert "- Hostinger\n- Speakling" in modell.anfragen[0]["system"]
    lang = " ".join(f"Das ist Satz Nummer {i}." for i in range(200))
    modell.anfragen.clear()
    assert client.post("/api/polish", json={"text": lang}).json()["text"] == lang  # Reihenfolge bleibt
    assert len(modell.anfragen) > 3


@pytest.mark.parametrize("antwort", [429, 500, "", "Gern! " * 40])
def test_glaetten_faellt_aus(modell, client, antwort):
    anmelden(client, "Sven")
    modell.antwort = lambda _: antwort
    assert client.post("/api/polish", json={"text": "Hallo Lars, wie geht es dir?"}).status_code == 502


def test_glaetten_ohne_schluessel(client, monkeypatch):
    monkeypatch.setattr(config, "POLISH_KEY", "")
    anmelden(client, "Sven")
    assert client.get("/api/me").json()["polish"] is False
    assert client.post("/api/polish", json={"text": "x"}).status_code == 501


def test_kurzer_name(modell, client):
    anmelden(client, "Sven")
    modell.antwort = lambda _: "„Termin mit Lars“"
    lang = "Wir treffen uns am Mittwoch um drei mit Lars im Büro."
    client.post("/api/recordings", json=eintrag(lang, raw="äh " + lang, times={**ZEITEN, "polish": 400}))
    client.post("/api/recordings", json=eintrag("Ja, passt.", times={**ZEITEN, "polish": 400}))
    client.post("/api/recordings", json=eintrag(lang + " Geheim."))  # Glätten war aus: geht nicht hinaus
    nummer = client.post("/api/recordings", json=eintrag(lang, kind="notes")).json()["id"]
    assert len(modell.anfragen) == 1
    client.put(f"/api/recordings/{nummer}", json=eintrag(lang, kind="notes", name=True))
    assert [e["title"] for e in client.get("/api/recordings").json()["items"]] == ["Termin mit Lars", None, "Ja, passt", "Termin mit Lars"]
    client.post("/api/recordings", json=eintrag(lang, title="Alter Name", times={**ZEITEN, "polish": 400}))  # zurückgeholt
    assert client.get("/api/recordings").json()["items"][0]["title"] == "Alter Name" and len(modell.anfragen) == 2


def test_tokens(modell, client):
    anmelden(client, "Sven")
    modell.antwort = lambda _: "Kurzer Name"
    lang = "Wir treffen uns am Mittwoch um drei mit Lars im Büro."
    client.post("/api/recordings", json=eintrag("alt, ohne Zählung"))
    client.post("/api/recordings", json=eintrag(lang, raw=lang, times={**ZEITEN, "polish": 400, "ahead": 200}, tokens={"recognize": 30, "polish_in": 500, "polish_out": 25}))
    d = client.get("/api/recordings").json()
    assert d["sum"]["ahead"] == 200
    assert d["sum"]["tokens"] == {"recognize": [30, 1], "polish_in": [500, 1], "polish_out": [25, 1], "name_in": [300, 1], "name_out": [20, 1]}
    assert client.get("/api/recordings.csv").text.splitlines()[2].endswith(";535,0;200,0;an;30;500;25;300;20;;")


def test_glaetten_im_verlauf(client):
    anmelden(client, "Sven")
    client.post("/api/recordings", json=eintrag("glatt", raw="äh glatt", times={**ZEITEN, "polish": 400}))
    client.post("/api/recordings", json=eintrag("roh", times={**ZEITEN, "polish": 6000}))
    client.post("/api/recordings", json=eintrag("aus"))
    d = client.get("/api/recordings").json()
    assert d["sum"]["polished"] == 2 and d["sum"]["steps"]["polish"] == 6400
    assert {e["text"]: e["raw"] for e in d["items"]} == {"glatt": "äh glatt", "roh": None, "aus": None}
    enden = [z.split(";")[-8] for z in client.get("/api/recordings.csv").text.splitlines()[1:]]
    assert enden == ["an", "fehlgeschlagen", "aus"]


def test_sicherung(client, tmp_path):
    anmelden(client, "Sven")
    client.post("/api/recordings", json=eintrag("wichtig"))
    store.sichern()
    (kopie,) = (tmp_path / "backups").glob("*.db")
    assert b"wichtig" in kopie.read_bytes()


@pytest.fixture
def mcp(client):
    """Liest mit dem Schlüssel von Sven."""
    anmelden(client, "Sven")
    schluessel = client.post("/api/mcp-key").json()["key"]

    def rufen(methode, **params):
        r = client.post("/mcp", json={"jsonrpc": "2.0", "id": 1, "method": methode, "params": params}, headers={"Authorization": f"Bearer {schluessel}"})
        assert r.status_code == 200 and r.headers["cache-control"] == "no-store"
        return r.json()

    def werkzeug(name, **args):
        r = rufen("tools/call", name=name, arguments=args)["result"]
        return r["content"][0]["text"] if r.get("isError") else json.loads(r["content"][0]["text"])

    rufen.werkzeug = werkzeug
    return rufen


def test_mcp_nur_mit_eigenem_schluessel(client):
    frage = {"jsonrpc": "2.0", "id": 1, "method": "tools/list"}
    anmelden(client, "Sven")
    erster = client.post("/api/mcp-key").json()["key"]
    neu = client.post("/api/mcp-key").json()
    assert neu["url"].endswith("/mcp") and client.get("/api/me").json()["mcp"] is True
    for kopf in ({}, {"Authorization": "Bearer "}, {"Authorization": "Bearer falsch"}, {"Authorization": neu["key"]}, {"Authorization": f"Bearer {erster}"}, {"Authorization": "Bearer schlüssel".encode()}):
        assert client.post("/mcp", json=frage, headers=kopf).status_code == 401  # auch das Cookie der Website genügt nicht
    richtig = {"Authorization": f"Bearer {neu['key']}"}
    assert client.get("/mcp", headers=richtig).status_code == 405
    assert client.post("/mcp", content=b"{", headers=richtig).status_code == 400
    assert client.post("/mcp", json={"jsonrpc": "2.0", "method": "notifications/initialized"}, headers=richtig).status_code == 202
    assert client.delete("/api/mcp-key").status_code == 200 and client.get("/api/me").json()["mcp"] is False
    assert client.post("/mcp", json=frage, headers=richtig).status_code == 401


def test_mcp_protokoll(mcp):
    r = mcp("initialize", protocolVersion="2025-06-18")["result"]
    assert r["protocolVersion"] == "2025-06-18" and r["serverInfo"]["name"] == "speakling"
    assert mcp("initialize", protocolVersion="1999-01-01")["result"]["protocolVersion"] == "2025-11-25"
    alle = mcp("tools/list")["result"]["tools"]
    assert all(w["annotations"]["readOnlyHint"] and w["inputSchema"]["type"] == "object" for w in alle)
    assert "anyOf" not in json.dumps(alle) and alle[0]["inputSchema"]["properties"]["kind"]["enum"] == ["dictation", "notes", "file"]
    assert mcp("gibt/es/nicht")["error"]["code"] == -32601
    assert mcp("tools/call", name="gibt_es_nicht")["error"]["code"] == -32602
    assert "limit" in mcp.werkzeug("list_recordings", limit=0) and "unfug" in mcp.werkzeug("list_recordings", unfug=1)


def test_mcp_suchen_und_lesen(client, mcp, monkeypatch):
    anmelden(client, "Sven")
    client.post("/api/recordings", json=eintrag("Größe prüfen", raw="äh Größe prüfen", at="2026-12-30T23:30:00Z", client="mac"))  # in Berlin schon der 31.
    notiz = client.post("/api/recordings", json=eintrag("Hallo", kind="notes", lines=ZEILEN, at="2026-12-29T10:00:00Z")).json()["id"]
    anmelden(client, "Lars")
    fremd = client.post("/api/recordings", json=eintrag("nur von Lars")).json()["id"]
    anmelden(client, "Sven")
    client.post("/api/recordings", json=eintrag("aus einer Datei", file="a.opus", at="2026-07-01T10:00:00Z", summary={"text": "Kurz", "steps": ["Lars ruft an."]}))
    suche = lambda **a: [e["excerpt"] for e in mcp.werkzeug("list_recordings", **a)["recordings"]]
    assert suche() == ["Größe prüfen", "Hallo", "aus einer Datei"]
    assert suche(query="GRÖSSE äh") == suche(since="2026-12-31") == suche(client="mac") == ["Größe prüfen"]
    assert suche(query="person 2") == suche(kind="notes") == ["Hallo"] and suche(until="2026-07-01") == suche(query="lars ruft") == ["aus einer Datei"]
    r = mcp.werkzeug("list_recordings", limit=1, offset=1)
    assert (r["found"], r["next_offset"], r["recordings"][0]["speakers"]) == (3, 2, ["Sven", "Person 1", "Person 2"])
    datei = mcp.werkzeug("list_recordings", kind="file")["recordings"][0]
    assert datei["at"] == "2026-07-01T12:00+02:00" and datei["has_summary"] and mcp.werkzeug("get_recording", id=datei["id"])["summary"]["steps"] == ["Lars ruft an."]
    assert mcp.werkzeug("get_recording", id=notiz)["text"].splitlines()[1] == "[0:00:04] Person 1: Hallo Sven."
    assert mcp.werkzeug("get_recording", id=1, original=True)["text"] == "äh Größe prüfen"
    assert "not cleaned" in mcp.werkzeug("get_recording", id=notiz, original=True) and "not found" in mcp.werkzeug("get_recording", id=99)
    assert "not found" in mcp.werkzeug("get_recording", id=fremd)
    from app import mcp as modul
    monkeypatch.setattr(modul, "STUECK", 5)
    teile, ab = [], 0
    while ab is not None:
        r = mcp.werkzeug("get_recording", id=1, offset=ab)
        teile.append(r["text"])
        ab = r.get("next_offset")
    assert teile == ["Größe", " prüf", "en"]


def test_mcp_statistik(client, mcp):
    assert mcp.werkzeug("get_statistics", group_by="day") == {"total": {"recordings": 0, "words": 0, "audio_minutes": 0.0, "cleanup": {"on": 0, "failed": 0}, "tokens": {"recognition": 0, "claude_in": 0, "claude_out": 0}}, "groups": []}
    anmelden(client, "Sven")
    client.post("/api/recordings", json=eintrag("eins zwei drei", audio=2, at="2026-12-01T10:00:00Z", tokens={"recognize": 7, "polish_in": 100, "name_in": 11, "polish_out": 5}))
    client.post("/api/recordings", json=eintrag("vier", audio=2, raw="äh vier", at="2026-12-02T10:00:00Z", times={**ZEITEN, "polish": 400, "ahead": 35}))
    client.post("/api/recordings", json=eintrag("lange Notiz", kind="notes", audio=3600, at="2026-11-30T10:00:00Z", times={**ZEITEN, "recognize": 90000}))
    r = mcp.werkzeug("get_statistics", group_by="month")
    assert r["total"] == {"recordings": 3, "words": 6, "audio_minutes": 60.1, "dictation_words_per_minute": 60, "average_wait_ms": 518,
                          "average_step_ms": {**SCHRITTE, "polish": 400}, "cleanup": {"on": 1, "failed": 0}, "tokens": {"recognition": 7, "claude_in": 111, "claude_out": 5}}
    assert [(g["month"], g["recordings"]) for g in r["groups"]] == [("2026-11", 1), ("2026-12", 2)] and r["first"].startswith("2026-11-30T11:00")
    assert [g["kind"] for g in mcp.werkzeug("get_statistics", group_by="kind")["groups"]] == ["dictation", "notes"]
    assert [g["week"] for g in mcp.werkzeug("get_statistics", group_by="week")["groups"]] == ["2026-W49"]


PNG = b"\x89PNG\r\n\x1a\n" + b"x" * 20


def gespeichert(client, **mehr):
    r = client.post("/api/recordings", json=eintrag("Hallo", **mehr))
    assert r.status_code == 201
    return r.json()["id"]


def test_eigene_notizen_mit_bild(client):
    assert client.post("/api/images", content=PNG).status_code == 401
    anmelden(client, "Sven")
    nummer = gespeichert(client)
    bild = client.post("/api/images", content=PNG).json()["id"]
    assert client.post("/api/images", content=b"<svg onload=alert(1)>").status_code == 415
    assert client.post("/api/images", content=PNG + b"x" * config.MAX_IMAGE).status_code == 413
    r = client.get(f"/api/images/{bild}")
    assert (r.content, r.headers["content-type"], r.headers["x-content-type-options"]) == (PNG, "image/png", "nosniff")
    bloecke = [{"text": "Vorher\n"}, {"image": bild}, {"text": "\nNachher"}]
    assert client.put(f"/api/recordings/{nummer}/notes", json={"blocks": [*bloecke, {"image": "0" * 32}]}).status_code == 200
    assert client.get(f"/api/recordings/{nummer}/notes").json()["blocks"] == bloecke
    assert client.get("/api/recordings").json()["items"][0]["noted"] is True
    assert client.put("/api/recordings/999/notes", json={"blocks": bloecke}).status_code == 404
    assert client.put(f"/api/recordings/{nummer}/notes", json={"blocks": [{"image": "../x"}]}).status_code == 422
    anmelden(client, "Lars")
    fremd = client.post("/api/images", content=PNG).json()["id"]
    assert client.get(f"/api/images/{bild}").status_code == 404 and client.get(f"/api/images/{fremd}").status_code == 200
    with store._db() as db:  # aus der Zeit, als der Verlauf gemeinsam war
        db.execute("INSERT INTO notes VALUES (?,?,?,?)", (nummer, "Lars", json.dumps([{"text": "von Lars"}, {"image": fremd}]), "2026-12-01"))
    anmelden(client, "Sven")
    r = client.get(f"/api/recordings/{nummer}/notes").json()
    assert r["blocks"] == bloecke and [n["person"] for n in r["others"]] == ["Lars"] and client.get(f"/api/images/{fremd}").status_code == 200
    with store._db() as db:
        db.execute("DELETE FROM notes WHERE person = 'Lars'")
    client.put(f"/api/recordings/{nummer}/notes", json={"blocks": [{"text": " \n"}]})
    assert client.get("/api/recordings").json()["items"][0]["noted"] is False


def test_zurueckholen_behaelt_notizen(client):
    anmelden(client, "Sven")
    nummer = gespeichert(client)
    client.put(f"/api/recordings/{nummer}/notes", json={"blocks": [{"text": "Wichtig"}]})
    client.delete(f"/api/recordings/{nummer}")
    assert gespeichert(client, restore=nummer) == nummer
    assert client.get(f"/api/recordings/{nummer}/notes").json()["blocks"] == [{"text": "Wichtig"}]
    assert gespeichert(client, restore=nummer) == nummer + 1  # schon vergeben
    assert gespeichert(client, restore=5000) == nummer + 2  # gab es nie
    client.delete("/api/recordings")
    assert client.get(f"/api/recordings/{nummer}/notes").status_code == 404 and store.notizen("Sven") == {}


def test_aufraeumen(client):
    anmelden(client, "Sven")
    nummer = gespeichert(client)
    benutzt, alt, neu = (client.post("/api/images", content=PNG).json()["id"] for _ in range(3))
    client.put(f"/api/recordings/{nummer}/notes", json={"blocks": [{"image": benutzt}]})
    with store._db() as db:
        db.execute("UPDATE images SET at = '2020-01-01T00:00:00+00:00' WHERE id != ?", (neu,))
    store.aufraeumen()
    assert [client.get(f"/api/images/{b}").status_code for b in (benutzt, alt, neu)] == [200, 404, 200]
    client.delete(f"/api/recordings/{nummer}")
    store.aufraeumen()
    assert store.notizen("Sven") == {} and client.get(f"/api/images/{benutzt}").status_code == 404


def test_mcp_notizen_und_bilder(client, mcp):
    anmelden(client, "Sven")
    ohne, nummer = gespeichert(client), gespeichert(client)
    bild = client.post("/api/images", content=PNG).json()["id"]
    client.put(f"/api/recordings/{nummer}/notes", json={"blocks": [{"text": "Rückruf bei Weber\n"}, {"image": bild}]})
    (n,) = mcp.werkzeug("get_recording", id=nummer)["personal_notes"]
    assert (n["person"], n["text"], n["images"]) == ("Sven", f"Rückruf bei Weber\n[image:{bild}]", [bild])
    assert "personal_notes" not in mcp.werkzeug("get_recording", id=ohne)
    for suche in ({"with_notes": True}, {"query": "weber"}):
        (e,) = mcp.werkzeug("list_recordings", **suche)["recordings"]
        assert (e["id"], e["has_notes"]) == (nummer, True)
    (b,) = mcp("tools/call", name="get_image", arguments={"id": bild})["result"]["content"]
    assert (b["type"], b["mimeType"], base64.b64decode(b["data"])) == ("image", "image/png", PNG)
    assert "not found" in mcp.werkzeug("get_image", id="0" * 32)


def begriff(wort, *falsch):
    return {"word": wort, "wrong": list(falsch)}


def test_woerterbuch_ersetzt():
    eigene = [begriff("FunkOS", "Funkos", "Fund OS"), begriff("Hostinger"), begriff("DATEV"), begriff("iPhone"), begriff("Haren"), begriff("Zalando"), begriff("A+V")]
    a = lambda text: terms.anwenden(text, eigene)
    assert a("Das funkos, das fund OS und Funk-OS.") == "Das FunkOS, das FunkOS und FunkOS."
    assert a("Fund. OS, Funk, OS") == "Fund. OS, Funk, OS"  # nie über Satzzeichen
    assert a("i Phone und IPHONE") == "iPhone und iPhone" and a("") == "" and terms.anwenden("x", []) == "x"
    # Hörfehler ja, normale Wörter und gebeugte Formen nein
    assert a("Haustinger, Solando und Hostingers Datei.") == "Hostinger, Zalando und Hostingers Datei."
    assert a("Wir haben die Daten schneller.") == "Wir haben die Daten schneller."


def test_woerterbuch_ohne_glaetten(client, monkeypatch):
    anmelden(client, "Sven")
    assert client.post("/api/words", json={"word": "  Welt AG "}).json() == {"word": "Welt AG"}
    assert client.post("/api/words", json={"word": "Welt AG"}).status_code == 201 and client.post("/api/words", json={"word": " !? "}).status_code == 400
    client.put("/api/words", json={"words": [begriff("Welt AG", "Welt")]})
    assert umwandeln(client, wav(2))[-1]["text"] == "Hallo Welt AG."
    assert json.loads(client.post("/api/transcribe?lines=1", content=wav(2)).text.splitlines()[-1])["lines"][0]["text"] == "Hallo Welt AG."
    anmelden(client, "Lars")  # hat sein eigenes
    assert client.get("/api/words").json() == {"words": []} and umwandeln(client, wav(2))[-1]["text"] == "Hallo Welt."
    from app import main
    monkeypatch.setattr(main, "HOECHSTENS", 1)
    assert client.post("/api/words", json={"word": "eins"}).status_code == 201 and client.post("/api/words", json={"word": "zwei"}).status_code == 409


def test_gemeinsames_woerterbuch_wird_aufgeteilt(client):
    anmelden(client, "Sven")
    client.post("/api/recordings", json=eintrag("x"))
    with store._db() as db:  # Stand davor
        db.execute("CREATE TABLE words (word TEXT PRIMARY KEY)")
        db.execute("INSERT INTO words VALUES ('Hostinger')")
    store.anlegen(), store.anlegen()
    assert store.woerter("Sven") == [begriff("Hostinger")] and store.woerter("Lars") == []


FASSUNG = "## Kurzfassung\nEs ging um den **Umzug**.\n\n## Entscheidungen\n- Umzug am 3. Mai\n\n## Nächste Schritte\n* Lars bestellt den Wagen.\n2. Sven packt."


def test_zusammenfassung(modell, client, mcp):
    lang = "Wir ziehen um. " * 30
    modell.antwort = lambda t: FASSUNG if "[0:00]" in t else "Umzug"
    zeilen = [{"at": 1.5, "who": "Sven", "text": lang}]
    nummer = client.post("/api/recordings", json=eintrag("Anfang", kind="notes")).json()["id"]
    lesen = lambda: client.get("/api/recordings").json()["items"][0]
    client.put(f"/api/recordings/{nummer}", json=eintrag(lang, kind="notes", lines=zeilen))
    assert not modell.anfragen and lesen()["summary"] is None  # läuft noch, oder Glätten ist aus
    client.put(f"/api/recordings/{nummer}", json=eintrag(lang, kind="notes", lines=zeilen, name=True))
    fertig = {"text": "Es ging um den Umzug.", "decisions": ["Umzug am 3. Mai"], "steps": ["Lars bestellt den Wagen.", "Sven packt."]}
    assert lesen()["summary"] == fertig == mcp.werkzeug("get_recording", id=nummer)["summary"] and lesen()["tokens"]["sum_in"] == 300
    assert client.get("/api/recordings?query=wagen").json()["found"] == 1
    modell.antwort = lambda _: "## Kurzfassung\nNeu.\n## Entscheidungen\nkeine\n## Nächste Schritte\nKeine."
    assert client.post(f"/api/recordings/{nummer}/summary").json() == {"text": "Neu.", "decisions": [], "steps": []}
    modell.antwort = lambda _: "Dazu kann ich nichts sagen."
    assert client.post(f"/api/recordings/{nummer}/summary").status_code == 502 and lesen()["summary"]["text"] == "Neu."
    anmelden(client, "Lars")
    assert client.post(f"/api/recordings/{nummer}/summary").status_code == 404


def test_kurzes_gespraech_ohne_zusammenfassung(modell, client):
    anmelden(client, "Sven")
    modell.antwort = lambda _: "Kurzer Name"
    client.post("/api/recordings", json=eintrag("Ja, das machen wir so, bis morgen dann.", kind="notes", name=True))
    client.post("/api/recordings", json=eintrag("Langes Diktat. " * 50, times={**ZEITEN, "polish": 400}))
    assert len(modell.anfragen) == 2  # nur die Namen


def test_nutzung_je_tag(client):
    assert client.get("/api/usage").status_code == 401
    anmelden(client, "Sven")
    assert client.get("/api/usage").json() == {"days": [], "imported": 0}
    client.post("/api/recordings", json=eintrag("eins zwei drei", audio=60, at="2026-12-30T23:30:00Z", times={**ZEITEN, "recognize": 20000, "polish": 400, "ahead": 100}, tokens={"recognize": 7}))  # in Berlin schon der 31.
    client.post("/api/recordings", json=eintrag("vier", audio=30, at="2026-12-31T10:00:00Z", title="Kurz"))
    client.post("/api/recordings", json=eintrag("aus einer Datei", file="a.opus", at="2027-01-01T10:00:00Z"))
    client.post("/api/recordings", json=eintrag("langes Gespräch", kind="notes", audio=3600, at="2027-01-01T11:00:00Z"))
    client.post("/api/recordings", json=eintrag("übernommen", kind="notes", audio=3600, at="2025-01-01T11:00:00Z", times=dict.fromkeys(ZEITEN, 0)))
    d = client.get("/api/usage").json()
    assert [t["day"] for t in d["days"]] == ["2026-12-31", "2027-01-01"] and d["imported"] == 1
    a, b = d["days"]
    assert (a["count"], a["words"], a["audio"], a["timed"], a["polished"]) == (2, 4, 90, 2, 1)
    assert a["wait"] == 20335 + 335 and a["steps"]["recognize"] == 20300 and a["tokens"] == {"recognize": [7, 1]}
    assert [(x["title"], x["step"]) for x in a["slow"]] == [("eins zwei drei", "recognize"), ("Kurz", "recognize")]
    assert (b["count"], b["timed"], b["audio"], b["spoken"]) == (2, 1, 3605, 0)  # Gespräche zählen beim Umfang, nicht bei den Zeiten
    anmelden(client, "Lars")
    assert client.get("/api/usage").json()["days"] == [] and client.get("/api/usage/all").status_code == 403
    client.post("/api/recordings", json=eintrag("fünf sechs", audio=10, at="2026-12-31T12:00:00Z", title="Privat", file="privat.opus"))
    store.admin_setzen("Lars", True)
    r = client.get("/api/usage/all")
    alle = r.json()
    assert alle["imported"] == 1 and [t["count"] for t in alle["days"]] == [3, 2] and alle["days"][0]["words"] == 6
    assert alle["days"][0]["people"] == {"Sven": {"count": 2, "words": 4, "audio": 90}, "Lars": {"count": 1, "words": 2, "audio": 10}}
    assert alle["days"][0]["timed"] == 3 and alle["days"][0]["spoken"] == 90  # eine Datei ist kein Diktat
    assert [x["title"] for x in alle["days"][0]["slow"]] == ["Sven", "Sven", "Lars"] and not any(x in r.text for x in ("rivat", "Kurz", "eins zwei"))
    assert [t["count"] for t in client.get("/api/usage").json()["days"]] == [1]
