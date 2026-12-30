"""Speakling: aufnehmen, umwandeln, Text zurückgeben. Audio und Text werden nie gespeichert."""
import json
import logging
import time
from contextlib import asynccontextmanager
from pathlib import Path

from fastapi import Depends, FastAPI, HTTPException, Request, Response
from fastapi.concurrency import run_in_threadpool
from fastapi.responses import FileResponse, StreamingResponse
from fastapi.staticfiles import StaticFiles
from pydantic import BaseModel, Field

from . import audio, auth, config, speech

log = logging.getLogger("uvicorn.error")
STATIC = Path(__file__).parent / "static"
MAX_WARTEND = 4
_laufend = 0


@asynccontextmanager
async def start(_app):
    config.pruefen()
    await run_in_threadpool(speech.laden)
    yield


app = FastAPI(title="Speakling", docs_url=None, redoc_url=None, openapi_url=None, lifespan=start)


@app.middleware("http")
async def kopfzeilen(request: Request, call_next):
    r = await call_next(request)
    r.headers["Content-Security-Policy"] = "default-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'"
    r.headers["X-Content-Type-Options"] = "nosniff"
    r.headers["Referrer-Policy"] = "no-referrer"
    r.headers["Permissions-Policy"] = "microphone=(self), camera=(), geolocation=()"
    r.headers["X-Robots-Tag"] = "noindex"
    r.headers["Cache-Control"] = "no-store" if request.url.path.startswith("/api/") else "no-cache"
    if config.HTTPS:
        r.headers["Strict-Transport-Security"] = "max-age=31536000"
    return r


def angemeldet(request: Request):
    if not auth.gueltig(request.cookies.get(auth.COOKIE)):
        raise HTTPException(401, "Bitte anmelden.")


class Anmeldung(BaseModel):
    password: str = Field(max_length=200)


@app.get("/api/health")
def health():
    if not speech.bereit():
        raise HTTPException(503, "Modell lädt noch.")
    return {"ok": True, "version": config.VERSION}


@app.get("/api/me", dependencies=[Depends(angemeldet)])
def me():
    return {"ok": True, "max_seconds": config.MAX_SECONDS, "version": config.VERSION}


@app.post("/api/login")
def login(daten: Anmeldung, request: Request, response: Response):
    ip = request.client.host if request.client else "?"
    if auth.gesperrt(ip):
        raise HTTPException(429, "Zu viele Versuche. Bitte in 15 Minuten noch einmal.")
    if not auth.passwort_ok(daten.password, ip):
        raise HTTPException(401, "Das Passwort stimmt nicht.")
    response.set_cookie(auth.COOKIE, auth.cookie_wert(), max_age=auth.DAUER, httponly=True, secure=config.HTTPS, samesite="strict")
    return {"ok": True}


@app.post("/api/logout")
def logout(response: Response):
    response.delete_cookie(auth.COOKIE, httponly=True, secure=config.HTTPS, samesite="strict")
    return {"ok": True}


def _ms(seit: float) -> int:
    return round((time.perf_counter() - seit) * 1000)


async def _ablauf(daten: bytes):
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
        texte = []
        for n, teil in enumerate(teile, 1):
            texte.append(await run_in_threadpool(speech.erkennen, teil))
            if n < len(teile):
                yield {"step": "part", "done": n}
        yield {"step": "done", "ms": _ms(t), "text": " ".join(x for x in texte if x)}
    except audio.ZuLang:
        yield {"step": "error", "detail": f"Bitte höchstens {config.MAX_SECONDS // 60} Minuten am Stück."}
    except audio.AudioFehler:
        yield {"step": "error", "detail": "Die Aufnahme ließ sich nicht lesen."}
    except Exception:
        log.exception("Umwandeln fehlgeschlagen")
        yield {"step": "error", "detail": "Beim Umwandeln ging etwas schief. Versuch es noch einmal."}
    finally:
        _laufend -= 1


@app.post("/api/transcribe", dependencies=[Depends(angemeldet)])
async def transcribe(request: Request):
    global _laufend
    if _laufend >= MAX_WARTEND:
        raise HTTPException(503, "Gerade ist viel los. Bitte gleich noch einmal.")
    _laufend += 1
    try:
        daten = bytearray()
        async for stueck in request.stream():
            daten += stueck
            if len(daten) > config.MAX_BYTES:
                raise HTTPException(413, "Die Aufnahme ist zu groß.")
    finally:
        _laufend -= 1

    async def zeilen():
        async for e in _ablauf(bytes(daten)):
            yield json.dumps(e, ensure_ascii=False) + "\n"

    return StreamingResponse(zeilen(), media_type="application/x-ndjson")


@app.get("/")
def index():
    return FileResponse(STATIC / "index.html")


app.mount("/", StaticFiles(directory=STATIC), name="static")
