"""Verlauf in SQLite, je Person: Text, Zeiten, Zusammenfassungen und eigene Notizen mit Bildern, nie Audio."""
import itertools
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
CREATE TABLE IF NOT EXISTS people (name TEXT PRIMARY KEY COLLATE NOCASE, password TEXT NOT NULL, mcp TEXT UNIQUE, at TEXT NOT NULL, given TEXT, admin INTEGER NOT NULL DEFAULT 0);
CREATE TABLE IF NOT EXISTS terms (person TEXT NOT NULL COLLATE NOCASE, word TEXT NOT NULL, wrong TEXT NOT NULL, PRIMARY KEY (person, word));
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


_start, _zaehler, _stand = secrets.token_hex(4), itertools.count(1), 0


def stand() -> str:
    """Ändert sich mit jedem Schreiben. So lädt die Website den Verlauf nur neu, wenn es etwas Neues gibt: Gespräche sind lang."""
    return f"{_start}-{_stand}"


@contextmanager
def _db():
    global _stand
    db = sqlite3.connect(Path(config.DATA_DIR) / "speakling.db", timeout=10)
    db.row_factory = sqlite3.Row
    try:
        with db:
            yield db
        if db.total_changes:
            _stand = next(_zaehler)
    finally:
        db.close()


def anlegen():
    Path(config.DATA_DIR).mkdir(parents=True, exist_ok=True)
    with _db() as db:
        db.execute("PRAGMA journal_mode=WAL")
        db.executescript(SCHEMA)
        da = {r["name"] for r in db.execute("PRAGMA table_info(recordings)")}
        for spalte in ("file", "kind", "client", "raw", "title", "tokens", "lines", "summary"):  # später dazugekommen
            if spalte not in da:
                db.execute(f"ALTER TABLE recordings ADD COLUMN {spalte} TEXT")
        da = {r["name"] for r in db.execute("PRAGMA table_info(people)")}
        for spalte, art in (("given", "TEXT"), ("admin", "INTEGER NOT NULL DEFAULT 0")):  # später dazugekommen
            if spalte not in da:
                db.execute(f"ALTER TABLE people ADD COLUMN {spalte} {art}")
        # Früher gab es ein gemeinsames Wörterbuch: Alle, die schon aufgenommen haben, bekommen ihre eigene Kopie
        if db.execute("SELECT 1 FROM sqlite_master WHERE name = 'words'").fetchone() and db.execute("SELECT 1 FROM recordings").fetchone():
            db.execute("INSERT OR IGNORE INTO terms SELECT p.person, w.word, '[]' FROM words w, (SELECT DISTINCT person FROM recordings) p")
            db.execute("DROP TABLE words")


# --- Konten: Passwort und Schlüssel für KI-Assistenten, beides nur als Abdruck ---

def konto(name: str) -> dict | None:
    """given: das vom Administrator vergebene Passwort, verschlossen (auth.verschliessen). Leer, sobald es jemand selbst geändert hat."""
    with _db() as db:
        r = db.execute("SELECT name, password, given, admin FROM people WHERE name = ?", (name,)).fetchone()
    return dict(r) if r else None


def passwort(name: str) -> str | None:
    return (konto(name) or {}).get("password")


def passwort_setzen(name: str, neu: str, bisher: str) -> bool:
    """Das eigene ändern. Falsch, wenn es inzwischen jemand anders geändert hat."""
    with _db() as db:
        return db.execute("UPDATE people SET password = ?, given = NULL WHERE name = ? AND password = ?", (neu, name, bisher)).rowcount == 1


def erste_person(name: str, passwort: str) -> bool:
    """Auf einem neuen Server wird Administrator, wer sich zuerst anmeldet. Falsch, sobald es ein Konto gibt."""
    with _db() as db:
        return db.execute("INSERT INTO people (name, password, at, admin) SELECT ?,?,?,1 WHERE NOT EXISTS (SELECT 1 FROM people)", (name, passwort, _jetzt())).rowcount == 1


# --- Nutzerverwaltung: Administratoren sehen Namen und Zahlen, keine Texte ---

def personen() -> list[dict]:
    """Alle mit Konto oder Aufnahmen. access: kann sich anmelden, given: noch mit dem vergebenen Passwort."""
    with _db() as db:
        alle = {r["name"].casefold(): {"name": r["name"], "access": True, "given": bool(r["given"]), "admin": bool(r["admin"]), "count": 0, "last": None} for r in db.execute("SELECT * FROM people")}
        for r in db.execute("SELECT person, COUNT(*) AS zahl, MAX(at) AS zuletzt FROM recordings GROUP BY person"):
            p = alle.setdefault(r["person"].casefold(), {"name": r["person"], "access": False, "given": False, "admin": False})
            p |= {"count": r["zahl"], "last": r["zuletzt"]}
    return sorted(alle.values(), key=lambda p: p["name"].casefold())


def _bekannt(db, name: str) -> bool:
    return bool(db.execute("SELECT 1 FROM people WHERE name = ?1 UNION ALL SELECT 1 FROM recordings WHERE person = ?1", (name,)).fetchone())


def person_anlegen(name: str, passwort: str, verschlossen: str) -> bool:
    """Falsch, wenn es den Namen schon gibt, auch ohne Konto: Sonst käme jemand aus Versehen an fremde Aufnahmen."""
    with _db() as db:
        db.execute("BEGIN IMMEDIATE")
        if _bekannt(db, name):
            return False
        db.execute("INSERT INTO people (name, password, at, given) VALUES (?,?,?,?)", (name, passwort, _jetzt(), verschlossen))
    return True


def passwort_vergeben(name: str, passwort: str, verschlossen: str) -> bool:
    """Ersetzt das Passwort, auch wenn es bisher keins gab. Falsch, wenn es niemanden mit dem Namen gibt."""
    with _db() as db:
        db.execute("BEGIN IMMEDIATE")
        if not _bekannt(db, name):
            return False
        db.execute("INSERT INTO people (name, password, at, given) VALUES (?,?,?,?) ON CONFLICT (name) DO UPDATE SET password = excluded.password, given = excluded.given", (name, passwort, _jetzt(), verschlossen))
    return True


def admin_setzen(name: str, an: bool) -> bool:
    with _db() as db:
        return db.execute("UPDATE people SET admin = ? WHERE name = ?", (an, name)).rowcount == 1


def person_loeschen(name: str) -> bool:
    """Das Konto mit allem, was dazugehört. Falsch, wenn es niemanden mit dem Namen gibt oder es ein Administrator ist."""
    with _db() as db:
        db.execute("BEGIN IMMEDIATE")
        if db.execute("SELECT 1 FROM people WHERE name = ? AND admin", (name,)).fetchone():
            return False
        db.execute("DELETE FROM notes WHERE recording IN (SELECT id FROM recordings WHERE person = ?)", (name,))
        weg = db.execute("DELETE FROM recordings WHERE person = ?", (name,)).rowcount
        weg += db.execute("DELETE FROM people WHERE name = ?", (name,)).rowcount
        db.execute("DELETE FROM terms WHERE person = ?", (name,))
        # Notizen in fremden Aufnahmen aus der Zeit des gemeinsamen Verlaufs bleiben, samt ihren Bildern
        db.execute("DELETE FROM images WHERE person = ? AND NOT EXISTS (SELECT 1 FROM notes WHERE instr(notes.blocks, images.id))", (name,))
    return weg > 0


def mcp_setzen(name: str, abdruck: str | None):
    with _db() as db:
        db.execute("UPDATE people SET mcp = ? WHERE name = ?", (abdruck, name))


def mcp_an(name: str) -> bool:
    with _db() as db:
        return bool(db.execute("SELECT 1 FROM people WHERE name = ? AND mcp IS NOT NULL", (name,)).fetchone())


def mcp_person(abdruck: str) -> str | None:
    with _db() as db:
        r = db.execute("SELECT name FROM people WHERE mcp = ?", (abdruck,)).fetchone()
    return r and r["name"]


def schreibweise(name: str) -> str:
    """„sven“ und „Sven“ sind dieselbe Person: Es gilt die zuerst gespeicherte Schreibweise."""
    with _db() as db:
        r = db.execute("SELECT name FROM people WHERE name = ?", (name,)).fetchone() or db.execute("SELECT person FROM recordings WHERE person = ? ORDER BY id LIMIT 1", (name,)).fetchone()
    return r[0] if r else name


def _jetzt() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="seconds")


def _zeilen(e: dict) -> str | None:
    return json.dumps(e["lines"], ensure_ascii=False) if e.get("lines") else None


def _fassung(f: dict | None) -> str | None:
    return json.dumps(f, ensure_ascii=False) if f else None


def speichern(person: str, e: dict) -> int:
    at, nummer = e.get("at") or _jetzt(), e.get("restore")
    with _db() as db:
        if nummer:  # Zurückgeholt: Mit der alten Nummer sind auch die Notizen wieder da. Nur, wenn sie früher vergeben und jetzt frei ist
            frueher = db.execute("SELECT seq FROM sqlite_sequence WHERE name = 'recordings'").fetchone()
            if not frueher or nummer > frueher["seq"] or db.execute("SELECT 1 FROM recordings WHERE id = ?", (nummer,)).fetchone():
                nummer = None
        return db.execute(
            "INSERT INTO recordings (id, person, at, text, audio, parts, bytes, times, file, kind, client, raw, title, tokens, lines, summary) VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)",
            (nummer, person, at, e["text"], e["audio"], e["parts"], e["bytes"], json.dumps(e["times"]), e.get("file"), e.get("kind"), e.get("client"), e.get("raw"), e.get("title"), json.dumps(e.get("tokens") or {}), _zeilen(e), _fassung(e.get("summary"))),
        ).lastrowid


def uebernommen(person: str, at: str) -> int | None:
    """Nummer eines Gesprächs, das mit genau dieser Zeit schon da ist."""
    with _db() as db:
        r = db.execute("SELECT id FROM recordings WHERE person = ? AND at = ? AND kind = 'notes'", (person, at)).fetchone()
        return r and r["id"]


def aendern(person: str, nummer: int, e: dict) -> int:
    """Schreibt eine laufende Notiz fort, nur die eigene."""
    with _db() as db:
        return db.execute(
            "UPDATE recordings SET text=?, audio=?, parts=?, bytes=?, times=?, tokens=?, lines=? WHERE person = ? AND id = ?",
            (e["text"], e["audio"], e["parts"], e["bytes"], json.dumps(e["times"]), json.dumps(e.get("tokens") or {}), _zeilen(e), person, nummer),
        ).rowcount


def woerter(person: str) -> list[dict]:
    """Eigenes Wörterbuch: so schreiben (word), und was die Spracherkennung stattdessen gern hört (wrong)."""
    with _db() as db:
        return [{"word": r["word"], "wrong": json.loads(r["wrong"])} for r in db.execute("SELECT word, wrong FROM terms WHERE person = ? ORDER BY word COLLATE NOCASE", (person,))]


def woerter_setzen(person: str, liste: list[dict]):
    with _db() as db:
        db.execute("DELETE FROM terms WHERE person = ?", (person,))
        db.executemany("INSERT INTO terms VALUES (?,?,?)", [(person, w["word"], json.dumps(w["wrong"], ensure_ascii=False)) for w in liste])


def wort_merken(person: str, wort: str, hoechstens: int) -> bool:
    """Nimmt ein Wort auf. Falsch, wenn das Wörterbuch voll ist."""
    with _db() as db:
        db.execute("BEGIN IMMEDIATE")
        da = [r["word"] for r in db.execute("SELECT word FROM terms WHERE person = ?", (person,))]
        if wort in da:
            return True
        if len(da) >= hoechstens:
            return False
        db.execute("INSERT INTO terms VALUES (?,?,'[]')", (person, wort))
    return True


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


def zusammenfassung(nummer: int, fassung: dict, ein: int, aus: int):
    with _db() as db:
        db.execute("BEGIN IMMEDIATE")
        if r := db.execute("SELECT tokens FROM recordings WHERE id = ?", (nummer,)).fetchone():
            tokens = json.loads(r["tokens"] or "{}")
            for art, zahl in (("sum_in", ein), ("sum_out", aus)):
                tokens[art] = (tokens.get(art) or 0) + zahl
            db.execute("UPDATE recordings SET summary = ?, tokens = ? WHERE id = ?", (_fassung(fassung), json.dumps(tokens), nummer))


def eine(person: str, nummer: int) -> dict | None:
    with _db() as db:
        r = db.execute("SELECT * FROM recordings WHERE person = ? AND id = ?", (person, nummer)).fetchone()
    return _lesbar(r) if r else None


def _lesbar(r: sqlite3.Row) -> dict:
    return {**dict(r), "times": json.loads(r["times"]), "tokens": json.loads(r["tokens"] or "{}"), "lines": json.loads(r["lines"] or "null"), "summary": json.loads(r["summary"] or "null")}


def ohne_namen() -> list[tuple[int, str]]:
    """Geglättete Aufnahmen ohne Namen. Nur deren Text war schon beim Anbieter."""
    with _db() as db:
        return [(r["id"], r["text"]) for r in db.execute("SELECT id, text FROM recordings WHERE title IS NULL AND raw IS NOT NULL ORDER BY id DESC LIMIT 200")]


TOKENS = ("recognize", "polish_in", "polish_out", "name_in", "name_out", "sum_in", "sum_out")
SCHRITTE = ("upload", "decode", "recognize", "polish", "output")  # was nach dem Stopp passiert


def liste(person: str, limit: int, suche: str = "") -> dict:
    """Eigene Aufnahmen, neueste zuerst, und Summen über alle."""
    with _db() as db:
        notiert = {r["recording"]: r["blocks"] for r in db.execute("SELECT recording, blocks FROM notes WHERE recording IN (SELECT id FROM recordings WHERE person = ?)", (person,))}
        if woerter := suche.casefold().split():
            items, gefunden = [], 0
            for r in db.execute("SELECT * FROM recordings WHERE person = ? ORDER BY at DESC, id DESC", (person,)):
                e = _lesbar(r)
                if passt(e, woerter, _notiztext(notiert.get(r["id"]))):
                    gefunden += 1
                    if len(items) < limit:
                        items.append({**e, "hit": ausschnitt(e, woerter)})
        else:
            items = [_lesbar(r) for r in db.execute("SELECT * FROM recordings WHERE person = ? ORDER BY at DESC, id DESC LIMIT ?", (person, limit))]
        s = {"count": 0, "timed": 0, "polished": 0, "audio": 0.0, "wait": 0.0, "ahead": 0.0, "steps": dict.fromkeys(SCHRITTE, 0.0), "tokens": {}}
        for r in db.execute("SELECT audio, times, kind, tokens FROM recordings WHERE person = ? ORDER BY id", (person,)):
            s["count"] += 1
            for art, zahl in json.loads(r["tokens"] or "{}").items():
                if zahl is not None:  # Summe und Zahl der Aufnahmen, bei denen gezählt wurde
                    summe, anzahl = s["tokens"].get(art, (0, 0))
                    s["tokens"][art] = (summe + zahl, anzahl + 1)
            if r["kind"] != "notes":  # stundenlange Notizen verzerren den Schnitt
                s["timed"] += 1
                times = json.loads(r["times"])
                s["audio"] += r["audio"]
                s["ahead"] += times.get("ahead") or 0
                s["wait"] += max(0, sum(times.get(x) or 0 for x in SCHRITTE) - (times.get("ahead") or 0))
                s["polished"] += times.get("polish") is not None  # sonst war es aus
                for x in SCHRITTE:
                    s["steps"][x] += times.get(x) or 0
    return {"sum": s, "found": gefunden if woerter else s["count"], "items": [{**e, "noted": e["id"] in notiert} for e in items]}


def _notiztext(bloecke: str | None) -> str:
    return " ".join(b.get("text") or "" for b in json.loads(bloecke)) if bloecke else ""


def fassung_text(f: dict | None) -> str:
    """Zusammenfassung als schlichter Text."""
    if not f:
        return ""
    teile = [f.get("text") or ""]
    for titel, art in (("Entscheidungen", "decisions"), ("Nächste Schritte", "steps")):
        if f.get(art):
            teile.append(f"{titel}\n" + "\n".join(f"- {x}" for x in f[art]))
    return "\n\n".join(t for t in teile if t)


def passt(e: dict, woerter: list[str], notizen: str = "") -> bool:
    """Alle Wörter kommen vor: im Text, Original, Namen, in der Zusammenfassung, bei den Sprechern oder in den Notizen."""
    alles = " ".join([e["text"], e["raw"] or "", e["title"] or "", e["file"] or "", fassung_text(e["summary"]), *{z["who"] for z in e["lines"] or []}, notizen]).casefold()
    return all(w in alles for w in woerter)


def ausschnitt(e: dict, woerter: list[str]) -> str | None:
    """Der Text um den ersten Treffer. None, wenn das Gesuchte nur im Namen oder in den Notizen steht."""
    for text in (e["text"], fassung_text(e["summary"]).replace("\n- ", " · "), e["raw"] or ""):
        glatt = " ".join(text.split())
        klein = glatt.casefold() if len(glatt.casefold()) == len(glatt) else glatt.lower()  # „ß“ würde sonst die Stellen verschieben
        if (stelle := min((i for w in woerter if (i := klein.find(w)) >= 0), default=-1)) >= 0:
            ab = glatt.rfind(" ", 0, max(0, stelle - 40)) + 1
            return ("… " if ab else "") + glatt[ab : stelle + 120].strip()
    return None


def zeiten(person: str):
    """Alle eigenen Aufnahmen, älteste zuerst, zum Auswerten."""
    with _db() as db:
        for r in db.execute("SELECT * FROM recordings WHERE person = ? ORDER BY at, id", (person,)):
            yield {**_lesbar(r), "words": len(r["text"].split())}


def zeiten_aller():
    """Nur für die Zahlen der Administratoren: ohne Texte, Titel und Dateinamen, damit keine nach außen gelangen."""
    with _db() as db:
        for r in db.execute("SELECT person, at, text, audio, times, tokens, kind, file IS NOT NULL AS datei FROM recordings ORDER BY at, id"):
            yield {"person": r["person"], "at": r["at"], "audio": r["audio"], "kind": r["kind"], "file": "Datei" if r["datei"] else None, "title": None, "text": "",
                   "times": json.loads(r["times"]), "tokens": json.loads(r["tokens"] or "{}"), "words": len(r["text"].split())}


def loeschen(person: str, nummer: int | None = None) -> int:
    """Löscht nur eigene Aufnahmen, eine oder alle."""
    with _db() as db:
        if nummer is None:
            db.execute("DELETE FROM notes WHERE recording IN (SELECT id FROM recordings WHERE person = ?)", (person,))
            return db.execute("DELETE FROM recordings WHERE person = ?", (person,)).rowcount
        # Notizen bleiben bis zum nächsten Aufräumen, denn die Aufnahme lässt sich kurz zurückholen
        return db.execute("DELETE FROM recordings WHERE person = ? AND id = ?", (person, nummer)).rowcount


# --- Notizen zu einer eigenen Aufnahme: Text und Bilder der Reihe nach ---
# Als der Verlauf noch gemeinsam war, konnten auch andere dazu schreiben. Ihre Notizen bleiben sichtbar.

def notiz(person: str, nummer: int) -> dict | None:
    with _db() as db:
        if not db.execute("SELECT 1 FROM recordings WHERE person = ? AND id = ?", (person, nummer)).fetchone():
            return None
        alle = [{"person": r["person"], "blocks": json.loads(r["blocks"]), "at": r["at"]} for r in db.execute("SELECT * FROM notes WHERE recording = ? ORDER BY person", (nummer,))]
    eigene = next((n for n in alle if n["person"].casefold() == person.casefold()), None)
    return {"blocks": eigene["blocks"] if eigene else [], "at": eigene and eigene["at"], "others": [n for n in alle if n is not eigene]}


def notiz_setzen(person: str, nummer: int, bloecke: list[dict]) -> str | None:
    """Zeitpunkt des Speicherns, None wenn es die Aufnahme nicht gibt. Eine leere Notiz verschwindet."""
    with _db() as db:
        db.execute("BEGIN IMMEDIATE")
        if not db.execute("SELECT 1 FROM recordings WHERE person = ? AND id = ?", (person, nummer)).fetchone():
            return None
        da = {r["id"] for r in db.execute("SELECT id FROM images")}
        bloecke = [b for b in bloecke if b.get("text") or b.get("image") in da]
        at = _jetzt()
        if any(b.get("image") or b["text"].strip() for b in bloecke):
            db.execute("INSERT OR REPLACE INTO notes VALUES (?,?,?,?)", (nummer, person, json.dumps(bloecke, ensure_ascii=False), at))
        else:
            db.execute("DELETE FROM notes WHERE recording = ? AND person = ?", (nummer, person))
        return at


def notizen(person: str) -> dict[int, list[dict]]:
    """Notizen zu den eigenen Aufnahmen als Text, je Aufnahme. Bilder stehen als [image:<Nummer>] an ihrer Stelle."""
    alle: dict[int, list[dict]] = {}
    with _db() as db:
        for r in db.execute("SELECT * FROM notes WHERE recording IN (SELECT id FROM recordings WHERE person = ?) ORDER BY recording, person", (person,)):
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


def bild(person: str, nummer: str) -> tuple[str, bytes] | None:
    """Eigene Bilder und solche in Notizen zu eigenen Aufnahmen."""
    with _db() as db:
        r = db.execute("""SELECT type, data FROM images WHERE id = ?1 AND (person = ?2 OR EXISTS
            (SELECT 1 FROM notes n JOIN recordings a ON a.id = n.recording WHERE a.person = ?2 AND instr(n.blocks, ?1)))""", (nummer, person)).fetchone()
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
