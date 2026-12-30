# Speakling

Record, speak, get text. Runs entirely on your own computer or server, with no cloud service involved. The interface is in German.

## What it does

- **Record:** press the button or the space bar, press again to stop, Esc discards. Up to 10 minutes at a time.
- **Audio files:** drag them into the window, paste them or pick them, several at once if you like. Works with WhatsApp voice messages (OPUS), MP3, M4A, WAV and videos, up to 30 minutes and 50 MB per file.
- **Text:** new text is appended; edit and copy it right there.
- **Languages:** detects 25 European languages automatically, including German and English, and adds punctuation.
- **Timing:** shows five steps with their measured duration: record, upload, prepare audio, recognize speech, output text. The history shows the average per step and which one takes longest; all timings can be exported as CSV.
- **Shared history:** every transcript with its timing log, filterable by person. Everyone with access sees everything, but can only delete their own entries.

## Windows app

A small tray app that lets you dictate into any window. It uses the same server, so everything shows up in the shared history.

| Shortcut | What it does |
|---|---|
| hold `Ctrl` + `Win` | record while held, then insert the text into the active window |
| press `Ctrl` + `Win` twice | keep recording until you press it once more |
| `Win` + `Alt` + `M` | start and stop notes: records the computer's sound and your microphone; the text grows in the history as you go |

Shortcuts and behaviour can be changed in the settings, along with the microphone, the sources for notes and starting with Windows.

To build it, run `windows\build.bat`. It builds in Docker, copies `Speakling.exe` to `%LOCALAPPDATA%\Programs\Speakling` and starts it. Nothing else has to be installed on Windows 10 or 11. On first start, enter the address of your server, your name and the shared password.

The app listens to the keyboard only to recognise its shortcuts. Before recording a conversation, get the consent of everyone involved; in many countries it is illegal otherwise.

## Access and data

- Everyone signs in with one shared password and a name of their choice. The name labels recordings; it does not protect them.
- Text, timings, names and the names of uploaded files are stored in SQLite, with a daily backup kept for 30 days.
- Audio is processed in memory and never stored.

## Run it locally

You need Docker.

```
git clone https://github.com/svenwillrich-hub/speakling.git
cd speakling
docker compose up -d --build --wait
```

On Windows, `start.bat` does the last step and `stop.bat` stops it. The first build downloads the speech model, about 660 MB.

Then open http://localhost:8091 and sign in with the password `lokal` and any name. The local history is separate from the one on a server.

## Run it on a server

`docker-compose.prod.yml` expects a Traefik with the network `traefik-proxy` and the certificate resolver `mytlschallenge`. `scripts/deploy.py` rolls out over SSH. A server with 2 vCPUs and 8 GB of RAM is enough; the app itself uses about 1.2 GB.

Once:

1. Point a DNS record at your server.
2. Create `.deploy.env` next to this file (it is ignored by Git):
   ```
   SSH_HOST=root@your-server
   SSH_KEY=~/.ssh/your-key
   DOMAIN=speakling.example.com
   ```
3. Run `python scripts/deploy.py zugang` and enter the shared password (12+ characters).

From then on:

| Command | What it does |
|---|---|
| `python scripts/deploy.py live` | push `main` to GitHub, build, test and switch over |
| `python scripts/deploy.py pruefen` | show the state of the server |
| `python scripts/deploy.py zurueck` | go back to the previous version |

If the new version does not respond, the previous one is started again. On Windows, `release.bat` commits, asks for confirmation and then does the same as `live`.

## Next

A custom dictionary for names and technical terms, then text cleanup with an LLM.

## Structure

| Folder | Content |
|---|---|
| `web/` | server and website |
| `windows/` | Windows app |
| `scripts/` | rollout |

## Contributors

- [Dr. Sven-Erik Willrich](https://github.com/svenwillrich-hub)
- [Lars-Oliver Willrich](https://github.com/larswillrich)

## Built with

Server: Python, FastAPI, ONNX Runtime and plain JavaScript. Windows app: C# on .NET Framework 4.8 with NAudio (MIT). Speech model: [Parakeet TDT 0.6B V3](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3) by NVIDIA (CC BY 4.0), used in this [ONNX version](https://huggingface.co/istupakov/parakeet-tdt-0.6b-v3-onnx). Font: Geist (OFL). Structure and conventions: `AGENTS.md` (German).
