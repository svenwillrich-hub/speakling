"""Anmeldung mit gemeinsamem Passwort und eigenem Namen: signiertes Cookie, Bremse gegen Durchprobieren.

Der Name ordnet Aufnahmen zu, er ist kein Schutz: Wer das Passwort kennt, kann jeden Namen angeben.
"""
import base64
import binascii
import hashlib
import hmac
import time

from . import config

COOKIE = "speakling"
DAUER = 30 * 24 * 3600
FENSTER, VERSUCHE = 15 * 60, 10
_fehler: dict[str, list[float]] = {}


def _signatur(inhalt: str) -> str:
    # Das Passwort steckt im Schlüssel: Ein neues Passwort meldet alle Geräte ab.
    schluessel = hashlib.sha256(f"{config.SECRET}\0{config.PASSWORD}".encode()).digest()
    return hmac.new(schluessel, inhalt.encode(), hashlib.sha256).hexdigest()


def cookie_wert(name: str) -> str:
    inhalt = f"{base64.urlsafe_b64encode(name.encode()).decode()}.{int(time.time()) + DAUER}"
    return f"{inhalt}.{_signatur(inhalt)}"


def alt(wert: str) -> bool:
    """Älter als ein Tag: Zeit für ein frisches Cookie. So bleibt angemeldet, wer Speakling benutzt."""
    return int(wert.split(".")[1]) < time.time() + DAUER - 24 * 3600


def person(wert: str | None) -> str | None:
    """Name aus einem gültigen Cookie, sonst None."""
    inhalt, _, sig = (wert or "").rpartition(".")
    if not inhalt.isascii() or not sig.isascii() or not hmac.compare_digest(sig, _signatur(inhalt)):
        return None
    name, _, ablauf = inhalt.partition(".")
    try:
        return base64.urlsafe_b64decode(name).decode() if int(ablauf) > time.time() else None
    except (ValueError, binascii.Error):
        return None


def gesperrt(ip: str) -> bool:
    jetzt = time.time()
    for k in [k for k, v in _fehler.items() if v[-1] < jetzt - FENSTER]:
        del _fehler[k]
    return len([t for t in _fehler.get(ip, []) if t > jetzt - FENSTER]) >= VERSUCHE


def passwort_ok(eingabe: str, ip: str) -> bool:
    if hmac.compare_digest(eingabe.encode(), config.PASSWORD.encode()):
        _fehler.pop(ip, None)
        return True
    _fehler.setdefault(ip, []).append(time.time())
    return False
