"""Anmeldung mit einem Passwort: signiertes Cookie, Bremse gegen Durchprobieren."""
import hashlib
import hmac
import time

from . import config

COOKIE = "speakling"
DAUER = 30 * 24 * 3600
FENSTER, VERSUCHE = 15 * 60, 10
_fehler: dict[str, list[float]] = {}


def _signatur(ablauf: str) -> str:
    # Das Passwort steckt im Schlüssel: Ein neues Passwort meldet alle Geräte ab.
    schluessel = hashlib.sha256(f"{config.SECRET}\0{config.PASSWORD}".encode()).digest()
    return hmac.new(schluessel, ablauf.encode(), hashlib.sha256).hexdigest()


def cookie_wert() -> str:
    ablauf = str(int(time.time()) + DAUER)
    return f"{ablauf}.{_signatur(ablauf)}"


def gueltig(wert: str | None) -> bool:
    ablauf, _, sig = (wert or "").partition(".")
    if not (ablauf.isascii() and ablauf.isdigit() and sig.isascii()):
        return False
    return hmac.compare_digest(sig, _signatur(ablauf)) and int(ablauf) > time.time()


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
