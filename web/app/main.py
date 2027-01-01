"""Speakling: aufnehmen, umwandeln, Text zurückgeben. Gespeichert werden Text, Zeiten und eigene Notizen, nie Audio."""
import asyncio
import csv
import io
import json
import logging
import time
from contextlib import asynccontextmanager
from datetime import datetime, timezone
from pathlib import Path
from typing import Annotated, Literal

from fastapi import BackgroundTasks, Depends, FastAPI, HTTPException, Query, Request, Response
from fastapi.concurrency import run_in_threadpool
from fastapi.responses import FileResponse, StreamingResponse
from fastapi.staticfiles import StaticFiles
from pydantic import BaseModel, Field, field_validator

from . import audio, auth, config, mcp, polish, speech, store, terms, usage

log = logging.getLogger("uvicorn.error")
STATIC = Path(__file__).parent / "static"
MAX_WARTEND = 4
WACH = 5 * 60  # Sekunden ohne Aufnahme, dann hält ein Leerlauf das Modell wach
QUELLEN = {"windows": "Windows-App", "mac": "Mac-App"}  # sonst Website
_laufend = 0


async def taeglich_sichern():
    while True:
        try:
            await run_in_threadpool(store.aufraeumen)
            await run_in_threadpool(store.sichern)
        except Exception:
            log.exception("Sicherung fehlgeschlagen")
        await asyncio.sleep(24 * 3600)


async def wachhalten():
    """Damit auch die erste Aufnahme am Morgen schnell ist. Kostet alle fünf Minuten weniger als eine Sekunde Rechenzeit."""
    while True:
        await asyncio.sleep(60)
        try:
            await run_in_threadpool(speech.aufwaermen, WACH)
        except Exception:
            log.exception("Wachhalten fehlgeschlagen")


async def benennen(nummer: int, text: str, zeilen: list[dict] | None = None, person: str = "", gespraech: bool = False):
    """Läuft nach dem Speichern, damit niemand auf Namen und Zusammenfassung wartet."""
    if polish.bereit() and (r := await polish.benennen(text)):
        await run_in_threadpool(store.benennen, nummer, *r)
    if polish.bereit() and zeilen and (r := await polish.personen(zeilen, await begriffe(person))):
        await run_in_threadpool(store.vermuten, nummer, *r)
    if polish.bereit() and gespraech and len(text.split()) >= polish.KURZ:
        await zusammenfassen(person, nummer)  # zuletzt, dann stehen die Namen schon fest


async def begriffe(person: str) -> list[str]:
    return [w["word"] for w in await run_in_threadpool(store.woerter, person)]


async def zusammenfassen(person: str, nummer: int) -> dict | None:
    e = await run_in_threadpool(store.eine, person, nummer)
    if not e or not (r := await polish.zusammenfassen(e["text"], e["lines"], await begriffe(person))):
        return None
    await run_in_threadpool(store.zusammenfassung, nummer, *r)
    return r[0]


async def namen_nachholen():
    try:
        for nummer, text in await run_in_threadpool(store.ohne_namen):
            await benennen(nummer, text)
    except Exception:
        log.exception("Namen nachholen fehlgeschlagen")


@asynccontextmanager
async def start(_app):
    config.pruefen()
    await run_in_threadpool(store.anlegen)
    await run_in_threadpool(speech.laden)
    await run_in_threadpool(terms.pruefung)
    polish.oeffnen()
    nebenbei = [asyncio.create_task(taeglich_sichern()), asyncio.create_task(namen_nachholen()), asyncio.create_task(wachhalten())]
    yield
    for lauf in nebenbei:
        lauf.cancel()
    await polish.schliessen()


app = FastAPI(title="Speakling", docs_url=None, redoc_url=None, openapi_url=None, lifespan=start)


@app.middleware("http")
async def kopfzeilen(request: Request, call_next):
    r = await call_next(request)
    r.headers["Content-Security-Policy"] = "default-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'"
    r.headers["X-Content-Type-Options"] = "nosniff"
    r.headers["Referrer-Policy"] = "no-referrer"
    r.headers["Permissions-Policy"] = "microphone=(self), camera=(), geolocation=()"
    r.headers["X-Robots-Tag"] = "noindex"
    r.headers["Cache-Control"] = "no-store" if request.url.path.startswith(("/api/", "/mcp")) else "no-cache"
    if config.HTTPS:
        r.headers["Strict-Transport-Security"] = "max-age=31536000"
    return r


def angemeldet(request: Request) -> str:
    if not (name := auth.person(request.cookies.get(auth.COOKIE))):
        raise HTTPException(401, "Bitte anmelden.")
    return name


Person = Annotated[str, Depends(angemeldet)]


def verwaltend(name: Person) -> str:
    if not (store.konto(name) or {}).get("admin"):
        raise HTTPException(403, "Das dürfen nur Administratoren.")
    return name


Admin = Annotated[str, Depends(verwaltend)]
Ms = Annotated[float, Field(ge=0, le=86_400_000, allow_inf_nan=False)]


class Anmeldung(BaseModel):
    name: str = Field(max_length=100)
    password: str = Field(max_length=200)


class Zeiten(BaseModel):
    record: Ms
    upload: Ms
    decode: Ms
    recognize: Ms
    polish: Ms | None = None  # leer: Glätten war aus
    output: Ms
    ahead: Ms | None = None  # so viel davon lief schon beim Sprechen, zählt also nicht als Wartezeit


Zahl = Annotated[int, Field(ge=0, le=10**9)]


class Tokens(BaseModel):
    recognize: Zahl | None = None
    polish_in: Zahl | None = None
    polish_out: Zahl | None = None
    name_in: Zahl | None = None
    name_out: Zahl | None = None
    sum_in: Zahl | None = None
    sum_out: Zahl | None = None


Name = Annotated[str, Field(min_length=1, max_length=60)]


class Zeile(BaseModel):
    """Ein Absatz einer Mitschrift."""
    at: Annotated[float, Field(ge=0, le=86_400, allow_inf_nan=False)]  # Sekunden seit dem Start
    who: Name
    text: str = Field(max_length=100_000)


Punkt = Annotated[str, Field(min_length=1, max_length=2000)]


class Fassung(BaseModel):
    """Zusammenfassung eines Gesprächs."""
    text: str = Field(max_length=50_000)
    decisions: list[Punkt] = Field(default=[], max_length=200)
    steps: list[Punkt] = Field(default=[], max_length=200)


class Aufnahme(BaseModel):
    text: str = Field(min_length=1, max_length=1_000_000)
    raw: str | None = Field(default=None, max_length=1_000_000)  # Original, wenn geglättet wurde
    lines: list[Zeile] | None = Field(default=None, max_length=20_000)  # Notizen: wer wann was gesagt hat
    audio: float = Field(ge=0, le=86_400, allow_inf_nan=False)
    parts: int = Field(ge=1, le=100_000)
    bytes: int = Field(ge=0, le=10**11)
    times: Zeiten
    tokens: Tokens | None = None
    file: str | None = Field(default=None, max_length=255)  # Name einer hochgeladenen Datei
    kind: Literal["notes"] | None = None  # Notizen aus einer der Apps
    client: Literal["windows", "mac"] | None = None  # sonst Website
    title: str | None = Field(default=None, max_length=200)  # nur beim Zurückholen und Übernehmen
    summary: Fassung | None = None  # ebenso
    name: bool = False  # Gespräch ist zu Ende: Text auch ungeglättet für Name, Sprecher und Zusammenfassung an das Sprachmodell geben
    restore: Annotated[int, Field(ge=1, le=2**53)] | None = None  # frühere Nummer, nur beim Zurückholen
    at: datetime | None = None  # nur beim Übernehmen früherer Aufnahmen

    @field_validator("at")
    @classmethod
    def in_utc(cls, v):
        return v and v.astimezone(timezone.utc)


@app.get("/api/health")
def health():
    if not speech.bereit():
        raise HTTPException(503, "Modell lädt noch.")
    return {"ok": True, "version": config.VERSION}


def cookie_setzen(response: Response, name: str):
    response.set_cookie(auth.COOKIE, auth.cookie_wert(name), max_age=auth.DAUER, httponly=True, secure=config.HTTPS, samesite="strict")


@app.get("/api/me")
def me(person: Person, request: Request, response: Response):
    if auth.alt(request.cookies[auth.COOKIE]):
        cookie_setzen(response, person)
    konto = store.konto(person) or {}
    return {"name": person, "own_password": True, "given": bool(konto.get("given")), "admin": bool(konto.get("admin")), "mcp": store.mcp_an(person), "max_seconds": config.RECORD_SECONDS, "max_bytes": config.MAX_BYTES, "max_file_seconds": config.MAX_SECONDS, "polish": polish.bereit(), "version": config.VERSION}


def rufname(eingabe: str) -> str:
    name = " ".join(eingabe.split())
    if not 1 <= len(name) <= 40 or not name.isprintable():
        raise HTTPException(400, "Bitte gib einen Namen mit höchstens 40 Zeichen an.")
    return name


@app.post("/api/login")
def login(daten: Anmeldung, request: Request, response: Response):
    ip = request.client.host if request.client else "?"
    if auth.gesperrt(ip):
        raise HTTPException(429, "Zu viele Versuche. Bitte in 15 Minuten noch einmal.")
    name = rufname(daten.name)
    if not auth.passwort_ok(name, daten.password, ip):
        raise HTTPException(401, "Name oder Passwort stimmt nicht. Ein Administrator kann dir ein neues Passwort geben.")
    cookie_setzen(response, store.schreibweise(name))
    return {"ok": True}


@app.post("/api/logout")
def logout(response: Response):
    response.delete_cookie(auth.COOKIE, httponly=True, secure=config.HTTPS, samesite="strict")
    return {"ok": True}


class NeuesPasswort(BaseModel):
    old: str = Field(max_length=200)
    new: str = Field(max_length=200)


@app.post("/api/password")
def password(daten: NeuesPasswort, person: Person, request: Request, response: Response):
    """Alle anderen Geräte sind danach abgemeldet."""
    ip = request.client.host if request.client else "?"
    if auth.gesperrt(ip):
        raise HTTPException(429, "Zu viele Versuche. Bitte in 15 Minuten noch einmal.")
    if len(daten.new) < auth.MINDESTENS:
        raise HTTPException(400, f"Bitte mindestens {auth.MINDESTENS} Zeichen.")
    bisher = store.passwort(person)
    if not auth.passwort_ok(person, daten.old, ip):
        raise HTTPException(401, "Das bisherige Passwort stimmt nicht.")
    if daten.new == daten.old:
        raise HTTPException(400, "Das ist dein bisheriges Passwort. Nimm ein neues.")
    if not store.passwort_setzen(person, auth.verschluesseln(daten.new), bisher):
        raise HTTPException(409, "Dein Passwort wurde gerade geändert. Melde dich neu an.")
    cookie_setzen(response, person)
    return {"ok": True}


class Wer(BaseModel):
    name: str = Field(max_length=100)


class Zugang(Wer):
    password: str = Field(default="", max_length=200)  # leer: Speakling denkt sich eins aus


class Rechte(Wer):
    admin: bool


def _vergeben(name: str, eingabe: str, speichern) -> dict | None:
    wert = eingabe.strip() or auth.zufallspasswort()
    if len(wert) < auth.MINDESTENS:
        raise HTTPException(400, f"Das Passwort braucht mindestens {auth.MINDESTENS} Zeichen.")
    return {"name": name, "password": wert, "url": config.PUBLIC_URL} if speichern(name, auth.verschluesseln(wert), auth.verschliessen(wert)) else None


@app.get("/api/people")
def people(_: Admin):
    return {"people": store.personen()}


@app.post("/api/people", status_code=201)
def person_add(e: Zugang, _: Admin):
    if not (neu := _vergeben(rufname(e.name), e.password, store.person_anlegen)):
        raise HTTPException(409, "Diesen Namen gibt es schon.")
    return neu


@app.put("/api/people/password")
def person_password(e: Zugang, ich: Admin):
    """Für alle anderen, auch Administratoren. Deren Geräte und Apps sind danach abgemeldet."""
    if e.name.casefold() == ich.casefold():
        raise HTTPException(409, "Dein eigenes Passwort änderst du unter Konto.")
    if not (neu := _vergeben(store.schreibweise(e.name), e.password, store.passwort_vergeben)):
        raise HTTPException(404, "Diese Person gibt es nicht mehr.")
    return neu


@app.post("/api/people/password")
def person_password_show(e: Wer, _: Admin):
    """Ein vergebenes Passwort noch einmal zeigen. Was jemand selbst festgelegt hat, kennt niemand."""
    konto = store.konto(e.name)
    wert = auth.oeffnen(konto["given"]) if konto and konto["given"] else ""
    if not wert or not auth.stimmt(wert, konto["password"]):
        raise HTTPException(409, "Dieses Passwort lässt sich nicht mehr zeigen. Setz ein neues.")
    return {"name": konto["name"], "password": wert, "url": config.PUBLIC_URL}


@app.put("/api/people")
def person_rights(e: Rechte, ich: Admin):
    if e.name.casefold() == ich.casefold():  # so bleibt immer jemand übrig
        raise HTTPException(409, "Die eigenen Rechte kann nur ein anderer Administrator ändern.")
    if not store.admin_setzen(e.name, e.admin):
        raise HTTPException(409, "Das geht erst, wenn die Person ein Passwort hat.")
    return {"ok": True}


@app.delete("/api/people")
def person_delete(e: Wer, _: Admin):
    """Administratoren sind geschützt, auch man selbst: Erst die Rechte nehmen, dann löschen."""
    if not store.person_loeschen(e.name):
        raise HTTPException(409, "Nicht gelöscht. Administratoren musst du zuerst die Rechte nehmen.")
    return {"ok": True}


@app.post("/api/mcp-key", status_code=201)
def mcp_key(person: Person):
    """Neuer Schlüssel für KI-Assistenten. Er ist nur jetzt zu sehen, der vorige gilt nicht mehr."""
    wert, abdruck = auth.neuer_schluessel()
    store.mcp_setzen(person, abdruck)
    return {"key": wert, "url": f"{config.PUBLIC_URL.rstrip('/')}/mcp"}


@app.delete("/api/mcp-key")
def mcp_key_delete(person: Person):
    store.mcp_setzen(person, None)
    return {"ok": True}


def _ms(seit: float) -> int:
    return round((time.perf_counter() - seit) * 1000)


async def _ablauf(daten: bytes, person: str, mit_saetzen: bool = False):
    """Meldet jeden Schritt als eigene JSON-Zeile, damit die Oberfläche ihn sofort zeigen kann."""
    global _laufend
    _laufend += 1
    try:
        yield {"step": "received", "bytes": len(daten)}
        t = time.perf_counter()
        ton = await run_in_threadpool(audio.dekodieren, daten, config.MAX_SECONDS + 5)
        teile = audio.abschnitte(ton)
        yield {"step": "decoded", "ms": _ms(t), "audio_seconds": round(ton.size / audio.RATE, 1), "parts": len(teile)}
        t = time.perf_counter()
        texte, tokens, saetze, ab = [], 0, [], 0.0
        if grund := speech.grund():
            yield {"step": "slow", "reason": grund}
        woerter = await run_in_threadpool(store.woerter, person)
        for n, teil in enumerate(teile, 1):
            text, anzahl, neue = await run_in_threadpool(speech.erkennen, teil, mit_saetzen)
            texte.append(text)
            tokens += anzahl
            saetze += [{**s, "start": round(s["start"] + ab, 2), "end": round(s["end"] + ab, 2)} for s in neue]
            ab += teil.size / audio.RATE
            if n < len(teile):
                yield {"step": "part", "done": n, "text": terms.anwenden(text, woerter)}
        text = await run_in_threadpool(terms.anwenden, " ".join(x for x in texte if x), woerter)
        saetze = [{**s, "text": terms.anwenden(s["text"], woerter)} for s in saetze]
        yield {"step": "done", "ms": _ms(t), "text": text, "tokens": tokens, **({"lines": saetze} if mit_saetzen else {})}
    except audio.ZuLang:
        yield {"step": "error", "detail": f"Bitte höchstens {config.MAX_SECONDS // 60} Minuten am Stück."}
    except audio.AudioFehler:
        yield {"step": "error", "detail": "Darin ist kein lesbarer Ton."}
    except Exception:
        log.exception("Umwandeln fehlgeschlagen")
        yield {"step": "error", "detail": "Beim Umwandeln ging etwas schief. Versuch es noch einmal.", "retry": True}
    finally:
        _laufend -= 1


@app.post("/api/transcribe")
async def transcribe(request: Request, person: Person, lines: bool = False):
    global _laufend
    if _laufend >= MAX_WARTEND:
        raise HTTPException(503, "Gerade ist viel los. Bitte gleich noch einmal.")
    _laufend += 1
    try:
        daten = bytearray()
        async for stueck in request.stream():
            daten += stueck
            if len(daten) > config.MAX_BYTES:
                raise HTTPException(413, f"Zu groß, höchstens {config.MAX_BYTES >> 20} MB.")
    finally:
        _laufend -= 1

    async def zeilen():
        async for e in _ablauf(bytes(daten), person, lines):
            yield json.dumps(e, ensure_ascii=False) + "\n"

    return StreamingResponse(zeilen(), media_type="application/x-ndjson")


@app.post("/api/warm", status_code=202, dependencies=[Depends(angemeldet)])
async def warm(danach: BackgroundTasks, glaetten: Annotated[bool, Query(alias="polish")] = False):
    """Ruft auf, wer zu sprechen beginnt: Was noch kalt ist, läuft an, während gesprochen wird."""
    danach.add_task(speech.aufwaermen, 2 * 60)
    if glaetten:
        danach.add_task(polish.aufwaermen)
    return {"ok": True}


class Text(BaseModel):
    text: str = Field(min_length=1, max_length=200_000)


@app.post("/api/polish")
async def polish_text(e: Text, person: Person):
    if not polish.bereit():
        raise HTTPException(501, "Glätten ist auf dem Server noch nicht eingerichtet.")
    try:
        woerter = await run_in_threadpool(store.woerter, person)
        text, ein, aus = await polish.glaetten(e.text, [w["word"] for w in woerter])
        return {"text": await run_in_threadpool(terms.anwenden, text, woerter), "tokens_in": ein, "tokens_out": aus}
    except polish.Fehler:
        raise HTTPException(502, "Glätten hat gerade nicht geklappt.") from None


Begriff = Annotated[str, Field(max_length=80)]
HOECHSTENS = 300


class Wort(BaseModel):
    word: Begriff
    wrong: list[Begriff] = Field(default=[], max_length=20)  # was die Spracherkennung stattdessen hört


class Woerter(BaseModel):
    words: list[Wort] = Field(max_length=HOECHSTENS)


def _glatt(s: str) -> str:
    return " ".join(s.split())


@app.get("/api/words")
def words(person: Person):
    return {"words": store.woerter(person)}


@app.put("/api/words")
def words_update(e: Woerter, person: Person):
    sauber: dict[str, dict] = {}
    for w in e.words:
        if wort := _glatt(w.word):
            da = sauber.setdefault(wort, {"word": wort, "wrong": []})
            da["wrong"] += [f for x in w.wrong if (f := _glatt(x)) and f != wort and f not in da["wrong"]]
    store.woerter_setzen(person, list(sauber.values()))
    return {"words": store.woerter(person)}


@app.post("/api/words", status_code=201)
def word_add(e: Wort, person: Person):
    """Ein Wort aus einer der Apps merken."""
    if not (wort := _glatt(e.word)) or not any(c.isalnum() for c in wort):
        raise HTTPException(400, "Markier zuerst ein Wort.")
    if not store.wort_merken(person, wort, HOECHSTENS):
        raise HTTPException(409, f"Das Wörterbuch ist voll, höchstens {HOECHSTENS} Begriffe.")
    return {"word": wort}


@app.get("/api/recordings")
def recordings(person: Person, limit: Annotated[int, Query(ge=1, le=1000)] = 50, query: Annotated[str, Query(max_length=200)] = "", known: Annotated[str, Query(max_length=40)] = ""):
    """known: der Stand vom letzten Mal. Gilt er noch, kommt nur same zurück."""
    stand = store.stand()  # vorher gelesen: Kommt währenddessen etwas dazu, lädt die Website eben einmal zu oft
    return {"stand": stand, "same": True} if known == stand else {"stand": stand, **store.liste(person, limit, query)}


@app.get("/api/usage")
def usage_by_day(person: Person):
    """Zahlen je Tag für die Statistik auf der Website."""
    return usage.je_tag(person)


@app.get("/api/usage/all")
def usage_of_all(_: Admin):
    """Alle zusammen, nur Zahlen und Namen."""
    return usage.je_tag(None)


@app.get("/api/recordings.csv")
def recordings_csv(person: Person):
    def zahl(v, stellen=0):
        return f"{v:.{stellen}f}".replace(".", ",")

    def wort(v):  # Excel soll Namen nie als Formel lesen
        return "'" + v if v and v[0] in "=+-@\t\r" else v or ""

    aus = io.StringIO()
    w = csv.writer(aus, delimiter=";")
    w.writerow(["Nummer", "Person", "Zeitpunkt (UTC)", "Quelle", "Art", "Datei", "Ton (s)", "Wörter", "Abschnitte", "Aufnehmen (ms)",
                "Übertragen (ms)", "Ton aufbereiten (ms)", "Sprache erkennen (ms)", "Text glätten (ms)", "Text ausgeben (ms)", "Nach dem Stopp (ms)", "Schon beim Sprechen (ms)", "Glätten", "Tokens Spracherkennung", "Tokens Glätten ein", "Tokens Glätten aus", "Tokens Name ein", "Tokens Name aus", "Tokens Zusammenfassung ein", "Tokens Zusammenfassung aus"])
    for e in store.zeiten(person):
        t = [e["times"].get(s) or 0 for s in store.SCHRITTE]
        vorab = e["times"].get("ahead") or 0
        glatt = "aus" if e["times"].get("polish") is None else "an" if e["raw"] else "fehlgeschlagen"
        w.writerow([e["id"], wort(e["person"]), e["at"][:19].replace("T", " "), QUELLEN.get(e["client"], "Website"),
                    "Notizen" if e["kind"] else "Datei" if e["file"] else "Diktat", wort(e["file"]), zahl(e["audio"], 1), e["words"], e["parts"],
                    zahl(e["times"].get("record", 0)), *(zahl(v, 1) for v in t), zahl(max(0, sum(t) - vorab), 1), zahl(vorab, 1), glatt, *(e["tokens"].get(a) if e["tokens"].get(a) is not None else "" for a in store.TOKENS)])
    return Response("\ufeff" + aus.getvalue(), media_type="text/csv; charset=utf-8", headers={"Content-Disposition": 'attachment; filename="speakling-zeiten.csv"'})


@app.post("/api/recordings", status_code=201)
def recording_add(e: Aufnahme, person: Person, danach: BackgroundTasks):
    daten = e.model_dump()
    daten["at"] = e.at.isoformat(timespec="seconds") if e.at else None
    # Übernehmen aus einem anderen Programm darf man wiederholen, z. B. nach einem Abbruch
    if e.at and e.kind and not e.restore and (da := store.uebernommen(person, daten["at"])):
        return {"id": da, "known": True}
    nummer = store.speichern(person, daten)
    if not e.title and (e.name or e.times.polish is not None):
        danach.add_task(benennen, nummer, e.text, daten["lines"], person, e.name and e.kind == "notes")
    return {"id": nummer}


@app.put("/api/recordings/{nummer}")
def recording_update(nummer: int, e: Aufnahme, person: Person, danach: BackgroundTasks):
    if not store.aendern(person, nummer, e.model_dump()):
        raise HTTPException(404, "Diese Aufnahme gibt es nicht mehr.")
    if e.name:
        danach.add_task(benennen, nummer, e.text, e.model_dump()["lines"], person, e.kind == "notes")
    return {"id": nummer}


@app.post("/api/recordings/{nummer}/summary")
async def summary(nummer: int, person: Person):
    """Fasst zusammen oder macht es neu, etwa nachdem die Sprecher benannt sind."""
    if not polish.bereit():
        raise HTTPException(501, "Zusammenfassen ist auf dem Server noch nicht eingerichtet.")
    if not await run_in_threadpool(store.eine, person, nummer):
        raise HTTPException(404, "Diese Aufnahme gibt es nicht mehr.")
    if not (f := await zusammenfassen(person, nummer)):
        raise HTTPException(502, "Zusammenfassen hat gerade nicht geklappt. Versuch es noch einmal.")
    return f


class Sprecher(BaseModel):
    line: int = Field(ge=0, le=20_000)
    name: Name


@app.put("/api/recordings/{nummer}/speaker")
def speaker_rename(nummer: int, e: Sprecher, person: Person):
    """Gibt allen Zeilen, die dieselbe Person gesprochen hat, den richtigen Namen."""
    name = " ".join(e.name.split())
    if not name:
        raise HTTPException(400, "Bitte gib einen Namen an.")
    if not store.umbenennen(person, nummer, e.line, name):
        raise HTTPException(404, "Diese Aufnahme gibt es nicht mehr, oder sie gehört jemand anderem.")
    return {"ok": True}


@app.delete("/api/recordings/{nummer}")
def recording_delete(nummer: int, person: Person):
    if not store.loeschen(person, nummer):
        raise HTTPException(404, "Diese Aufnahme gibt es nicht mehr, oder sie gehört jemand anderem.")
    return {"ok": True}


@app.delete("/api/recordings")
def recordings_delete_mine(person: Person):
    return {"deleted": store.loeschen(person)}


class Block(BaseModel):
    """Ein Stück Notiz: Text oder Bild."""
    text: str | None = Field(default=None, max_length=200_000)
    image: str | None = Field(default=None, pattern="^[0-9a-f]{32}$")


class Notiz(BaseModel):
    blocks: list[Block] = Field(max_length=2000)


@app.get("/api/recordings/{nummer}/notes")
def note(nummer: int, person: Person):
    if not (n := store.notiz(person, nummer)):
        raise HTTPException(404, "Diese Aufnahme gibt es nicht mehr.")
    return n


@app.put("/api/recordings/{nummer}/notes")
def note_update(nummer: int, e: Notiz, person: Person):
    at = store.notiz_setzen(person, nummer, [b.model_dump(exclude_none=True) for b in e.blocks])
    if not at:
        raise HTTPException(404, "Diese Aufnahme gibt es nicht mehr.")
    return {"at": at}


def bildart(d: bytes) -> str | None:
    """Am Inhalt erkannt, nie an der Angabe des Browsers. Kein SVG, das könnte Skripte enthalten."""
    if d.startswith(b"\x89PNG\r\n\x1a\n"):
        return "image/png"
    if d.startswith(b"\xff\xd8\xff"):
        return "image/jpeg"
    if d[:6] in (b"GIF87a", b"GIF89a"):
        return "image/gif"
    if d[:4] == b"RIFF" and d[8:12] == b"WEBP":
        return "image/webp"
    return None


@app.post("/api/images", status_code=201)
async def image_add(request: Request, person: Person):
    daten = bytearray()
    async for stueck in request.stream():
        daten += stueck
        if len(daten) > config.MAX_IMAGE:
            raise HTTPException(413, f"Das Bild ist zu groß, höchstens {config.MAX_IMAGE >> 20} MB.")
    if not (art := bildart(daten)):
        raise HTTPException(415, "Bitte ein Bild als PNG, JPEG, GIF oder WebP.")
    return {"id": await run_in_threadpool(store.bild_speichern, person, art, bytes(daten))}


@app.get("/api/images/{nummer}")
def image(nummer: str, person: Person):
    if not (b := store.bild(person, nummer)):
        raise HTTPException(404, "Dieses Bild gibt es nicht.")
    return Response(b[1], media_type=b[0])


@app.get("/")
def index():
    return FileResponse(STATIC / "index.html")


app.include_router(mcp.router)
app.mount("/", StaticFiles(directory=STATIC), name="static")
