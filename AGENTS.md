# Speakling – Arbeitsweise und Aufbau

Ein Repo, drei Teile: `web/` (Server und Website), `windows/` und `mac/` (Apps). Alle nutzen dieselbe Schnittstelle, ändert sich dort etwas, alle anpassen.

Die beiden Apps verhalten sich gleich und sind gleich aufgebaut: `windows/src/Chunker.cs` entspricht `mac/Sources/Core/Chunker.swift` und so weiter. Was sich an Verhalten, Schwellen oder Texten der einen ändert, gehört auch in die andere, samt Testfall. Unterschiede nur, wo das Betriebssystem sie verlangt.

`scripts/gleichstand.py` vergleicht Einstellungen, Texte, Schwellen, Dateien und Funktionen beider Apps und schreibt `funktionen.html`. Nach jeder Änderung an einer App ausführen, das Ergebnis gehört mit in den Commit. Passt etwas nicht zusammen, verweigert `deploy.py` das Ausrollen. Neue Funktionen dort in `FUNKTIONEN` eintragen, gewollte Unterschiede mit Grund in die Listen darunter.

## web/

- `app/main.py` Schnittstellen, `auth.py` Anmeldung und eigene Passwörter, `audio.py` Umwandeln und Teilen, `speech.py` Spracherkennung, `voices.py` Stimmabdrücke, `polish.py` Glätten, Namen und Zusammenfassungen, `terms.py` Wörterbuch ohne Sprachmodell, `store.py` Verlauf (SQLite in `/data`), `mcp.py` MCP-Server für KI-Assistenten, `usage.py` Zahlen je Tag für die Statistik, `config.py` Einstellungen.
- `/api/transcribe` antwortet mit einer JSON-Zeile je Schritt: `received`, `decoded`, `slow`, `part`, `done` oder `error`. `slow` kommt nur, wenn es länger dauert, mit `reason`: `cold` (Modell läuft erst an) oder `busy` (eine andere Aufnahme ist dran). `part` enthält den Text des fertigen Abschnitts. Mit `?lines=1` enthält `done` die Sätze mit Zeiten und Stimmabdruck.
- Das Modell bleibt wach (`speech.aufwaermen`): Im Leerlauf rechnet es alle fünf Minuten einmal leer, sonst lagert der Server es aus und die nächste Aufnahme wartet (gemessen: 20 Sekunden statt einer). `/api/warm` ruft auf, wer zu sprechen beginnt. Die Verbindung zum Glätten öffnet es nur mit `?polish=true`, also nur, wenn Glätten an ist.
- Bei wechselnden Sprechern überspringt Parakeet gern ganze Beiträge. `speech.luecken` findet Sprache ohne Text und erkennt sie einzeln nach.
- Der Verlauf ist privat: Jede Abfrage in `store.py` bekommt die Person und liefert nur deren Aufnahmen. Ein gemeinsames Passwort gibt es nicht. `SPEAKLING_PASSWORD` gilt nur, solange es kein einziges Konto gibt: Wer sich damit zuerst anmeldet, wird Administrator.
- Administratoren (`Admin`, Spalte `admin` in `people`) legen unter `/api/people` Nutzer an, setzen jedes Passwort außer dem eigenen neu (das geht unter Konto) und löschen Nutzer samt allen Aufnahmen. Sie sehen dort Namen und Zahlen, nie Texte, ebenso in der Statistik über alle (`/api/usage/all`, aus `store.zeiten_aller`, auch ohne Titel und Dateinamen). Ein vergebenes Passwort steht zusätzlich verschlossen in `given` und lässt sich wieder zeigen, bis die Person ihr eigenes festlegt. Administratoren lassen sich nicht löschen und niemand nimmt sich selbst die Rechte, so bleibt immer einer übrig. Notausgang: `deploy.py vergessen "Name"` und `deploy.py admin "Name"`. `own_password` in `/api/me` ist immer wahr, ältere Apps fragen danach.
- Das Wörterbuch (`terms`) gehört einer Person und wirkt auf jeden erkannten Text, auch ohne Glätten. Ähnlich Klingendes ersetzt es nur, wenn die Rechtschreibprüfung das Wort nicht kennt. Ohne diese Bremse würde aus „haben“ „Haren“, also nie weglassen.
- Gespräche fasst `polish.zusammenfassen` zusammen, sobald sie zu Ende sind (`name` beim Speichern), als Kurzfassung, Entscheidungen und nächste Schritte (`summary`).
- `/mcp` liest nur, ändert nie etwas. Den Schlüssel erzeugt jede Person selbst unter „Konto“, er öffnet nur ihren Verlauf, gespeichert ist nur sein Abdruck. Neue Spalten oder Schritte im Verlauf dort mitdenken. Beschreibungen der Werkzeuge auf Englisch und knapp.
- Notizen (`notes`, `images`) gehören zu einer eigenen Aufnahme, gespeichert als Folge von Text und Bildern, nie als HTML. Aus der Zeit mit gemeinsamem Verlauf gibt es auch Notizen anderer, die bleiben sichtbar. Beim Löschen bleiben sie bis zum täglichen Aufräumen, damit „Rückgängig“ sie zurückbringt (`restore`).
- `live.js` schneidet in Pausen wie `Chunker` und ist nur Vorschau und läuft nur, wenn „Live mitlesen“ an ist (sonst wird nur gesammelt, Einschalten holt alles nach): Den gespeicherten Text macht immer die ganze Aufnahme.
- `app/static/` Oberfläche: links das Menü (am Rechner ein- und ausklappbar, schmal fährt es über die Seite), rechts eine Ansicht (`go` in `app.js`): Verlauf als Startseite, Statistik, Wörterbuch, Datei wählen, Nutzerverwaltung, Konto oder die Aufnahme groß. Extrafenster (`dialog`) gibt es bewusst keine. `app.js` (Anmeldung, Menü und Ansichten, Dateien, Aufnahme, Ablauf), `words.js` (Wörterbuch), `people.js` (Nutzerverwaltung), `account.js` (Konto), `stage.js` (die Aufnahme groß: Stimme als Wellen, entstehender Text), `steps.js` (die sechs Schritte), `history.js` (Verlauf links mit Suche, was ausgewählt ist und was gerade läuft), `detail.js` (rechts: Transkript, Zusammenfassung, Notizen, Zeiten dieser Aufnahme neben dem eigenen Durchschnitt aus `sum`), `usage.js` (Statistik über alle Aufnahmen, mit Diagrammen ohne fremde Bibliothek), `notes.js` (Notizfeld mit Bildern), `live.js` und `capture.js` (Mitlesen beim Sprechen), `dom.js` (Helfer), `styles.css`. Kein Build-Schritt, keine fremden Quellen (die CSP sperrt sie).

## windows/

- C#, .NET Framework 4.8, eine EXE ohne Installation. Gebaut wird in Docker (`build.bat`). Das Ergebnis `Speakling.exe` liegt im Hauptordner und gehört mit in den Commit, nie von Hand gebaut oder als Test-Build.
- `Install.cs`: Beim Start kopiert sich die EXE nach `%LOCALAPPDATA%\Programs\Speakling` und läuft von dort.
- `Shortcut.cs` und `Gesture.cs` Kürzel und ihr Verhalten, `Chunker.cs` und `Resampler.cs` Ton, `Spot.cs` Platz der Anzeige, `Conversation.cs` Absätze und Sprecher der Mitschrift, `Silence.cs` stummes Mikrofon, `Calls.cs` Anrufe erkennen, `Tone.cs` Töne, `Hint.cs` warum ein Schritt länger dauert, `Greeting.cs` Ablauf der Begrüßung nach dem Anmelden (gezeichnet in `GreetingView.cs`): reine Logik, getestet in `tests/` bei jedem Build.
- `Keyboard.cs` hört systemweit auf Kürzel, auf eigenem Thread. Dort nie warten, sonst hängt das Tippen in ganz Windows. Tasten nie speichern oder protokollieren.
- `Recorder.cs` Mikrofon und Computerton, `RawMicrophone.cs` schneller Start (Diktate roh, sonst fehlt bis zu einer Sekunde am Anfang; Notizen mit den Filtern von Windows), `Session.cs` Ablauf einer Aufnahme, `Paster.cs` Einsetzen, `Pill.cs` Anzeige (bewusst klein, schrumpft bei langen Aufnahmen; Hinzeigen zeigt die Dauer je Schritt, Klicken lässt sie offen und ist dieselbe Einstellung wie „Ausführliche Anzeige“), `Spot.cs` ihr Platz, `LiveWindow.cs` Mitschrift während der Notizen (Vorschau nur, solange das Fenster offen ist), `Notice.cs` kurze Meldungen ohne Aufnahme (Anruf, Wort gemerkt), `Sound.cs` Töne abspielen, anderen Ton stumm schalten und nachsehen, welche Apps Ton nutzen, `SettingsWindow.xaml` Einstellungen, `Program.cs` verbindet alles.
- Töne und Stummschalten beginnen erst, wenn klar ist, dass ein Diktat gemeint ist (`Welcome`), und enden mit ihm, egal wie. Während Notizen laufen, bleibt der Ton an: Dort sprechen andere.
- Anrufe: Eine App, die zugleich hört und Ton ausgibt, gilt als Anruf. Notizen starten nie von selbst, nur auf Klick, und enden danach mit 10 Sekunden Bedenkzeit. Ein falsches Ende wäre schlimmer als ein spätes.
- Mitschrift und der daraus kopierte Text zeigen die Uhrzeit (`Line.Time`), gespeichert wird die Zeit seit dem Start (`Line.Start`).
- `Selftest.cs` steckt nur in Test-Builds (`docker build --build-arg SELBSTTEST=true`) und läuft nur gegen einen lokalen Server.

## mac/

- Swift 6, AppKit mit SwiftUI, keine fremden Pakete, ab macOS 14.2. `build.sh` baut, testet, legt die App nach `~/Applications` und startet sie. Geht nur auf einem Mac, nicht in Docker, dafür genügen die Command Line Tools.
- Ohne Xcode fehlen dessen Makros: kein `@State` und kein `#Preview`, Zustand liegt in `@Observable`-Klassen. Tests sind deshalb ein schlichtes Programm (`Tests/main.swift`).
- `Sources/Core/` reine Logik ohne Oberfläche, getestet bei jedem Build: wie unter `windows/`, dazu `Matcher.swift` (gedrückte Tasten gegen Kürzel).
- `Sources/App/`: `Keyboard.swift` hört systemweit auf Kürzel, auf eigenem Thread (dort nie warten, Tasten nie speichern oder protokollieren). `Devices.swift` CoreAudio und der Ton des Computers (Process Tap, kein Treiber, keine Bildschirmaufnahme), `Recorder.swift` beide Quellen, `Access.swift` Freigaben von macOS, `Layout.swift` Beschriftung der Tasten, `Main.swift` verbindet alles. Der Rest heißt wie unter `windows/`.
- Fn gibt es als Zusatztaste nur hier. macOS meldet Fn auch bei Pfeilen und F-Tasten, darum zählt es nur bei `flagsChanged`.
- macOS fragt nach, wenn eine App die Zwischenablage liest. `Paster.swift` liest sie deshalb nur mit dauerhafter Freigabe, sonst ginge mitten im Diktat ein Dialog auf.
- Die Freigaben hängen an der Signatur. `signatur.sh` legt einmal ein eigenes Zertifikat an, `build.sh` nimmt es dann von selbst. Ohne sind sie nach jedem neuen Build neu zu erteilen. Eine fertige App liegt nicht im Repo: Ohne Entwicklerkonto bei Apple lässt macOS sie auf anderen Macs nur über Umwege zu.
- `Selftest.swift` steckt nur in Test-Builds (`build.sh --selbsttest`) und läuft nur gegen den lokalen Server. `--selbsttest ton` stört beim Arbeiten nicht, `--selbsttest tippen` braucht den Fokus.

## scripts/

- `deploy.py` Ausrollen. `wispr_import.py` übernimmt Besprechungen und Wörterbuch aus Wispr Flow, liest dort nur und darf mehrmals laufen. `test_wispr_import.py` prüft es mit erfundenen Daten.

## Regeln

- Das Repository ist öffentlich: keine Zugangsdaten, Serveradressen oder echten Diktate, auch nicht in Tests und Commits.
- Audio nie auf die Platte schreiben. Text und Zeiten nur in die Datenbank, nie ins Log.
- Diktate werden in Sprechpausen vorab erkannt (`Chunker`, nur mit Glätten). Jeder Schritt zeigt seine volle Dauer, `times.ahead` ist der Teil, der schon beim Sprechen lief. Wartezeit = Summe minus `ahead`.
- Beim Glätten geht nur Text an den Anbieter, nie Ton. Scheitert es, bleibt das Original. Den kurzen Namen (`title`) bekommt nur, wessen Text ohnehin dorthin durfte. Im Verlauf steht beides (`raw` ist das Original).
- Stimmabdrücke sind biometrische Daten: nur im Speicher, nie speichern oder protokollieren. Vermutete Namen tragen ein Fragezeichen, bis jemand sie bestätigt.
- Wer aufgenommen hat, kommt immer aus dem Cookie, nie aus den gesendeten Daten.
- README auf Englisch, alles andere (Oberfläche, Kommentare, Commits, diese Datei) auf Deutsch.
- Texte der Oberfläche auf Deutsch, kurz, mit nächstem Schritt bei Fehlern.
- Eine Aufnahme darf bei Fehlern nicht verloren gehen (`jobs` in `app.js`).
- Versionen in `requirements.txt` und die Modellfassung in `web/Dockerfile` bleiben fest.
- Tests: `web/tests/`, laufen bei jedem Docker-Build. Schlägt einer fehl, entsteht kein Image.
- Keine virtuelle Umgebung in diesem Ordner anlegen (OneDrive). Gebaut wird im Container.
- Zeiten und Tokens immer messen, nie schätzen. Neue Schritte ergänzen in `STEPS` (`steps.js`), `Steps` (`Session.cs`), `Step` (`Session.swift`), `SCHRITTE` (`store.py`) und `Zeiten` (`main.py`).
- Zugangsdaten nur in `.env`, `.deploy.env` (beide nicht in Git) und auf dem Server.
- Live gehen nur auf ausdrücklichen Wunsch. Aus dem Chat: `py -3 scripts/deploy.py live` (Push und Ausrollen ohne Rückfrage). Mit Rückfrage: `release.bat`.
- Vor der Arbeit und vor jedem Push `git pull --no-rebase origin main`, mehrere arbeiten im selben Repo.
