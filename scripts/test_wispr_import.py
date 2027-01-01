"""Prüft wispr_import.py mit erfundenen Daten. Aufruf: python3 scripts/test_wispr_import.py"""
import json
import sqlite3
import tempfile
from pathlib import Path

from wispr_import import fassung, lesen

KARTE = {
    "people": {"a": {"name": "Anders Geschrieben", "origin": "self"}, "b": {"name": "Mia", "origin": "platform"}, "c": {"name": "Jan", "origin": "llm"}, "contact-77-88": {"name": "Ida", "origin": "user"}},
    "assignments": {"1": {"mic": "a"}, "2": {"user": None, "dom": "b", "llm": "c"}, "3": {"llm": "c"}, "4": {}},
}
STUECKE = [("00:02", 1, "Guten Morgen."), ("00:05", 1, "Fangen wir an?"), ("00:09", 2, "Ja."), ("01:30", 2, "Noch etwas."), ("61:00", 3, "Hallo."), ("61:05", 4, "Ich auch."), ("61:06", 9, "  ")]
TEXT = "<!-- Merker -->\n### Umzug\n- Der **Termin** steht &amp; passt\n\n### Getroffene Entscheidungen\n- Umzug im Mai\n### Nächste Schritte\n- [ ] <@speaker:2> ruft <@person1:n=Jan%20M%C3%BCller>, <@person2:c=77-88> und <@speaker:4> an\n"

with tempfile.TemporaryDirectory() as ordner:
    ordner = Path(ordner)
    db = sqlite3.connect(ordner / "flow.sqlite")
    db.execute("CREATE TABLE Meetings (id, title, createdAt, recordedMs, notes, summary, speakerMap, isDeleted, isTourDemo)")
    db.execute("CREATE TABLE Dictionary (phrase, replacement, isDeleted, isSnippet)")
    db.executemany("INSERT INTO Meetings VALUES (?,?,?,?,?,?,?,?,?)", [
        ("m1", " Planung ", "2026-10-01 08:00:00.123 +00:00", 3_700_000, "Eigenes", TEXT, json.dumps(KARTE), 0, 0),
        ("m2", None, "2026-10-02 08:00:00.000 +00:00", None, None, None, None, 0, None),
        ("m3", "weg", "2026-10-03 08:00:00.000 +00:00", 1000, None, None, None, 1, 0),
    ])
    db.executemany("INSERT INTO Dictionary VALUES (?,?,?,?)", [("Hostinger", None, 0, 0), ("Haustinger", "Hostinger", 0, 0), ("mfg", "Mit freundlichen Grüßen", 0, 1), ("alt", None, 1, 0)])
    db.commit()
    (ordner / "meetings/m1").mkdir(parents=True)
    (ordner / "meetings/m1/refined.ndjson").write_text("\n".join([json.dumps({"meta": 1})] + [json.dumps({"timestamp": t, "speaker": {"id": s}, "text": x}) for t, s, x in STUECKE]), encoding="utf-8")
    gespraeche, woerter, leer = lesen(ordner, "Lars")

g = gespraeche[0]
assert len(gespraeche) == 1 and leer == 1
assert [(z["at"], z["who"], z["text"]) for z in g["lines"]] == [
    (2, "Lars", "Guten Morgen. Fangen wir an?"), (9, "Mia", "Ja."), (90, "Mia", "Noch etwas."), (3660, "Jan?", "Hallo."), (3665, "Person 1", "Ich auch.")], g["lines"]
assert (g["title"], g["at"], g["audio"], g["eigene"]) == ("Planung", "2026-10-01T08:00:00+00:00", 3700, "Eigenes")
assert g["summary"] == {"text": "Umzug\n- Der Termin steht & passt", "decisions": ["Umzug im Mai"], "steps": ["Mia ruft Jan Müller, Ida und Person 1 an"]}, g["summary"]
assert woerter == [{"word": "Hostinger", "wrong": ["Haustinger"]}]
assert fassung("") is None
print("Alle Tests bestanden.")
