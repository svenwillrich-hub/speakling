"""Zentraler Verlauf in SQLite: Text und Zeiten, nie Audio."""
import json
import sqlite3
from contextlib import contextmanager
from datetime import datetime, timezone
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
CREATE INDEX IF NOT EXISTS recordings_person ON recordings (person, id);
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
        if "file" not in {r["name"] for r in db.execute("PRAGMA table_info(recordings)")}:
            db.execute("ALTER TABLE recordings ADD COLUMN file TEXT")


def schreibweise(name: str) -> str:
    """„sven“ und „Sven“ sind dieselbe Person: Es gilt die zuerst gespeicherte Schreibweise."""
    with _db() as db:
        r = db.execute("SELECT person FROM recordings WHERE person = ? ORDER BY id LIMIT 1", (name,)).fetchone()
    return r["person"] if r else name


def speichern(person: str, e: dict) -> int:
    at = e.get("at") or datetime.now(timezone.utc).isoformat(timespec="seconds")
    with _db() as db:
        return db.execute(
            "INSERT INTO recordings (person, at, text, audio, parts, bytes, times, file) VALUES (?,?,?,?,?,?,?,?)",
            (person, at, e["text"], e["audio"], e["parts"], e["bytes"], json.dumps(e["times"]), e.get("file")),
        ).lastrowid


def _dauer(times: dict) -> float:
    return sum(v for k, v in times.items() if k != "record")


def liste(person: str | None, limit: int) -> dict:
    with _db() as db:
        wo, werte = ("WHERE person = ?", [person]) if person else ("", [])
        zeilen = db.execute(f"SELECT * FROM recordings {wo} ORDER BY at DESC, id DESC LIMIT ?", [*werte, limit]).fetchall()
        personen = {}
        for r in db.execute("SELECT person, times FROM recordings ORDER BY id"):
            p = personen.setdefault(r["person"].casefold(), {"name": r["person"], "count": 0, "ms": 0.0})
            p["count"] += 1
            p["ms"] += _dauer(json.loads(r["times"]))
    return {
        "people": sorted(personen.values(), key=lambda p: p["name"].casefold()),
        "items": [{**dict(r), "times": json.loads(r["times"])} for r in zeilen],
    }


def loeschen(person: str, nummer: int | None = None) -> int:
    """Löscht nur eigene Aufnahmen, eine oder alle."""
    with _db() as db:
        if nummer is None:
            return db.execute("DELETE FROM recordings WHERE person = ?", (person,)).rowcount
        return db.execute("DELETE FROM recordings WHERE person = ? AND id = ?", (person, nummer)).rowcount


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
