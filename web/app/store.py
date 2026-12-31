"""Zentraler Verlauf in SQLite: Text, Zeiten und eigene Notizen mit Bildern, nie Audio."""
import json
import secrets
import sqlite3
from contextlib import contextmanager
from datetime import datetime, timedelta, timezone
from pathlib import Path

from . import config

SCHEMA = """
CREATE TABLE IF NOT EXISTS recordings (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  person TEXT NOT NULL COLLATE NOCASE,
  at TEXT NOT NULL,
  text TEXT NOT NULL,
  audio REAL NOT NULL,
  parts INTEGER NOT NULL,
  bytes INTEGER NOT NULL,
  times TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS words (word TEXT PRIMARY KEY);
CREATE INDEX IF NOT EXISTS recordings_person ON recordings (person, id);
CREATE TABLE IF NOT EXISTS notes (
  recording INTEGER NOT NULL,
  person TEXT NOT NULL COLLATE NOCASE,
  blocks TEXT NOT NULL,
  at TEXT NOT NULL,
  PRIMARY KEY (recording, person)
);
CREATE TABLE IF NOT EXISTS images (id TEXT PRIMARY KEY, person TEXT NOT NULL COLLATE NOCASE, type TEXT NOT NULL, data BLOB NOT NULL, at TEXT NOT NULL);
"""


@contextmanager
def _db():
    db = sqlite3.connect(Path(config.DATA_DIR) / "speakling.db", timeout=10)
    db.row_factory = sqlite3.Row
    try:
        with db:
            yield db
    finally:
        db.close()


def anlegen():
    Path(config.DATA_DIR).mkdir(parents=True, exist_ok=True)
    with _db() as db:
        db.execute("PRAGMA journal_mode=WAL")
        db.executescript(SCHEMA)
        da = {r["name"] for r in db.execute("PRAGMA table_info(recordings)")}
        for spalte in ("file", "kind", "client", "raw", "title", "tokens", "lines"):  # später dazugekommen
            if spalte not in da:
                db.execute(f"ALTER TABLE recordings ADD COLUMN {spalte} TEXT")


def schreibweise(name: str) -> str:
    """„sven“ und „Sven“ sind dieselbe Person: Es gilt die zuerst gespeicherte Schreibweise."""
    with _db() as db:
        r = db.execute("SELECT person FROM recordings WHERE person = ? ORDER BY id LIMIT 1", (name,)).fetchone()
    return r["person"] if r else name


def _jetzt() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="seconds")


def _zeilen(e: dict) -> str | None:
    return json.dumps(e["lines"], ensure_ascii=False) if e.get("lines") else None


def speichern(person: str, e: dict) -> int:
    at, nummer = e.get("at") or _jetzt(), e.get("restore")
    with _db() as db:
        if nummer:  # Zurückgeholt: Mit der alten Nummer sind auch die Notizen wieder da. Nur, wenn sie früher vergeben und jetzt frei ist
            frueher = db.execute("SELECT seq FROM sqlite_sequence WHERE name = 'recordings'").fetchone()
            if not frueher or nummer > frueher["seq"] or db.execute("SELECT 1 FROM recordings WHERE id = ?", (nummer,)).fetchone():
                nummer = None
        return db.execute(
            "INSERT INTO recordings (id, person, at, text, audio, parts, bytes, times, file, kind, client, raw, title, tokens, lines) VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)",
            (nummer, person, at, e["text"], e["audio"], e["parts"], e["bytes"], json.dumps(e["times"]), e.get("file"), e.get("kind"), e.get("client"), e.get("raw"), e.get("title"), json.dumps(e.get("tokens") or {}), _zeilen(e)),
        ).lastrowid


def aendern(person: str, nummer: int, e: dict) -> int:
    """Schreibt eine laufende Notiz fort, nur die eigene."""
    with _db() as db:
        return db.execute(
            "UPDATE recordings SET text=?, audio=?, parts=?, bytes=?, times=?, tokens=?, lines=? WHERE person = ? AND id = ?",
            (e["text"], e["audio"], e["parts"], e["bytes"], json.dumps(e["times"]), json.dumps(e.get("tokens") or {}), _zeilen(e), person, nummer),
        ).rowcount


def woerter() -> list[str]:
    """Gemeinsames Wörterbuch: Namen und Begriffe, die das Glätten richtig schreiben soll."""
    with _db() as db:
        return [r["word"] for r in db.execute("SELECT word FROM words ORDER BY word COLLATE NOCASE")]


def woerter_setzen(liste: list[str]):
    with _db() as db:
        db.execute("DELETE FROM words")
        db.executemany("INSERT INTO words VALUES (?)", [(w,) for w in liste])


def benennen(nummer: int, name: str, ein: int, aus: int):
    with _db() as db:
        r = db.execute("SELECT tokens FROM recordings WHERE id = ?", (nummer,)).fetchone()
        if r:
            tokens = {**json.loads(r["tokens"] or "{}"), "name_in": ein, "name_out": aus}
            db.execute("UPDATE recordings SET title = ?, tokens = ? WHERE id = ?", (name, json.dumps(tokens), nummer))


def umbenennen(person: str, nummer: int, zeile: int, name: str) -> bool:
    """Alle Zeilen derselben Stimme bekommen den Namen, nur in eigenen Aufnahmen."""
    with _db() as db:
        db.execute("BEGIN IMMEDIATE")
        r = db.execute("SELECT lines FROM recordings WHERE person = ? AND id = ?", (person, nummer)).fetchone()
        zeilen = json.loads(r["lines"] or "[]") if r else []
        if zeile >= len(zeilen):
            return False
        wer = zeilen[zeile]["who"]
        for z in zeilen:
            if z["who"] == wer:
                z["who"] = name
        db.execute("UPDATE recordings SET lines = ? WHERE id = ?", (json.dumps(zeilen, ensure_ascii=False), nummer))
    return True


def vermuten(nummer: int, namen: dict[str, str], ein: int, aus: int):
    """Trägt vermutete Namen mit Fragezeichen ein. Was inzwischen von Hand benannt wurde, bleibt."""
    with _db() as db:
        db.execute("BEGIN IMMEDIATE")
        r = db.execute("SELECT lines, tokens FROM recordings WHERE id = ?", (nummer,)).fetchone()
        if not r:
            return
        zeilen, tokens = json.loads(r["lines"] or "[]"), json.loads(r["tokens"] or "{}")
        for z in zeilen:
            if z["who"] in namen:
                z["who"] = namen[z["who"]] + "?"
        for art, zahl in (("name_in", ein), ("name_out", aus)):
            tokens[art] = (tokens.get(art) or 0) + zahl
        db.execute("UPDATE recordings SET lines = ?, tokens = ? WHERE id = ?", (json.dumps(zeilen, ensure_ascii=False) if zeilen else None, json.dumps(tokens), nummer))


def ohne_namen() -> list[tuple[int, str]]:
    """Geglättete Aufnahmen ohne Namen. Nur deren Text war schon beim Anbieter."""
    with _db() as db:
        return [(r["id"], r["text"]) for r in db.execute("SELECT id, text FROM recordings WHERE title IS NULL AND raw IS NOT NULL ORDER BY id DESC LIMIT 200")]


TOKENS = ("recognize", "polish_in", "polish_out", "name_in", "name_out")
SCHRITTE = ("upload", "decode", "recognize", "polish", "output")  # was nach dem Stopp passiert


def liste(person: str | None, limit: int) -> dict:
    with _db() as db:
        wo, werte = ("WHERE person = ?", [person]) if person else ("", [])
        zeilen = db.execute(f"SELECT * FROM recordings {wo} ORDER BY at DESC, id DESC LIMIT ?", [*werte, limit]).fetchall()
        notiert = {r["recording"] for r in db.execute("SELECT recording FROM notes")}
        personen = {}
        for r in db.execute("SELECT person, times, kind, tokens FROM recordings ORDER BY id"):
            p = personen.setdefault(r["person"].casefold(), {"name": r["person"], "count": 0, "timed": 0, "polished": 0, "ahead": 0.0, "steps": dict.fromkeys(SCHRITTE, 0.0), "tokens": {}})
            p["count"] += 1
            for art, zahl in json.loads(r["tokens"] or "{}").items():
                if zahl is not None:  # Summe und Zahl der Aufnahmen, bei denen gezählt wurde
                    summe, anzahl = p["tokens"].get(art, (0, 0))
                    p["tokens"][art] = (summe + zahl, anzahl + 1)
            if r["kind"] != "notes":  # stundenlange Notizen verzerren den Schnitt
                p["timed"] += 1
                times = json.loads(r["times"])
                p["ahead"] += times.get("ahead") or 0
                p["polished"] += times.get("polish") is not None  # sonst war es aus
                for s in SCHRITTE:
                    p["steps"][s] += times.get(s) or 0
    return {
        "people": sorted(personen.values(), key=lambda p: p["name"].casefold()),
        "items": [{**dict(r), "times": json.loads(r["times"]), "tokens": json.loads(r["tokens"] or "{}"), "lines": json.loads(r["lines"] or "null"), "noted": r["id"] in notiert} for r in zeilen],
    }


def zeiten(person: str | None):
    """Alle Zeiten ohne Text, zum Auswerten."""
    with _db() as db:
        wo, werte = ("WHERE person = ?", [person]) if person else ("", [])
        for r in db.execute(f"SELECT * FROM recordings {wo} ORDER BY at, id", werte):
            yield {**dict(r), "words": len(r["text"].split()), "times": json.loads(r["times"]), "tokens": json.loads(r["tokens"] or "{}")}


def loeschen(person: str, nummer: int | None = None) -> int:
    """Löscht nur eigene Aufnahmen, eine oder alle."""
    with _db() as db:
        if nummer is None:
            db.execute("DELETE FROM notes WHERE recording IN (SELECT id FROM recordings WHERE person = ?)", (person,))
            return db.execute("DELETE FROM recordings WHERE person = ?", (person,)).rowcount
        # Notizen bleiben bis zum nächsten Aufräumen, denn die Aufnahme lässt sich kurz zurückholen
        return db.execute("DELETE FROM recordings WHERE person = ? AND id = ?", (person, nummer)).rowcount


# --- Notizen zu einer Aufnahme: Text und Bilder der Reihe nach, je Person. Lesen dürfen alle, ändern nur die eigene ---

def notiz(person: str, nummer: int) -> dict:
    with _db() as db:
        alle = [{"person": r["person"], "blocks": json.loads(r["blocks"]), "at": r["at"]} for r in db.execute("SELECT * FROM notes WHERE recording = ? ORDER BY person", (nummer,))]
    eigene = next((n for n in alle if n["person"].casefold() == person.casefold()), None)
    return {"blocks": eigene["blocks"] if eigene else [], "at": eigene and eigene["at"], "others": [n for n in alle if n is not eigene]}


def notiz_setzen(person: str, nummer: int, bloecke: list[dict]) -> str | None:
    """Zeitpunkt des Speicherns, None wenn es die Aufnahme nicht gibt. Eine leere Notiz verschwindet."""
    with _db() as db:
        db.execute("BEGIN IMMEDIATE")
        if not db.execute("SELECT 1 FROM recordings WHERE id = ?", (nummer,)).fetchone():
            return None
        da = {r["id"] for r in db.execute("SELECT id FROM images")}
        bloecke = [b for b in bloecke if b.get("text") or b.get("image") in da]
        at = _jetzt()
        if any(b.get("image") or b["text"].strip() for b in bloecke):
            db.execute("INSERT OR REPLACE INTO notes VALUES (?,?,?,?)", (nummer, person, json.dumps(bloecke, ensure_ascii=False), at))
        else:
            db.execute("DELETE FROM notes WHERE recording = ? AND person = ?", (nummer, person))
        return at


def notizen() -> dict[int, list[dict]]:
    """Alle Notizen als Text, je Aufnahme. Bilder stehen als [image:<Nummer>] an ihrer Stelle."""
    alle: dict[int, list[dict]] = {}
    with _db() as db:
        for r in db.execute("SELECT * FROM notes ORDER BY recording, person"):
            bloecke = json.loads(r["blocks"])
            alle.setdefault(r["recording"], []).append({
                "person": r["person"], "at": r["at"], "text": "".join(b.get("text") or f"[image:{b['image']}]" for b in bloecke).strip(),
                "images": [b["image"] for b in bloecke if b.get("image")],
            })
    return alle


def bild_speichern(person: str, art: str, daten: bytes) -> str:
    nummer = secrets.token_hex(16)
    with _db() as db:
        db.execute("INSERT INTO images VALUES (?,?,?,?,?)", (nummer, person, art, daten, _jetzt()))
    return nummer


def bild(nummer: str) -> tuple[str, bytes] | None:
    with _db() as db:
        r = db.execute("SELECT type, data FROM images WHERE id = ?", (nummer,)).fetchone()
    return (r["type"], r["data"]) if r else None


def aufraeumen():
    """Notizen gelöschter Aufnahmen und Bilder, die seit einem Tag in keiner Notiz stehen."""
    gestern = (datetime.now(timezone.utc) - timedelta(days=1)).isoformat(timespec="seconds")
    with _db() as db:
        db.execute("BEGIN IMMEDIATE")
        db.execute("DELETE FROM notes WHERE recording NOT IN (SELECT id FROM recordings)")
        benutzt = {b["image"] for r in db.execute("SELECT blocks FROM notes") for b in json.loads(r["blocks"]) if b.get("image")}
        weg = [(r["id"],) for r in db.execute("SELECT id FROM images WHERE at < ?", (gestern,)) if r["id"] not in benutzt]
        db.executemany("DELETE FROM images WHERE id = ?", weg)


def sichern(behalten: int = 30):
    ordner = Path(config.DATA_DIR) / "backups"
    ordner.mkdir(exist_ok=True)
    ziel = ordner / f"speakling-{datetime.now():%Y-%m-%d}.db"
    neu = ziel.with_suffix(".tmp")
    neu.unlink(missing_ok=True)
    with _db() as db:
        kopie = sqlite3.connect(neu)
        db.backup(kopie)
        kopie.close()
    neu.replace(ziel)
    for alt in sorted(ordner.glob("speakling-*.db"))[:-behalten]:
        alt.unlink()
