#!/usr/bin/env python3
"""Können die Windows- und die Mac-App dasselbe? Vergleicht den Code beider Apps und schreibt funktionen.html.

    py -3 scripts/gleichstand.py            vergleichen und funktionen.html neu schreiben
    py -3 scripts/gleichstand.py pruefen    nur vergleichen, ändert nichts (so ruft es deploy.py auf)

Verglichen werden von selbst: Einstellungen, alle Texte der Oberfläche, Schwellen und Dateien der gemeinsamen Logik.
Fehlt etwas auf einer Seite, endet das Programm mit einem Fehler und live gehen ist gesperrt. Was es nur auf einer Seite geben soll,
steht unten mit Grund. Neue Funktion: in FUNKTIONEN eintragen, mit je einer Stelle im Code, an der sie zu erkennen ist.
"""
import html
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
ZIEL = ROOT / "funktionen.html"

# Gruppe, Funktion, Stelle unter Windows, Stelle auf dem Mac (Datei: Text, der dort stehen muss)
FUNKTIONEN = [
    ("Diktat", "Halten nimmt auf, Loslassen setzt den Text ins aktive Fenster ein", "Paster.cs: Keyboard.SendPaste", "App/Paster.swift: Keyboard.send(\"v\""),
    ("Diktat", "Doppelt drücken nimmt weiter auf, bis zum nächsten Druck", "Gesture.cs: S.TapWait", "Core/Gesture.swift: .tapWait"),
    ("Diktat", "Vier Verhaltensweisen für das Kürzel", "Gesture.cs: HoldAndDouble, HoldOnly, DoubleOnly, Toggle", "Core/Gesture.swift: holdAndDouble, holdOnly, doubleOnly, toggle"),
    ("Diktat", "Eine fremde Taste kurz nach dem Start verwirft", "Gesture.cs: void OtherKey", "Core/Gesture.swift: func otherKey"),
    ("Diktat", "Zwischenablage wird nach dem Einsetzen wiederhergestellt", "Paster.cs: Task Restore", "App/Paster.swift: restoring = Task"),
    ("Diktat", "Lange Diktate werden schon in Sprechpausen erkannt", "Session.cs: Cutting.Pauses", "App/Session.swift: .pauses"),
    ("Diktat", "Esc verwirft, auch längere Diktate", "Gesture.cs: void Cancel", "Core/Gesture.swift: func cancel"),
    ("Diktat", "Letzten Text per Kürzel noch einmal einsetzen", "Program.cs: void PasteLast", "App/Main.swift: func pasteLast"),
    ("Diktat", "Markiertes Wort per Kürzel ins Wörterbuch", "Api.cs: Task<string> Remember", "App/Api.swift: func remember"),
    ("Diktat", "Töne am Anfang und Ende", "Tone.cs: byte[] Start", "Core/Tone.swift: static let start"),
    ("Diktat", "Anderer Ton schweigt beim Diktieren", "Sound.cs: class Mute", "App/Sound.swift: class Mute"),
    ("Diktat", "Text glätten, abschaltbar", "Session.cs: api.Polish", "App/Session.swift: api.polish"),
    ("Notizen", "Mikrofon und Computerton getrennt aufnehmen", "Recorder.cs: WasapiLoopbackCapture", "App/Recorder.swift: SystemSound()"),
    ("Notizen", "Live mitlesen, mit Absätzen, Uhrzeit und Sprecher", "LiveWindow.cs: bool Refill", "App/LiveWindow.swift: struct LiveRow"),
    ("Notizen", "Stimmen unterscheiden und umbenennen", "Session.cs: api.Rename", "App/Session.swift: api.rename"),
    ("Notizen", "Echo aus den Lautsprechern zählt nicht doppelt", "Conversation.cs: bool Echo", "Core/Conversation.swift: func echo"),
    ("Notizen", "Wachsen laufend im Verlauf mit", "Session.cs: Save(1, false)", "App/Session.swift: save(tries: 1, last: false)"),
    ("Notizen", "Anrufe erkennen, Notizen anbieten und danach beenden", "Calls.cs: class Calls", "Core/Calls.swift: class Calls"),
    ("Anzeige", "Kleine Leiste am unteren Rand, nimmt nie den Fokus", "Pill.cs: 0x08000000", "App/Look.swift: .nonactivatingPanel"),
    ("Anzeige", "Verschieben mit der Maus, Doppelklick setzt zurück", "Pill.cs: void Dropped", "App/Pill.swift: func drop()"),
    ("Anzeige", "Schrumpft bei langen Aufnahmen", "Pill.cs: bool Small", "App/Pill.swift: func shrink"),
    ("Anzeige", "Hinzeigen zeigt Sekunden je Schritt, Klicken lässt sie offen", "Pill.cs: void Toggle", "App/Pill.swift: func click()"),
    ("Anzeige", "Sagt, warum es länger dauert", "Hint.cs: cold", "Core/Hint.swift: cold"),
    ("Anzeige", "Roter Punkt am Symbol während der Aufnahme", "Program.cs: WithDot", "App/Look.swift: busy: Bool"),
    ("Tempo", "Server und Verbindung laufen schon beim Sprechen an", "Api.cs: /api/warm", "App/Api.swift: /api/warm"),
    ("Tempo", "Mikrofon öffnet, ohne den Satzanfang zu verlieren", "RawMicrophone.cs: SetClientProperties", "App/Recorder.swift: AudioDeviceStart"),
    ("Sicherheit", "Bei Netzproblemen wird weiter versucht, nichts geht verloren", "Session.cs: Task<Transcript> Retry", "App/Session.swift: func retry"),
    ("Sicherheit", "Stummes Mikrofon meldet sich nach zwei Sekunden", "Silence.cs: Patience", "Core/Silence.swift: patience"),
    ("Sicherheit", "Anmeldung nur für das eigene Benutzerkonto lesbar", "Settings.cs: ProtectedData", "App/Settings.swift: 0o600"),
    ("Sicherheit", "Beenden bringt laufende Aufnahmen zu Ende", "Program.cs: async void Quit", "App/Main.swift: applicationShouldTerminate"),
    ("Allgemein", "Begrüßung mit Häkchen und Klang nach dem Anmelden", "GreetingView.cs: Greeting.Tick", "App/GreetingView.swift: Greeting.tick"),
    ("Allgemein", "Mit dem Rechner starten", "Settings.cs: bool Autostart", "App/Settings.swift: var autostart"),
    ("Allgemein", "Wechselt mit, wenn ein Headset dazukommt", "Recorder.cs: void Follow", "App/Recorder.swift: func follow"),
    ("Allgemein", "Letzten Text kopieren, Verlauf öffnen", "Program.cs: Letzten Text kopieren", "App/Main.swift: Letzten Text kopieren"),
]

# Unterschiede, die das Betriebssystem verlangt. Stehen auch in funktionen.html
UNTERSCHIEDE = [
    ("Installation", "Fertige Speakling.exe zum Doppelklicken", "Wird auf dem Mac selbst gebaut (mac/build.sh): Ohne Entwicklerkonto bei Apple startet macOS fremde Apps nur über Umwege"),
    ("Freigaben", "Keine nötig", "macOS fragt nach Mikrofon, Bedienungshilfen und Computerton, die Einstellungen zeigen, was fehlt"),
    ("Kürzel ab Werk", "Strg + Windows, Windows + Alt + M", "Control + Option, Option + Command + M"),
    ("Fn als Kürzel", "Nicht möglich, Windows erfährt von der Taste nichts", "Möglich, auch allein"),
    ("Hinweis beim ersten Schließen", "Meldung, dass Speakling neben der Uhr weiterläuft", "Steht als Satz in den Einstellungen"),
]

EINSTELLUNGEN_NUR = {"login": "steht auf dem Mac in einer eigenen Datei", "trayhintshown": "Hinweis beim ersten Schließen, nur Windows"}
DATEIEN_NUR = {
    "install": "Mac: build.sh", "program": "Mac: Main", "rawmicrophone": "nur Windows hat diese Filter", "main": "Windows: Program", "access": "nur macOS verlangt Freigaben",
    "devices": "Windows: NAudio", "layout": "Windows nennt die Tasten selbst", "look": "Windows: in Pill und LiveWindow", "matcher": "Windows: in Keyboard",
}
# Gleiche Schwelle, anderer Name
NAMEN = {"max": "longest", "break": "gap"}

# Texte, die es nur auf einer Seite gibt oder die dort anders lauten müssen
TEXTE_NUR_WINDOWS = {
    "Standard von Windows", "Mit Windows starten", "Braucht Strg, Alt oder Windows", "Andere in Besprechungen, Videos, Sprachnachrichten.", "Mikrofon wählen",
    "Speakling läuft weiter", "Du findest es hier neben der Uhr. Ganz beenden: Rechtsklick, Beenden.", "Speakling nimmt Notizen auf",
    "Die Zwischenablage ist belegt, versuch es noch einmal",
    "Die Anzeige beim Aufnehmen lässt sich mit der Maus verschieben. Ein Doppelklick darauf setzt sie zurück.",
}
TEXTE_NUR_MAC = {
    "Standard von macOS", "Bei der Anmeldung starten", "Braucht Control, Command oder Fn", "Andere in Besprechungen, Videos, Sprachnachrichten. Beim ersten Mal fragt macOS um Erlaubnis.",
    "Speakling sitzt oben in der Menüleiste. Die Anzeige beim Aufnehmen lässt sich mit der Maus verschieben, ein Doppelklick darauf setzt sie zurück.",
    "Text ist in der Zwischenablage", "Öffnet Fn nebenbei Emojis? Systemeinstellungen, Tastatur: Fn auf „Keine Aktion“ stellen.",
    "Alles auswählen", "Einstellungen …", "Erlauben …", "Speakling beenden", "Namen eingeben", "Das hat nicht geklappt.",
    "Aus anderen Apps einsetzen", "Freigaben von macOS", "Für die Tastenkürzel und zum Einsetzen des Texts.", "Mikrofon nicht erlaubt, siehe Einstellungen", "Zum Aufnehmen.",
    "Damit nach einem Diktat wieder in der Zwischenablage liegt, was vorher darin war. Wähle dort „Erlauben“.",
}


def lies(pfad: str) -> str:
    text = (ROOT / pfad).read_text(encoding="utf-8")
    return re.sub(r"^#if SELBSTTEST\b.*?^#endif", "", text, flags=re.M | re.S) if pfad.endswith(".cs") else re.sub(r"^ *#if SELBSTTEST\b.*?^ *#endif", "", text, flags=re.M | re.S)


def quellen(ordner: str, *endungen: str) -> dict[str, str]:
    alle = sorted(p for p in (ROOT / ordner).rglob("*") if p.suffix in endungen and p.stem != "Selftest" and not {"bin", "obj", ".build"} & set(p.parts))
    return {p.relative_to(ROOT).as_posix(): lies(p.relative_to(ROOT).as_posix()) for p in alle}


# --- Was sich von selbst vergleichen lässt ---

def einstellungen() -> tuple[set[str], set[str]]:
    win = re.findall(r"^    public [\w\[\]]+ (\w+) \{ get; set; \}", lies("windows/src/Settings.cs"), re.M)
    werte = lies("mac/Sources/App/Settings.swift").split("struct Values: Codable {")[1].split("\n    }")[0]
    zeilen = [z.split("//")[0] for z in werte.splitlines() if z.strip().startswith("var ")]
    return {n.lower() for n in win}, {n.lower() for z in zeilen for n in re.findall(r"(?:var|,) (\w+)(?=:| =)", z)}


def texte(alle: dict[str, str]) -> tuple[set[str], set[str]]:
    """Alle Zeichenketten, und davon die, die sicher jemand zu sehen bekommt. Eingesetzte Werte zählen nicht mit."""
    jede, sichtbar = set(), set()
    for name, text in alle.items():
        text = re.sub(r"(?m)(?<!:)//.*$", "", text)
        text = re.sub(r"Log\.[wW]rite\([^;\n]*?\)(?=[;\s}]|$)", "", text)
        for vorn, s in re.findall(r'(\$?)"((?:\\\((?:[^()]|\([^()]*\))*\)|\\.|[^"\\])*)"', text):
            s = re.sub(r"\{[^{}]*\}", "•", s) if vorn else re.sub(r"\\\((?:[^()]|\([^()]*\))*\)", "•", s)
            s = s.strip(" •")
            jede.add(s)
            if " " in s and re.match(r"[A-ZÄÖÜ„]", s) and re.search(r"[a-zäöüß]{3}", s) and not re.search(r"Segoe|\\|WAVE", s):
                sichtbar.add(s)
        if name.endswith(".xaml"):
            sichtbar |= {s for s in re.findall(r' (?:Text|Content|AutomationProperties\.Name)="([^"{]+)"', text)}
        sichtbar |= set(re.findall(r'(?:toggle|Toggle|Picker|Section)\("([^"]+)"', text))
    return jede, sichtbar


def schwellen(alle: dict[str, str], muster: str) -> dict[tuple[str, str], str]:
    """Zahlen und Rechnungen, je Datei und Name."""
    aus = {}
    for name, text in alle.items():
        for zeile in re.findall(muster, text, re.M):
            for n, wert in re.findall(r"(\w+) = ([^,;/\n]+(?:/ ?[^,;/\n]+)*)", zeile):
                wert = re.sub(r"(?<![\d.])\.(?=\d)", "0.", re.sub(r"\s|chunker\.|self\.", "", wert.lower()))
                aus[Path(name).stem.lower(), NAMEN.get(n.lower(), n.lower())] = re.sub(r"(\d+\.\d*?)0+(?!\d)", r"\1", wert).rstrip(".")
    return aus


def vergleichen() -> tuple[list[str], list[tuple]]:
    """Was nicht zusammenpasst, und die Funktionen mit je einem Ja oder Nein für beide Seiten."""
    win, mac = quellen("windows/src", ".cs", ".xaml"), quellen("mac/Sources", ".swift")
    fehler = []

    def nur(was, eine, andere, erlaubt, seite):
        fehler.extend(f"{was} nur {seite}: {x}" for x in sorted(eine - andere - set(erlaubt)))

    a, b = einstellungen()
    nur("Einstellung", a, b, EINSTELLUNGEN_NUR, "unter Windows")
    nur("Einstellung", b, a, EINSTELLUNGEN_NUR, "auf dem Mac")
    (wa, ws), (ma, ms) = texte(win), texte(mac)
    nur("Text", ws, ma, TEXTE_NUR_WINDOWS, "unter Windows")
    nur("Text", ms, wa | ws, TEXTE_NUR_MAC, "auf dem Mac")
    a, b = ({Path(n).name.split(".")[0].lower() for n in x} for x in (win, mac))
    nur("Datei", a, b, DATEIEN_NUR, "unter Windows")
    nur("Datei", b, a, DATEIEN_NUR, "auf dem Mac")
    a, b = schwellen(win, r"const (?:int|double) ([^;]+);"), schwellen(mac, r"static let (.+)$")
    gemeinsam = a.keys() & b.keys()
    if len(gemeinsam) < 15:
        fehler.append(f"Nur {len(gemeinsam)} gemeinsame Schwellen gefunden, der Vergleich greift nicht mehr")
    fehler.extend(f"Schwelle {d}.{n}: Windows {a[d, n]}, Mac {b[d, n]}" for d, n in sorted(gemeinsam) if a[d, n] != b[d, n])

    zeilen = []
    for gruppe, was, w, m in FUNKTIONEN:
        da = []
        for seite, wurzel, stelle in (("Windows", "windows/src/", w), ("Mac", "mac/Sources/", m)):
            datei, _, stueck = stelle.partition(": ")
            da.append(stueck in (win if seite == "Windows" else mac).get(wurzel + datei, ""))
            if not da[-1]:
                fehler.append(f"Funktion fehlt ({seite}): {was}. Gesucht: {stelle}")
        zeilen.append((gruppe, was, *da))
    return fehler, zeilen


# --- Übersicht ---

STIL = """:root{--grund:#f3f6f5;--karte:#fff;--text:#10211e;--leise:#586b67;--linie:#dde5e2;--ja:#0b6e5f;--nein:#b3301b}
@media(prefers-color-scheme:dark){:root{--grund:#0a1f1b;--karte:#0c2723;--text:#e9f7f2;--leise:#9fbfb6;--linie:#2c5049;--ja:#8cf0d3;--nein:#ff8d79}}
*{box-sizing:border-box}body{margin:0;background:var(--grund);color:var(--text);font:16px/1.5 system-ui,sans-serif}main{max-width:860px;margin:auto;padding:32px 20px 48px}
h1{font-size:28px;margin:0 0 4px}h2{font-size:18px;margin:32px 0 8px}p{margin:0;color:var(--leise)}.stand{color:var(--ja);font-weight:600}.stand.schlecht{color:var(--nein)}
.karte{background:var(--karte);border:1px solid var(--linie);border-radius:14px;overflow-x:auto}table{width:100%;border-collapse:collapse}th,td{text-align:left;padding:10px 16px;vertical-align:top}
tr+tr>*,tbody tr>*{border-top:1px solid var(--linie)}thead th{color:var(--leise);font-weight:600;font-size:14px}.m{width:90px;text-align:center}.ja{color:var(--ja);font-weight:700}.nein{color:var(--nein);font-weight:700}ul{margin:0;padding:12px 16px 12px 34px}"""


def seite(fehler: list[str], zeilen: list[tuple]) -> str:
    e = html.escape
    gleich = sum(w and m for _, _, w, m in zeilen)
    haken = lambda ok: '<td class="m ja">ja</td>' if ok else '<td class="m nein">fehlt</td>'
    aus = ['<!DOCTYPE html>', '<html lang="de"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>Speakling: Windows und Mac</title>',
           f"<style>{STIL}</style></head><body><main>", "<h1>Windows und Mac im Vergleich</h1>",
           f'<p class="stand{" schlecht" if fehler else ""}">{"Beide Apps können dasselbe" if not fehler else f"{len(fehler)} Abweichungen"}: {gleich} von {len(zeilen)} Funktionen auf beiden Seiten.</p>',
           "<p>Aus dem Code erzeugt von scripts/gleichstand.py, nicht von Hand ändern.</p>"]
    if fehler:
        aus += ['<h2>Zu klären</h2><div class="karte"><ul>', *(f"<li>{e(f)}</li>" for f in fehler), "</ul></div>"]
    for gruppe in dict.fromkeys(z[0] for z in zeilen):
        aus.append(f'<h2>{e(gruppe)}</h2><div class="karte"><table><thead><tr><th>Funktion</th><th class="m">Windows</th><th class="m">Mac</th></tr></thead><tbody>')
        aus += [f"<tr><td>{e(was)}</td>{haken(w)}{haken(m)}</tr>" for g, was, w, m in zeilen if g == gruppe]
        aus.append("</tbody></table></div>")
    aus.append('<h2>Bewusst verschieden</h2><div class="karte"><table><thead><tr><th>Was</th><th>Windows</th><th>Mac</th></tr></thead><tbody>')
    aus += [f"<tr><td>{e(a)}</td><td>{e(b)}</td><td>{e(c)}</td></tr>" for a, b, c in UNTERSCHIEDE]
    return "\n".join([*aus, "</tbody></table></div>", "</main></body></html>", ""])


def pruefen() -> list[str]:
    fehler, zeilen = vergleichen()
    if not ZIEL.exists() or ZIEL.read_text(encoding="utf-8") != seite(fehler, zeilen):
        fehler.append("funktionen.html ist veraltet. Bitte ausführen: py -3 scripts/gleichstand.py")
    return fehler


if __name__ == "__main__":
    for strom in (sys.stdout, sys.stderr):
        strom.reconfigure(encoding="utf-8")
    if sys.argv[1:] == ["pruefen"]:
        probleme = pruefen()
    elif not sys.argv[1:]:
        probleme, liste = vergleichen()
        ZIEL.write_text(seite(probleme, liste), encoding="utf-8", newline="\n")
    else:
        sys.exit(__doc__)
    if probleme:
        sys.exit("Windows und Mac passen nicht zusammen:\n- " + "\n- ".join(probleme))
    print("Windows und Mac können dasselbe.")
