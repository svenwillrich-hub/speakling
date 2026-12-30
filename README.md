# Speakling

Aufnehmen, sprechen, Text bekommen. Läuft komplett auf dem eigenen Rechner oder Server, ohne Cloud-Dienst.

## Was es kann

- Aufnahme per Knopf oder Leertaste, Esc verwirft. Bis 10 Minuten am Stück.
- Audiodateien ins Fenster ziehen, einfügen oder auswählen, auch mehrere: Sprachnachrichten aus WhatsApp (OPUS), MP3, M4A, WAV, Videos. Bis 30 Minuten und 50 MB je Datei.
- Text wird angehängt, lässt sich ändern und kopieren.
- Erkennt 25 europäische Sprachen automatisch, darunter Deutsch und Englisch, mit Satzzeichen.
- Fünf Schritte mit gemessener Dauer: aufnehmen, übertragen, Ton aufbereiten, Sprache erkennen, Text ausgeben.
- Gemeinsamer Verlauf mit Text und Protokoll, filterbar nach Person. Alle mit Zugang sehen alles, löschen kann jeder nur die eigenen Aufnahmen.
- Anmeldung mit gemeinsamem Passwort und eigenem Namen. Der Name ordnet zu, er ist kein Schutz.
- Gespeichert werden Text, Zeiten und Name (SQLite, tägliche Sicherung, 30 Tage). Audio bleibt im Arbeitsspeicher.

## Lokal testen

```
git clone https://github.com/svenwillrich-hub/speakling.git
```

Docker Desktop starten, dann `start.bat` (ohne Windows: `docker compose up -d --build --wait`). Der erste Start lädt das Modell, rund 660 MB. Adresse: http://localhost:8091, Passwort: `lokal`, Name frei wählbar. Anhalten mit `stop.bat`. Der lokale Verlauf ist von dem auf dem Server getrennt.

## Auf den Server

Einmalig:

1. DNS-Eintrag (A) für die Subdomain auf den Server.
2. Datei `.deploy.env` neben dieser README (nicht in Git):
   ```
   SSH_HOST=root@dein-server
   SSH_KEY=~/.ssh/dein-schluessel
   DOMAIN=speakling.example.com
   ```
3. `py -3 scripts/deploy.py zugang` fragt nach dem Passwort.

Danach jedes Mal `release.bat`: committen, zu GitHub, bauen, testen, live schalten. Ohne Rückfragen: committen, dann `py -3 scripts/deploy.py live`. Antwortet die neue Fassung nicht, läuft die vorherige weiter. Von Hand zurück: `py -3 scripts/deploy.py zurueck`.

## Nächste Schritte

Eigenes Wörterbuch, Textglättung per LLM, danach Hotkey am PC.

## Technik

Python (FastAPI), Browser ohne Framework. Schrift: Geist (OFL, liegt in `app/static/fonts`). Modell: [Parakeet TDT 0.6B V3](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3) von NVIDIA (CC BY 4.0), als [ONNX-Fassung](https://huggingface.co/istupakov/parakeet-tdt-0.6b-v3-onnx).
