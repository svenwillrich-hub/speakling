"""Spracherkennung mit Parakeet V3 (NVIDIA, CC-BY-4.0) auf der CPU."""
import threading

import numpy as np

from . import config
from .audio import RATE, still

_modell = None
_sperre = threading.Lock()  # eine Erkennung zur Zeit, sonst bremsen sie sich gegenseitig aus


def laden():
    global _modell
    import onnx_asr
    import onnxruntime as rt

    o = rt.SessionOptions()
    o.intra_op_num_threads = config.THREADS
    _modell = onnx_asr.load_model("nemo-parakeet-tdt-0.6b-v3", config.MODEL_DIR, quantization="int8", sess_options=o).with_timestamps()
    _modell.recognize(np.zeros(RATE, dtype=np.float32), sample_rate=RATE)  # aufwärmen


def bereit() -> bool:
    return _modell is not None


def erkennen(ton: np.ndarray) -> tuple[str, int]:
    """Einen Abschnitt erkennen (höchstens audio.ABSCHNITT Sekunden). Liefert Text und Zahl der erzeugten Tokens."""
    if still(ton):
        return "", 0
    with _sperre:
        r = _modell.recognize(ton, sample_rate=RATE)
    return r.text.strip(), len(r.tokens or ())
