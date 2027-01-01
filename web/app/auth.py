"""Anmeldung mit Namen und Passwort: signiertes Cookie, Bremse gegen Durchprobieren.

Konten legt ein Administrator an. Er vergibt auch Passwörter und kann vergebene wieder ansehen, bis die Person ihr eigenes festlegt.
SPEAKLING_PASSWORD gilt nur auf einem neuen Server ohne Konten: Wer sich damit zuerst anmeldet, wird Administrator.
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
MINDESTENS = 10  # Zeichen für ein neues Passwort
_fehler: dict[str, list[float]] = {}


def _scrypt(passwort: str, salz: bytes) -> bytes:
    return hashlib.scrypt(passwort.encode(), salt=salz, n=2**14, r=8, p=1)


def verschluesseln(passwort: str) -> str:
    salz = secrets.token_bytes(16)
    return f"{salz.hex()}${_scrypt(passwort, salz).hex()}"


def stimmt(eingabe: str, gespeichert: str) -> bool:
    salz, _, soll = gespeichert.partition("$")
    return hmac.compare_digest(_scrypt(eingabe, bytes.fromhex(salz)).hex(), soll)


_NIEMAND = verschluesseln(secrets.token_hex(16))


def _signatur(inhalt: str, passwort: str) -> str:
    # Das Passwort steckt im Schlüssel: Ein neues Passwort meldet alle Geräte ab.
    schluessel = hashlib.sha256(f"{config.SECRET}\0{passwort}".encode()).digest()
    return hmac.new(schluessel, inhalt.encode(), hashlib.sha256).hexdigest()


def cookie_wert(name: str) -> str:
    inhalt = f"{base64.urlsafe_b64encode(name.encode()).decode()}.{int(time.time()) + DAUER}"
    return f"{inhalt}.{_signatur(inhalt, store.passwort(name))}"


def alt(wert: str) -> bool:
    """Älter als ein Tag: Zeit für ein frisches Cookie. So bleibt angemeldet, wer Speakling benutzt."""
    return int(wert.split(".")[1]) < time.time() + DAUER - 24 * 3600


def person(wert: str | None) -> str | None:
    """Name aus einem gültigen Cookie, sonst None."""
    inhalt, _, sig = (wert or "").rpartition(".")
    if not inhalt.isascii() or not sig.isascii():
        return None
    teil, _, ablauf = inhalt.partition(".")
    try:
        name = base64.urlsafe_b64decode(teil).decode()
        gueltig = int(ablauf) > time.time()
    except (ValueError, binascii.Error):
        return None
    passwort = store.passwort(name)
    return name if passwort and gueltig and hmac.compare_digest(sig, _signatur(inhalt, passwort)) else None


def gesperrt(ip: str) -> bool:
    jetzt = time.time()
    for k in [k for k, v in _fehler.items() if v[-1] < jetzt - FENSTER]:
        del _fehler[k]
    return len([t for t in _fehler.get(ip, []) if t > jetzt - FENSTER]) >= VERSUCHE


def passwort_ok(name: str, eingabe: str, ip: str) -> bool:
    gespeichert = store.passwort(name)
    ok = stimmt(eingabe, gespeichert or _NIEMAND)  # immer rechnen, sonst verriete die Dauer, wer ein Konto hat
    if not gespeichert:
        ok = hmac.compare_digest(eingabe.encode(), config.PASSWORD.encode()) and store.erste_person(name, verschluesseln(eingabe))
    if ok:
        _fehler.pop(ip, None)
    else:
        _fehler.setdefault(ip, []).append(time.time())
    return ok


def zufallspasswort() -> str:
    """Gut abzutippen: ohne Zeichen, die sich ähnlich sehen."""
    return "-".join("".join(secrets.choice("abcdefghjkmnpqrstuvwxyz23456789") for _ in range(4)) for _ in range(3))


def _strom(salz: bytes, laenge: int) -> bytes:
    return hashlib.shake_256(b"vergeben\0" + hashlib.sha256(config.SECRET.encode()).digest() + salz).digest(laenge)


def verschliessen(passwort: str) -> str:
    """Vergebene Passwörter, lesbar nur mit dem Geheimnis des Servers. Eine Kopie der Datenbank allein verrät sie nicht."""
    daten, salz = passwort.encode(), secrets.token_bytes(16)
    return f"{salz.hex()}${bytes(a ^ b for a, b in zip(daten, _strom(salz, len(daten)))).hex()}"


def oeffnen(verschlossen: str) -> str:
    salz, _, rest = verschlossen.partition("$")
    daten = bytes.fromhex(rest)
    return bytes(a ^ b for a, b in zip(daten, _strom(bytes.fromhex(salz), len(daten)))).decode(errors="replace")


def neuer_schluessel() -> tuple[str, str]:
    """Zugang für KI-Assistenten: einmal im Klartext zum Kopieren, gespeichert wird nur der Abdruck."""
    wert = secrets.token_urlsafe(32)
    return wert, abdruck(wert)


def abdruck(schluessel: str) -> str:
    return hashlib.sha256(schluessel.encode()).hexdigest()  # zufällig und lang, braucht kein Salz


if __name__ == "__main__":  # Auf dem Server, aufgerufen von deploy.py
    was, name = sys.argv[1:] if len(sys.argv) == 3 else ("", "")
    if was == "admin":
        if not store.admin_setzen(name, True):
            raise SystemExit(f"{name} hat noch kein Passwort. Setz zuerst eins in der Nutzerverwaltung.")
        print(f"{name} ist jetzt Administrator.")
    elif was == "passwort":
        neu = zufallspasswort()
        if not store.passwort_vergeben(name, verschluesseln(neu), verschliessen(neu)):
            raise SystemExit(f"{name} gibt es nicht.")
        print(f"Neues Passwort für {name}: {neu}")
    else:
        raise SystemExit('So: python -m app.auth admin|passwort "Name"')
