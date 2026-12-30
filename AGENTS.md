# Speakling – Arbeitsweise und Aufbau

- `app/main.py` Schnittstellen, `auth.py` Anmeldung, `audio.py` Umwandeln und Teilen, `speech.py` Modell, `store.py` Verlauf (SQLite in `/data`), `config.py` Einstellungen.
- `/api/transcribe` antwortet mit einer JSON-Zeile je Schritt: `received`, `decoded`, `part`, `done` oder `error`.
- `app/static/` Oberfläche: `app.js` (Anmeldung, Aufnahme, Ablauf), `steps.js` (die fünf Schritte), `history.js` (gemeinsamer Verlauf), `styles.css`. Kein Build-Schritt, keine fremden Quellen (die CSP sperrt sie).

## Regeln

- Das Repository ist öffentlich: keine Zugangsdaten, Serveradressen oder echten Diktate, auch nicht in Tests und Commits.
- Audio nie auf die Platte schreiben. Text und Zeiten nur in die Datenbank, nie ins Log.
- Wer aufgenommen hat, kommt immer aus dem Cookie, nie aus den gesendeten Daten.
- README auf Englisch, alles andere (Oberfläche, Kommentare, Commits, diese Datei) auf Deutsch.
- Texte der Oberfläche auf Deutsch, kurz, mit nächstem Schritt bei Fehlern.
- Eine Aufnahme darf bei Fehlern nicht verloren gehen (`jobs` in `app.js`).
- Versionen in `requirements.txt` und die Modellfassung im `Dockerfile` bleiben fest.
- Tests: `tests/`, laufen bei jedem Docker-Build. Schlägt einer fehl, entsteht kein Image.
- Keine virtuelle Umgebung in diesem Ordner anlegen (OneDrive). Gebaut wird im Container.
- Zeiten immer messen, nie schätzen. Neue Schritte in `STEPS` (`steps.js`) ergänzen.
- Zugangsdaten nur in `.env`, `.deploy.env` (beide nicht in Git) und auf dem Server.
- Live gehen nur auf ausdrücklichen Wunsch. Aus dem Chat: `py -3 scripts/deploy.py live` (Push und Ausrollen ohne Rückfrage). Mit Rückfrage: `release.bat`.
- Vor der Arbeit und vor jedem Push `git pull --no-rebase origin main`, mehrere arbeiten im selben Repo.
