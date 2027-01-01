#!/usr/bin/env python3
"""Übernimmt Besprechungen und Wörterbuch aus Wispr Flow (Mac) in den eigenen Verlauf von Speakling.

    python3 scripts/wispr_import.py --zeigen    nur zählen, nichts übertragen
    python3 scripts/wispr_import.py             fragt nach Adresse, Name und eigenem Passwort und übernimmt alles

Wispr Flow bleibt unverändert: Seine Dateien werden nur gelesen. Mehrmals aufrufen schadet nicht, was schon da ist, kommt nicht doppelt.
Übertragen werden Texte, Zeiten, Namen und vorhandene Zusammenfassungen, kein Ton. Diktate bleiben zurück, sie stehen schon in den Apps.
Braucht nur Python.
"""
import getpass
import html
import json
import os
import re
import sqlite3
import sys
import urllib.error
import urllib.parse
import urllib.request
from datetime import datetime
from pathlib import Path

WISPR = Path.home() / "Library/Application Support/Wispr Flow"
ABSATZ = 700  # so viele Zeichen höchstens, bevor ein neuer Absatz beginnt
PAUSE = 30  # nach so vielen Sekunden beginnt auch bei derselben Person ein neuer
UEBERSCHRIFTEN = {
    "decisions": {"entscheidungen", "getroffene entscheidungen", "decisions", "decisions made"},
    "steps": {"nächste schritte", "next steps", "action items"},
}


def namen(karte: str | None, ich: str) -> dict[int, str]:
    """Wer zu welcher Stimme gehört. Was Wispr nur aus dem Gespräch erraten hat, bekommt wie in Speakling ein Fragezeichen."""
    try:
        karte = json.loads(karte or "{}")
    except ValueError:
        karte = {}
    leute, ergebnis = karte.get("people") or {}, {}
    for stimme, wahl in (karte.get("assignments") or {}).items():
        for art in ("user", "consensus", "mic", "dom", "voices", "llm"):
            person = leute.get(wahl.get(art)) if isinstance(wahl.get(art), str) else None
            if person and (person.get("origin") == "self" or person.get("name")):
                name = ich if person.get("origin") == "self" else " ".join(person["name"].split())[:38]
                ergebnis[int(stimme)] = name + "?" if art == "llm" and name != ich else name
                break
    return ergebnis


def sekunden(zeit: str) -> int:
    summe = 0
    for teil in zeit.split(":"):
        summe = summe * 60 + int(teil)
    return summe


def absaetze(datei: Path, wer: dict[int, str]) -> list[dict]:
    """Macht aus den kurzen Stücken Absätze je Person, wie in Speakling. Unbekannte Stimmen trägt es in wer als „Person 1“ ein."""
    fertig, unbekannt, zuletzt = [], 0, 0
    for zeile in datei.read_text(encoding="utf-8").splitlines():
        try:
            d = json.loads(zeile)
            text, at, stimme = " ".join(d["text"].split()), sekunden(d["timestamp"]), (d.get("speaker") or {}).get("id")
        except (ValueError, KeyError, TypeError, AttributeError):
            continue  # Merker ohne Gesprochenes
        if not text:
            continue
        if stimme not in wer:
            unbekannt += 1
            wer[stimme] = f"Person {unbekannt}"
        name = wer[stimme]
        if fertig and fertig[-1]["who"] == name and at - zuletzt < PAUSE and len(fertig[-1]["text"]) + len(text) < ABSATZ:
            fertig[-1]["text"] += " " + text
        else:
            fertig.append({"at": at, "who": name, "text": text})
        zuletzt = at
    return fertig


def verweis(treffer: re.Match, wer: dict[int, str], karte: str | None) -> str:
    """Wispr nennt Personen in Zusammenfassungen als <@speaker:2>, <@person1:n=Mia%20Muster> oder mit der Nummer eines Kontakts."""
    art, nummer, feld, wert = treffer.groups()
    if feld == "n":
        return urllib.parse.unquote(wert)
    if feld == "c" and wert in (karte or ""):
        return next((p["name"] for k, p in json.loads(karte)["people"].items() if k.endswith(wert) and p.get("name")), "jemand")
    return wer.get(int(nummer), "jemand") if art == "speaker" else "jemand"


def fassung(markdown: str | None, wer: dict[int, str] = {}, karte: str | None = None) -> dict | None:
    """Teilt die Zusammenfassung in Text, Entscheidungen und nächste Schritte."""
    roh = re.sub(r"<!--.*?-->", "", markdown or "", flags=re.S)
    roh = re.sub(r"<@([a-z]+):?(\d+)(?::([a-z])=([^>]*))?>", lambda t: verweis(t, wer, karte), roh)
    teile, ziel = {"text": [], "decisions": [], "steps": []}, "text"
    for zeile in roh.splitlines():
        zeile = re.sub(r"\*\*(.+?)\*\*", r"\1", html.unescape(re.sub(r"</?[a-zA-Z][^>]*>", "", zeile))).rstrip()
        if kopf := re.match(r"#{1,6}\s+(.*)", zeile):
            titel = kopf[1].strip()
            ziel = next((z for z, alle in UEBERSCHRIFTEN.items() if titel.lower().rstrip(":") in alle), "text")
            if ziel == "text":
                teile["text"] += ["", titel]
        elif ziel == "text":
            teile["text"].append(zeile)
        elif punkt := re.sub(r"^\s*(?:[-*•]|\d+\.)\s*(?:\[[ xX]?\]\s*)?", "", zeile).strip():
            teile[ziel].append(punkt[:2000])
    teile["text"] = re.sub(r"\n{3,}", "\n\n", "\n".join(teile["text"])).strip()[:50_000]
    return teile if any(teile.values()) else None


def lesen(ordner: Path, ich: str) -> tuple[list[dict], list[dict], int]:
    """Besprechungen und Wörter, dazu die Zahl der Besprechungen ohne Mitschrift."""
    db = sqlite3.connect(f"{(ordner / 'flow.sqlite').as_uri()}?mode=ro", uri=True)
    db.row_factory = sqlite3.Row
    gespraeche, leer = [], 0
    for m in db.execute("SELECT id, title, createdAt, recordedMs, notes, summary, speakerMap FROM Meetings WHERE NOT coalesce(isDeleted, 0) AND NOT coalesce(isTourDemo, 0) ORDER BY createdAt"):
        datei = ordner / "meetings" / m["id"] / "refined.ndjson"
        wer = namen(m["speakerMap"], ich)
        zeilen = absaetze(datei, wer) if datei.exists() else []
        if not zeilen:
            leer += 1
            continue
        gespraeche.append({
            "kind": "notes", "lines": zeilen, "text": "\n".join(z["text"] for z in zeilen), "title": " ".join((m["title"] or "").split())[:200] or None,
            "at": datetime.fromisoformat(m["createdAt"].replace(" +", "+")).isoformat(timespec="seconds"),
            "audio": min(86_400, max((m["recordedMs"] or 0) / 1000, zeilen[-1]["at"])), "parts": 1, "bytes": 0,
            "times": {"record": 0, "upload": 0, "decode": 0, "recognize": 0, "output": 0}, "summary": fassung(m["summary"], wer, m["speakerMap"]),
            "eigene": (m["notes"] or "").strip(),
        })
    woerter = {}
    for w in db.execute("SELECT phrase, replacement FROM Dictionary WHERE NOT coalesce(isDeleted, 0) AND NOT coalesce(isSnippet, 0)"):
        gehoert, richtig = " ".join((w["phrase"] or "").split()), " ".join((w["replacement"] or "").split())
        wort = richtig or gehoert
        if not wort or len(wort) > 80 or len(gehoert) > 80:
            continue
        falsch = woerter.setdefault(wort, [])
        if richtig and gehoert.lower() != richtig.lower():
            falsch.append(gehoert)
    return gespraeche, [{"word": w, "wrong": f} for w, f in woerter.items()], leer


class Server:
    def __init__(self, adresse: str, name: str, passwort: str):
        adresse = adresse.strip().rstrip("/")
        self.adresse = adresse if "://" in adresse else "https://" + adresse
        if not re.match(r"https://|http://(localhost|127\.0\.0\.1)(:|$)", self.adresse):
            sys.exit("Bitte eine Adresse mit https:// angeben.")
        self.cookie = ""
        self.ruf("POST", "/api/login", {"name": name, "password": passwort})
        ich = self.ruf("GET", "/api/me")
        if not ich["own_password"]:
            sys.exit("Leg zuerst auf der Website dein eigenes Passwort fest.")
        self.name = ich["name"]

    def ruf(self, art: str, pfad: str, daten: dict | None = None):
        r = urllib.request.Request(self.adresse + pfad, json.dumps(daten).encode() if daten is not None else None, method=art)
        r.add_header("Content-Type", "application/json")
        if self.cookie:
            r.add_header("Cookie", self.cookie)
        try:
            with urllib.request.urlopen(r, timeout=60) as a:
                if neu := a.headers.get("Set-Cookie"):
                    self.cookie = neu.split(";")[0]
                return json.loads(a.read())
        except urllib.error.HTTPError as e:
            try:
                grund = json.loads(e.read())["detail"]
            except (ValueError, KeyError):
                grund = ""
            sys.exit(f"{grund if isinstance(grund, str) and grund else 'Der Server meldet Fehler ' + str(e.code)} ({pfad})")
        except urllib.error.URLError:
            sys.exit("Keine Verbindung zum Server. Ruf das Skript einfach noch einmal auf, es macht dort weiter.")


def main():
    if not (WISPR / "flow.sqlite").exists():
        sys.exit("Auf diesem Mac liegen keine Daten von Wispr Flow.")
    if "--zeigen" in sys.argv:
        gespraeche, woerter, leer = lesen(WISPR, "Ich")
        print(f"{len(gespraeche)} Besprechungen, {sum(g['audio'] for g in gespraeche) / 3600:.0f} Stunden, {sum(bool(g['summary']) for g in gespraeche)} mit Zusammenfassung")
        print(f"{leer} ohne Mitschrift, die bleiben zurück\n{len(woerter)} Wörter, {sum(bool(w['wrong']) for w in woerter)} mit fester Ersetzung")
        return
    adresse = os.environ.get("SPEAKLING_ADRESSE") or input("Adresse von Speakling: ")
    name = os.environ.get("SPEAKLING_NAME") or input("Dein Name dort: ")
    server = Server(adresse, name, os.environ.get("SPEAKLING_PASSWORT") or getpass.getpass("Dein eigenes Passwort: "))
    gespraeche, woerter, leer = lesen(WISPR, server.name)
    neu = 0
    for n, g in enumerate(gespraeche, 1):
        eigene = g.pop("eigene")
        antwort = server.ruf("POST", "/api/recordings", g)
        if not antwort.get("known"):
            neu += 1
            if eigene:
                server.ruf("PUT", f"/api/recordings/{antwort['id']}/notes", {"blocks": [{"text": eigene[:200_000]}]})
        print(f"\rBesprechung {n} von {len(gespraeche)}", end="", flush=True)
    da = {w["word"]: w["wrong"] for w in server.ruf("GET", "/api/words")["words"]}
    dazu = [w for w in woerter if w["word"] not in da]
    if dazu:
        server.ruf("PUT", "/api/words", {"words": [{"word": w, "wrong": f} for w, f in da.items()] + dazu})
    print(f"\n{neu} Besprechungen übernommen, {len(gespraeche) - neu} waren schon da, {leer} hatten keine Mitschrift. {len(dazu)} Wörter neu im Wörterbuch.")


if __name__ == "__main__":
    main()
