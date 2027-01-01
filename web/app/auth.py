"""Anmeldung mit Namen und eigenem Passwort: signiertes Cookie, Bremse gegen Durchprobieren.

Das gemeinsame Passwort (SPEAKLING_PASSWORD) ist nur die Einladung: Damit meldet sich an, wer noch kein eigenes hat.
Bis zum eigenen Passwort lässt sich aufnehmen, der Verlauf bleibt zu. Danach gilt für diesen Namen nur noch das eigene.
"""
import base64
import binascii
import hashlib
import hmac
import secrets
import sys
import time

from . import config, store

COOKIE = "speakling"
DAUER = 30 * 24 * 3600
FENSTER, VERSUCHE = 15 * 60, 10
MINDESTENS = 10  # Zeichen für ein eigenes Passwort
_fehler: dict[str, list[float]] = {}


def _scrypt(passwort: str, salz: bytes) -> bytes:
    return hashlib.scrypt(passwort.encode(), salt=salz, n=2**14, r=8, p=1)


def verschluesseln(passwort: str) -> str:
    salz = secrets.token_bytes(16)
    return f"{salz.hex()}${_scrypt(passwort, salz).hex()}"


def _stimmt(eingabe: str, gespeichert: str) -> bool:
    salz, _, soll = gespeichert.partition("$")
    return hmac.compare_digest(_scrypt(eingabe, bytes.fromhex(salz)).hex(), soll)


_NIEMAND = verschluesseln(secrets.token_hex(16))


def _signatur(inhalt: str, eigenes: str | None = None) -> str:
    # Das Passwort steckt im Schlüssel: Ein neues Passwort meldet alle Geräte ab, auch das erste eigene.
    schluessel = hashlib.sha256(f"{config.SECRET}\0{eigenes or config.PASSWORD}".encode()).digest()
    return hmac.new(schluessel, inhalt.encode(), hashlib.sha256).hexdigest()


def cookie_wert(name: str) -> str:
    inhalt = f"{base64.urlsafe_b64encode(name.encode()).decode()}.{int(time.time()) + DAUER}"
    return f"{inhalt}.{_signatur(inhalt, store.passwort(name))}"


def alt(wert: str) -> bool:
    """Älter als ein Tag: Zeit für ein frisches Cookie. So bleibt angemeldet, wer Speakling benutzt."""
    return int(wert.split(".")[1]) < time.time() + DAUER - 24 * 3600


def person(wert: str | None) -> tuple[str, bool] | None:
    """Name aus einem gültigen Cookie und ob er durch ein eigenes Passwort geschützt ist, sonst None."""
    inhalt, _, sig = (wert or "").rpartition(".")
    if not inhalt.isascii() or not sig.isascii():
        return None
    teil, _, ablauf = inhalt.partition(".")
    try:
        name = base64.urlsafe_b64decode(teil).decode()
        gueltig = int(ablauf) > time.time()
    except (ValueError, binascii.Error):
        return None
    eigenes = store.passwort(name)
    return (name, bool(eigenes)) if hmac.compare_digest(sig, _signatur(inhalt, eigenes)) and gueltig else None


def gesperrt(ip: str) -> bool:
    jetzt = time.time()
    for k in [k for k, v in _fehler.items() if v[-1] < jetzt - FENSTER]:
        del _fehler[k]
    return len([t for t in _fehler.get(ip, []) if t > jetzt - FENSTER]) >= VERSUCHE


def passwort_ok(name: str, eingabe: str, ip: str) -> bool:
    eigenes = store.passwort(name)
    stimmt = _stimmt(eingabe, eigenes or _NIEMAND)  # immer rechnen, sonst verriete die Dauer, wer ein Konto hat
    if not eigenes:
        stimmt = hmac.compare_digest(eingabe.encode(), config.PASSWORD.encode())
    if stimmt:
        _fehler.pop(ip, None)
    else:
        _fehler.setdefault(ip, []).append(time.time())
    return stimmt


def ist_einladung(passwort: str) -> bool:
    return hmac.compare_digest(passwort.encode(), config.PASSWORD.encode())


def neuer_schluessel() -> tuple[str, str]:
    """Zugang für KI-Assistenten: einmal im Klartext zum Kopieren, gespeichert wird nur der Abdruck."""
    wert = secrets.token_urlsafe(32)
    return wert, abdruck(wert)


def abdruck(schluessel: str) -> str:
    return hashlib.sha256(schluessel.encode()).hexdigest()  # zufällig und lang, braucht kein Salz


if __name__ == "__main__":  # Passwort vergessen: docker compose exec app python -m app.auth zuruecksetzen "Name"
    if len(sys.argv) != 3 or sys.argv[1] != "zuruecksetzen":
        raise SystemExit('So: python -m app.auth zuruecksetzen "Name"')
    if not store.konto_loeschen(sys.argv[2]):
        raise SystemExit("Diese Person hat kein eigenes Passwort.")
    print("Zurückgesetzt. Die nächste Anmeldung geht mit dem gemeinsamen Passwort und legt ein neues eigenes fest.")
