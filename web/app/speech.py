"""Spracherkennung mit Parakeet V3 (NVIDIA, CC-BY-4.0) auf der CPU."""
import threading
import time

import numpy as np

from . import config, voices
from .audio import RATE, still

PAUSE = 0.4  # Sekunden, trennt auch ohne Satzzeichen
KALT = 30 * 60  # Sekunden ohne Arbeit, danach kann der Server das Modell ausgelagert haben

_modell = None
_sperre = threading.Lock()  # eine Erkennung zur Zeit, sonst bremsen sie sich gegenseitig aus
_zuletzt = 0.0  # letzte Arbeit mit dem Modell
_laeuft_an = False  # gerade wird ein kaltes Modell aufgewärmt


def laden():
    global _modell
    import onnx_asr
    import onnxruntime as rt

    o = rt.SessionOptions()
    o.intra_op_num_threads = config.THREADS
    _modell = onnx_asr.load_model("nemo-parakeet-tdt-0.6b-v3", config.MODEL_DIR, quantization="int8", sess_options=o).with_timestamps()
    voices.laden()
    aufwaermen(0)


def bereit() -> bool:
    return _modell is not None


def ruhe() -> float:
    """Sekunden, seit das Modell zuletzt gearbeitet hat."""
    return time.monotonic() - _zuletzt


def aufwaermen(ab: float) -> bool:
    """Lässt das Modell einmal leer laufen, wenn es so viele Sekunden nichts zu tun hatte. Sonst lagert der Server seinen Speicher aus,
    und die nächste Aufnahme wartet: gemessen 20 Sekunden nach einer Nacht Pause. Hält nie jemanden auf."""
    global _zuletzt, _laeuft_an
    if not bereit() or ruhe() < ab or not _sperre.acquire(blocking=False):
        return False
    try:
        _laeuft_an = ab > 0 and ruhe() >= KALT
        probe = np.random.default_rng(1).normal(0, 0.01, 5 * RATE).astype(np.float32)
        _modell.recognize(probe, sample_rate=RATE)
        voices.abdruck(probe)
        _zuletzt = time.monotonic()
        return True
    finally:
        _laeuft_an = False
        _sperre.release()


def grund() -> str | None:
    """Warum die nächste Erkennung länger dauern wird: cold (läuft erst an), busy (eine andere ist dran) oder None."""
    return "cold" if _laeuft_an or ruhe() >= KALT else "busy" if _sperre.locked() else None


def erkennen(ton: np.ndarray, stimmen: bool = False) -> tuple[str, int, list[dict]]:
    """Einen Abschnitt erkennen (höchstens audio.ABSCHNITT Sekunden). Liefert Text, Zahl der erzeugten Tokens und die Sätze mit Zeiten."""
    global _zuletzt
    if still(ton):
        return "", 0, []
    with _sperre:
        text, tokens, teile = _lesen(ton)
        for von, bis in luecken(ton, teile):
            mehr, anzahl, neue = _lesen(ton[von:bis])
            if mehr:
                tokens += anzahl
                teile += [{**s, "start": round(s["start"] + von / RATE, 2), "end": round(s["end"] + von / RATE, 2)} for s in neue]
                teile.sort(key=lambda s: s["start"])
                text = " ".join(s["text"] for s in teile)
        if stimmen:
            for s in teile:
                s["voice"] = voices.abdruck(ton[max(0, int((s["start"] - 0.1) * RATE)) : int((s["end"] + 0.1) * RATE)])
        _zuletzt = time.monotonic()
    return text, tokens, teile


def _lesen(ton: np.ndarray) -> tuple[str, int, list[dict]]:
    r = _modell.recognize(ton, sample_rate=RATE)
    return r.text.strip(), len(r.tokens or ()), saetze(r.tokens or (), r.timestamps or (), r.end_timestamps or ())


def luecken(ton: np.ndarray, teile: list[dict]) -> list[tuple[int, int]]:
    """Wechseln sich mehrere Stimmen ab, überspringt das Modell gern einen ganzen Beitrag. Hier steht, wo gesprochen wurde, aber kein Text ist."""
    rahmen = RATE // 50
    laut = np.sqrt(np.square(ton[: ton.size // rahmen * rahmen]).reshape(-1, rahmen).mean(axis=1))
    laut = laut > max(0.003, float(np.quantile(laut, 0.95)) * 0.1)
    aus, ab = [], 0.0
    for s in [*teile, {"start": ton.size / RATE, "end": 0}]:
        von, bis = int(ab * 50) + 5, int(s["start"] * 50) - 5
        wo = np.flatnonzero(laut[von:bis]) if bis - von >= 50 else ()
        for b in np.split(wo, np.flatnonzero(np.diff(wo) >= 15) + 1) if len(wo) else ():  # jede Sprechpause trennt, sonst fehlt wieder etwas
            if len(b) >= 30:  # mindestens 0,6 Sekunden Sprache
                aus.append((max(0, von + int(b[0]) - 7) * rahmen, min(bis, von + int(b[-1]) + 7) * rahmen))
        ab = max(ab, s["end"])
    return aus


def saetze(tokens, anfang, ende) -> list[dict]:
    """Getrennt wird nach einem Satzzeichen oder einer Pause, immer vor einem ganzen Wort."""
    aus = []
    for token, a, e in zip(tokens, anfang, ende):
        neu = token.startswith(" ") and aus and (aus[-1]["text"].endswith((".", "?", "!")) or a - aus[-1]["end"] >= PAUSE)
        if neu or not aus:
            aus.append({"start": round(a, 2), "end": 0.0, "text": ""})
        aus[-1]["text"] += token
        aus[-1]["end"] = round(e, 2)
    for s in aus:
        s["text"] = s["text"].strip()
    return [s for s in aus if any(z.isalnum() for z in s["text"])]
