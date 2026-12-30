# Speakling – Arbeitsweise und Aufbau

- `app/main.py` Schnittstellen, `auth.py` Anmeldung, `audio.py` Umwandeln und Teilen, `speech.py` Modell, `config.py` Einstellungen.
- `/api/transcribe` antwortet mit einer JSON-Zeile je Schritt: `received`, `decoded`, `part`, `done` oder `error`.
- `app/static/` Oberfläche: `app.js` (Anmeldung, Aufnahme, Ablauf), `steps.js` (die fünf Schritte), `history.js` (Verlauf im localStorage), `styles.css`. Kein Build-Schritt, keine fremden Quellen (die CSP sperrt sie).

## Regeln

- Das Repository ist öffentlich: keine Zugangsdaten, Serveradressen oder echten Diktate, auch nicht in Tests und Commits.
- Auf dem Server Audio und Text nie auf die Platte oder ins Log schreiben.
- Texte der Oberfläche auf Deutsch, kurz, mit nächstem Schritt bei Fehlern.
- Eine Aufnahme darf bei Fehlern nicht verloren gehen (`lastBlob`).
- Versionen in `requirements.txt` und die Modellfassung im `Dockerfile` bleiben fest.
- Tests: `tests/`, laufen bei jedem Docker-Build. Schlägt einer fehl, entsteht kein Image.
- Keine virtuelle Umgebung in diesem Ordner anlegen (OneDrive). Gebaut wird im Container.
- Zeiten immer messen, nie schätzen. Neue Schritte in `STEPS` (`steps.js`) ergänzen.
- Zugangsdaten nur in `.env`, `.deploy.env` (beide nicht in Git) und auf dem Server.
- `release.bat` nur auf ausdrücklichen Wunsch ausführen.
