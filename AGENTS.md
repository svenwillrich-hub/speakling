# Speakling – Arbeitsweise und Aufbau

- `app/main.py` Schnittstellen, `auth.py` Anmeldung, `audio.py` Umwandeln und Teilen, `speech.py` Modell, `config.py` Einstellungen.
- `app/static/` Oberfläche: `index.html`, `app.js`, `styles.css`. Kein Build-Schritt, keine fremden Quellen (die CSP sperrt sie).

## Regeln

- Audio und Text nie auf die Platte oder ins Protokoll schreiben.
- Texte der Oberfläche auf Deutsch, kurz, mit nächstem Schritt bei Fehlern.
- Eine Aufnahme darf bei Fehlern nicht verloren gehen (`lastBlob`).
- Versionen in `requirements.txt` und die Modellfassung im `Dockerfile` bleiben fest.
- Tests: `tests/`, laufen bei jedem Docker-Build. Schlägt einer fehl, entsteht kein Image.
- Keine virtuelle Umgebung in diesem Ordner anlegen (OneDrive). Gebaut wird im Container.
- Zugangsdaten nur in `.env`, `.deploy.env` (beide nicht in Git) und auf dem Server.
- `release.bat` nur auf ausdrücklichen Wunsch ausführen.
