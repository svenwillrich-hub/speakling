"""Einstellungen aus der Umgebung."""
import os

PASSWORD = os.environ.get("SPEAKLING_PASSWORD", "")
SECRET = os.environ.get("SPEAKLING_SECRET", "")
PUBLIC_URL = os.environ.get("PUBLIC_URL", "http://localhost:8091")
VERSION = os.environ.get("VERSION", "lokal")
MODEL_DIR = os.environ.get("MODEL_DIR", "/models/parakeet-v3")
VOICE_MODEL = os.environ.get("VOICE_MODEL", "/models/stimmen.onnx")  # leer = Stimmen nicht unterscheiden
DATA_DIR = os.environ.get("DATA_DIR", "/data")
# Glätten: ohne Schlüssel abgeschaltet. Jeder Dienst mit der Schnittstelle von Anthropic passt, auch ein eigener.
POLISH_KEY = os.environ.get("ANTHROPIC_API_KEY", "").strip()
POLISH_URL = os.environ.get("POLISH_URL") or "https://api.anthropic.com"
POLISH_MODEL = os.environ.get("POLISH_MODEL") or "claude-haiku-5-5"
MCP_KEY = os.environ.get("MCP_KEY", "").strip()  # Zugang für KI-Assistenten unter /mcp, ohne Schlüssel abgeschaltet
TIMEZONE = os.environ.get("TIMEZONE") or "Europe/Berlin"  # für Tage und Uhrzeiten unter /mcp
THREADS = int(os.environ.get("THREADS", "0"))  # 0 = alle Kerne

MAX_BYTES = 50 * 1024 * 1024
MAX_IMAGE = 5 * 1024 * 1024  # je Bild in einer Notiz
MAX_SECONDS = 30 * 60  # je Datei
RECORD_SECONDS = 10 * 60  # Aufnahme im Browser
HTTPS = PUBLIC_URL.startswith("https://")


def pruefen():
    """Auf HTTPS (also öffentlich) nie mit kurzen Geheimnissen starten."""
    if not PASSWORD or not SECRET:
        raise SystemExit("SPEAKLING_PASSWORD und SPEAKLING_SECRET müssen gesetzt sein.")
    if HTTPS and (len(PASSWORD) < 12 or len(SECRET) < 32):
        raise SystemExit("Öffentlich nur mit Passwort ab 12 und SPEAKLING_SECRET ab 32 Zeichen.")
    if HTTPS and MCP_KEY and len(MCP_KEY) < 24:
        raise SystemExit("MCP_KEY braucht öffentlich mindestens 24 Zeichen.")
