"""Browser-Aufnahme (WebM, MP4, Ogg, WAV) in 16 kHz Mono umwandeln und in Abschnitte teilen."""
import io

import av
import numpy as np

RATE = 16000
ABSCHNITT = 28  # Sekunden, längstes Stück für das Modell


class AudioFehler(ValueError):
    pass


class ZuLang(AudioFehler):
    pass


def dekodieren(daten: bytes, max_sekunden: int) -> np.ndarray:
    teile, anzahl = [], 0

    def nimm(frames):
        nonlocal anzahl
        for f in frames:
            a = f.to_ndarray().reshape(-1)
            anzahl += a.size
            if anzahl > max_sekunden * RATE:
                raise ZuLang
            teile.append(a)

    try:
        with av.open(io.BytesIO(daten)) as c:
            if not c.streams.audio:
                raise AudioFehler("keine Tonspur")
            wandler = av.AudioResampler(format="s16", layout="mono", rate=RATE)
            for frame in c.decode(c.streams.audio[0]):
                nimm(wandler.resample(frame))
            nimm(wandler.resample(None))
    except av.FFmpegError as e:
        raise AudioFehler(str(e)) from e
    if not teile:
        return np.zeros(0, dtype=np.float32)
    return np.concatenate(teile).astype(np.float32) / 32768


def abschnitte(ton: np.ndarray) -> list[np.ndarray]:
    """Lange Aufnahmen an der leisesten Stelle der letzten 10 Sekunden eines Abschnitts trennen."""
    aus, start, lang, rahmen = [], 0, ABSCHNITT * RATE, RATE // 5
    while ton.size - start > lang:
        ab = start + lang - 10 * RATE
        stueck = ton[ab : start + lang]
        energie = np.square(stueck[: stueck.size // rahmen * rahmen]).reshape(-1, rahmen).mean(axis=1)
        schnitt = ab + int(energie.argmin()) * rahmen + rahmen // 2
        aus.append(ton[start:schnitt])
        start = schnitt
    aus.append(ton[start:])
    return aus


def still(ton: np.ndarray) -> bool:
    """Zu kurz oder ohne hörbares Signal."""
    return ton.size < RATE // 4 or float(np.abs(ton).max()) < 0.004
