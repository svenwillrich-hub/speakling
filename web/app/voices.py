"""Stimmen unterscheiden mit WeSpeaker ResNet34 (CC-BY-4.0) auf der CPU. Der Abdruck geht nur an die App zurück, gespeichert wird er nie."""
import base64

import numpy as np

from . import config
from .audio import RATE

KUERZEST = 0.6  # Sekunden, darunter sagt ein Abdruck nichts aus

_modell = None


def laden():
    global _modell
    import onnxruntime as rt

    if not config.VOICE_MODEL:
        return
    o = rt.SessionOptions()
    o.intra_op_num_threads = config.THREADS
    _modell = rt.InferenceSession(config.VOICE_MODEL, o, providers=["CPUExecutionProvider"])


def abdruck(ton: np.ndarray) -> str | None:
    """256 Werte als int8 in Base64. Ähnliche Richtung heißt gleiche Stimme."""
    if _modell is None or ton.size < KUERZEST * RATE:
        return None
    import kaldi_native_fbank as knf

    o = knf.FbankOptions()
    o.frame_opts.dither = 0
    o.frame_opts.window_type = "hamming"
    o.frame_opts.samp_freq = RATE
    o.mel_opts.num_bins = 80
    f = knf.OnlineFbank(o)
    f.accept_waveform(RATE, (ton[: 10 * RATE] * 32768).tolist())
    f.input_finished()
    merkmale = np.array([f.get_frame(i) for i in range(f.num_frames_ready)], dtype=np.float32)
    v = _modell.run(None, {_modell.get_inputs()[0].name: (merkmale - merkmale.mean(axis=0))[None]})[0][0]
    return base64.b64encode((v / np.abs(v).max() * 127).round().astype(np.int8).tobytes()).decode()
