# Speakling

Aufnehmen, sprechen, Text bekommen. Läuft komplett auf dem eigenen Rechner oder Server, ohne Cloud-Dienst.

## Was Version 1 kann

- Aufnahme per Knopf oder Leertaste, Esc verwirft. Bis 10 Minuten am Stück.
- Text wird angehängt, lässt sich ändern und kopieren.
- Erkennt 25 europäische Sprachen automatisch, darunter Deutsch und Englisch, mit Satzzeichen.
- Zugang mit Passwort. Audio wird nur im Arbeitsspeicher verarbeitet, nichts wird gespeichert.

## Lokal testen

Docker Desktop starten, dann `start.bat`. Adresse: http://localhost:8091, Passwort: `lokal`. Anhalten mit `stop.bat`.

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

Danach jedes Mal `release.bat`: committen, zu GitHub, bauen, testen, live schalten. Antwortet die neue Fassung nicht, läuft die vorherige weiter. Von Hand zurück: `py -3 scripts/deploy.py zurueck`.

## Nächste Schritte

Textglättung per LLM, eigenes Wörterbuch, Verlauf, danach Hotkey am PC.

## Technik

Python (FastAPI), Browser ohne Framework. Modell: [Parakeet TDT 0.6B V3](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3) von NVIDIA (CC BY 4.0), als [ONNX-Fassung](https://huggingface.co/istupakov/parakeet-tdt-0.6b-v3-onnx).
