"""Speakling: aufnehmen, umwandeln, Text zurückgeben. Audio wird nie gespeichert."""
import time
from contextlib import asynccontextmanager
from pathlib import Path

from fastapi import Depends, FastAPI, HTTPException, Request, Response
from fastapi.concurrency import run_in_threadpool
from fastapi.responses import FileResponse
from fastapi.staticfiles import StaticFiles
from pydantic import BaseModel, Field

from . import audio, auth, config, speech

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
    return {"ok": True, "max_seconds": config.MAX_SECONDS}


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
        t = time.perf_counter()
        try:
            ton = await run_in_threadpool(audio.dekodieren, bytes(daten), config.MAX_SECONDS + 5)
        except audio.ZuLang:
            raise HTTPException(413, f"Bitte höchstens {config.MAX_SECONDS // 60} Minuten am Stück.") from None
        except audio.AudioFehler:
            raise HTTPException(400, "Die Aufnahme ließ sich nicht lesen.") from None
        text = await run_in_threadpool(speech.erkennen, ton)
        return {"text": text, "audio_seconds": round(ton.size / audio.RATE, 1), "seconds": round(time.perf_counter() - t, 2)}
    finally:
        _laufend -= 1


@app.get("/")
def index():
    return FileResponse(STATIC / "index.html")


app.mount("/", StaticFiles(directory=STATIC), name="static")
