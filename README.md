# Speakling

Aufnehmen, sprechen, Text bekommen. Läuft komplett auf dem eigenen Rechner oder Server, ohne Cloud-Dienst.

## Was es kann

- Aufnahme per Knopf oder Leertaste, Esc verwirft. Bis 10 Minuten am Stück.
- Text wird angehängt, lässt sich ändern und kopieren.
- Erkennt 25 europäische Sprachen automatisch, darunter Deutsch und Englisch, mit Satzzeichen.
- Fünf Schritte mit gemessener Dauer: aufnehmen, übertragen, Ton aufbereiten, Sprache erkennen, Text ausgeben.
- Verlauf mit Text und Protokoll. Er liegt nur im eigenen Browser, höchstens 200 Aufnahmen.
- Zugang mit Passwort. Der Server verarbeitet Audio nur im Arbeitsspeicher und speichert nichts.

## Lokal testen

```
git clone https://github.com/svenwillrich-hub/speakling.git
```

Docker Desktop starten, dann `start.bat` (ohne Windows: `docker compose up -d --build --wait`). Der erste Start lädt das Modell, rund 660 MB. Adresse: http://localhost:8091, Passwort: `lokal`. Anhalten mit `stop.bat`.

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

Eigenes Wörterbuch, Textglättung per LLM, danach Hotkey am PC.

## Technik

Python (FastAPI), Browser ohne Framework. Schrift: Geist (OFL, liegt in `app/static/fonts`). Modell: [Parakeet TDT 0.6B V3](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3) von NVIDIA (CC BY 4.0), als [ONNX-Fassung](https://huggingface.co/istupakov/parakeet-tdt-0.6b-v3-onnx).
