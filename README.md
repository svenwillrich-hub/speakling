# Speakling

Record, speak, get text. Speech recognition runs entirely on your own computer or server. Optional text cleanup uses the Claude API and only ever sends text, never audio. The interface is in German.

## What it does

- **Record:** press the button or the space bar, press again to stop, Esc discards. Up to 10 minutes at a time.
- **Audio files:** drag them into the window, paste them or pick them, several at once if you like. Works with WhatsApp voice messages (OPUS), MP3, M4A, WAV and videos, up to 30 minutes and 50 MB per file.
- **Recording view:** the microphone fills the screen, on the phone too, and grows and ripples with your voice. After you stop you watch the text take shape and copy it with one tap. Turn on "Live mitlesen" to see a preview while you speak; the stored text always comes from the whole recording.
- **Personal notes:** add your own notes to any recording, with pictures from the clipboard. They save themselves.
- **Languages:** detects 25 European languages automatically, including German and English, and adds punctuation.
- **Cleanup (optional):** removes filler words, repetitions and slips of the tongue and fixes punctuation. Can be switched off in the app and on the website. The original stays in the history, and if cleanup fails you get the original text.
- **Summaries:** with cleanup on, notes get a short summary with decisions and next steps as soon as they end. For older ones, press a button.
- **Dictionary:** your own names and technical terms. They are corrected even without cleanup, including words that merely sound alike, as long as no normal word is affected. `Hostinger = Haustinger` adds a fixed replacement.
- **Timing:** shows six steps with their measured duration: record, upload, prepare audio, recognize speech, clean up text, output text. Every recording keeps its own.
- **Statistics:** minutes of audio, words and recordings per day as a chart, processing time per step over time, which step takes longest, the longest waits and the tokens used, for 7, 30 or 90 days or everything. Each recording also shows its times next to your average. Administrators can switch to the totals of everyone, with the share of each person. Can be exported as CSV.
- **Private history:** every transcript with its timing log, visible only to you, with full-text search. With cleanup on, each entry gets a short name. Deleting can be undone for a few seconds.

## Windows app

A small tray app that lets you dictate into any window. It uses the same server, so everything shows up in your history.

| Shortcut | What it does |
|---|---|
| hold `Ctrl` + `Win` | record while held, then insert the text into the active window |
| press `Ctrl` + `Win` twice | keep recording until you press it once more |
| `Win` + `Alt` + `M` | start and stop notes: records the computer's sound and your microphone; the conversation appears live in a small window, in paragraphs with time and speaker, and grows in the history as you go |
| `Win` + `Alt` + `V` | insert the last text once more |
| `Win` + `Alt` + `W` | add the selected word to your dictionary |
| `Esc` while dictating | discard |

Short tones mark start and end, and other sound on the computer is muted while you dictate. If the microphone delivers nothing at all, the indicator says so right away. When another app uses microphone and speakers at the same time, Speakling takes it for a call and offers to take notes; they end with the call. It never starts on its own. All of this can be switched off.

While recording, a small indicator sits at the bottom of the screen. Long recordings shrink it to a dot and the time; point at it to see the buttons. Drag it anywhere, double-click to reset it.

While a dictation is being processed, point at the indicator to see which step is running, for how many seconds, and, if it is slower than usual, why. Click to keep these details open, click again to close them. Both can be switched off in the settings.

Longer dictations are recognized in the pauses while you are still speaking, so little is left to do when you let go. The live transcript of notes opens on the right edge of the screen at full height.

Notes keep microphone and computer sound apart: the microphone is you, voices in the computer sound become "Person 1", "Person 2" and so on. Click a name to change it everywhere in that conversation, live or later on the website. With cleanup on, Claude looks for names that come up in the conversation once the notes end; its guesses carry a question mark until you confirm them. Several people sharing your microphone are not told apart.

Shortcuts and behaviour can be changed in the settings, along with the microphone, the sources for notes and starting with Windows.

**Download [`Speakling.exe`](https://github.com/svenwillrich-hub/speakling/raw/main/Speakling.exe) and double-click it.** It sets itself up in `%LOCALAPPDATA%\Programs\Speakling`, adds a start menu entry and runs from there; opening a newer file updates it. Nothing else has to be installed on Windows 10 or 11. The file is not signed, so Windows may warn you the first time.

To build it yourself, run `windows\build.bat`. It builds in Docker, puts `Speakling.exe` into the main folder and starts it. On first start, enter the address of your server, your name and your password.

The app listens to the keyboard only to recognise its shortcuts. Before recording a conversation, get the consent of everyone involved; in many countries it is illegal otherwise.

## Mac app

The same app for the Mac (macOS 14.2 or later), living in the menu bar. It does what the Windows app does and shares its history.

| Shortcut | What it does |
|---|---|
| hold `Control` + `Option` | record while held, then insert the text into the active window |
| press `Control` + `Option` twice | keep recording until you press it once more |
| `Option` + `Command` + `M` | start and stop notes |
| `Control` + `Command` + `V` | insert the last text once more |
| `Control` + `Command` + `W` | add the selected word to your dictionary |
| `Esc` while dictating | discard |

Any of them can be changed in the settings, `Fn` alone works too. If `Fn` also opens the emoji picker, set it to "Do Nothing" in System Settings, Keyboard.

There is no download yet, you build it yourself. This needs Apple's Command Line Tools (`xcode-select --install`), not Xcode:

```
mac/build.sh
```

It runs the tests, puts `Speakling.app` into `~/Applications` and starts it. On first start, enter the address of your server, your name and your password. The settings then list what macOS wants you to allow:

- **Microphone**, to record.
- **Accessibility**, for the shortcuts and to insert the text. As on Windows, the app listens to the keyboard only to recognise its shortcuts.
- **Paste from other apps**, only if your macOS asks for it, to put your previous clipboard back after inserting. Without it, the dictated text stays on the clipboard.
- **System audio**, asked for when you first start notes. No driver and no screen recording needed.

macOS ties these permissions to the signature, so an unsigned build asks again after every update. With a certificate of your own they stay: run `mac/signatur.sh` once to create one that is only valid on your Mac; `build.sh` then uses it. Notes leave out what your speakers play into your microphone by comparing the text; with a headset this works best.

## Coming from Wispr Flow

`python3 scripts/wispr_import.py` copies your meetings (transcript, speakers, summary) and your dictionary from Wispr Flow on this Mac into your history. It only reads Wispr's files and can be run again without creating duplicates; `--zeigen` just counts. The texts go to your Speakling server, so make sure it is one you trust.

## MCP

A built-in MCP server lets AI assistants such as Claude read the history. It is read-only.

| Tool | What it does |
|---|---|
| `list_recordings` | search dictations, notes and files by words, kind, source and date |
| `get_recording` | read one in full, notes with time and speaker, plus summary and personal notes |
| `get_image` | fetch a picture from the personal notes |
| `get_statistics` | recordings, words, minutes, speaking speed, waiting time, duration per step, tokens; also by day, week, month, kind or source |
| `get_dictionary` | your dictionary |

Create your key on the website under "Konto"; it is shown once. For Claude Code:

```
claude mcp add --transport http speakling https://your-address/mcp --header "Authorization: Bearer your-key"
```

Your key opens only your own history, including your personal notes and pictures. What an assistant reads goes to its provider. Days and times use `TIMEZONE` (default `Europe/Berlin`).

## Access and data

- Everyone has their own account and password, and sees only their own recordings, notes and dictionary. There is no shared password.
- Whoever runs the server can technically read its database. Use a server you trust.
- Administrators manage users on the website: add and delete people (with all their recordings), set new passwords for anyone, and make others administrators. They see names and numbers there, never texts, but whoever can set a password can also sign in with it. A password given by an administrator can be shown again until the person sets their own under "Konto". Daily backups keep deleted data for up to 30 days.
- Forgot your password? An administrator sets a new one. If no administrator can sign in anymore, run `python scripts/deploy.py vergessen "Name"`; it prints a new password.
- Text, timings, names and the names of uploaded files are stored in SQLite, with a daily backup kept for 30 days.
- Personal notes and their pictures are stored there too. After you delete a recording, its notes disappear within a day and unused pictures within two.
- Audio is processed in memory, never stored and never leaves your server.
- Voices are told apart on your server. The voice profiles exist only in the memory of the apps while notes are running and are never saved.
- With cleanup switched on, the recognized text (including notes, for their short names, summaries and the names of speakers) and your dictionary are sent to Anthropic. Without an API key on the server, cleanup sends nothing.
- AI assistants can read your history only if you create an MCP key and give it to them (see [MCP](#mcp)).

## Run it locally

You need Docker.

```
git clone https://github.com/svenwillrich-hub/speakling.git
cd speakling
docker compose up -d --build --wait
```

On Windows, `start.bat` does the last step and `stop.bat` stops it. The first build downloads the speech model, about 660 MB.

For cleanup, put `ANTHROPIC_API_KEY=...` into a file named `.env` next to this one (ignored by Git).

Then open http://localhost:8091 and sign in with the password `lokal` and any name. That first account is the administrator. The local history is separate from the one on a server.

## Run it on a server

`docker-compose.prod.yml` expects a Traefik with the network `traefik-proxy` and the certificate resolver `mytlschallenge`. `scripts/deploy.py` rolls out over SSH. A server with 2 vCPUs and 8 GB of RAM is enough; the app itself uses about 1.5 GB. The speech model stays in memory: the container never swaps, and when idle it runs once every few minutes, so the first dictation after a break is as fast as any other.

Once:

1. Point a DNS record at your server.
2. Create `.deploy.env` next to this file (it is ignored by Git):
   ```
   SSH_HOST=root@your-server
   SSH_KEY=~/.ssh/your-key
   DOMAIN=speakling.example.com
   ```
3. Run `python scripts/deploy.py zugang` and enter a password (12+ characters) for the very first sign-in. Whoever signs in with it first becomes the administrator and creates all other accounts on the website; after that it no longer works.

4. Optional: run `python scripts/deploy.py glaetten` and enter an API key from [platform.claude.com](https://platform.claude.com) to enable cleanup. `POLISH_MODEL` and `POLISH_URL` in the `.env` on the server switch the model (default `claude-haiku-5-5`) or point to your own server with an Anthropic-compatible API.

From then on:

| Command | What it does |
|---|---|
| `python scripts/deploy.py live` | push `main` to GitHub, build, test and switch over |
| `python scripts/deploy.py pruefen` | show the state of the server |
| `python scripts/deploy.py zurueck` | go back to the previous version |
| `python scripts/deploy.py vergessen "Name"` | set a new password if no administrator can sign in |
| `python scripts/deploy.py admin "Name"` | make someone an administrator |

If the new version does not respond, the previous one is started again. On Windows, `release.bat` commits, asks for confirmation and then does the same as `live`.

## Structure

| Folder | Content |
|---|---|
| `web/` | server and website |
| `windows/` | Windows app |
| `mac/` | Mac app |
| `scripts/` | rollout, comparison of the two apps, import |

Both apps are meant to do the same. `python scripts/gleichstand.py` compares their settings, texts, thresholds and features, writes the overview `funktionen.html` and fails if something is missing on one side. Rolling out runs the same check.

## Contributors

- [Dr. Sven-Erik Willrich](https://github.com/svenwillrich-hub)
- [Lars-Oliver Willrich](https://github.com/larswillrich)

## Built with

Server: Python, FastAPI, ONNX Runtime and plain JavaScript. Windows app: C# on .NET Framework 4.8 with NAudio (MIT). Mac app: Swift with AppKit, SwiftUI and CoreAudio. Speech model: [Parakeet TDT 0.6B V3](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3) by NVIDIA (CC BY 4.0). Voices: [WeSpeaker ResNet34](https://huggingface.co/Wespeaker/wespeaker-voxceleb-resnet34-LM) (CC BY 4.0). The speech model is used in this [ONNX version](https://huggingface.co/istupakov/parakeet-tdt-0.6b-v3-onnx). Font: Geist (OFL). Structure and conventions: `AGENTS.md` (German).
