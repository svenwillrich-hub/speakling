"""Eigenes Wörterbuch auf erkannten Text anwenden, ohne Sprachmodell und ohne dass Text den Server verlässt.

Zwei Regeln: Was als falsch gehört eingetragen ist, wird immer ersetzt. Und ein Wort, das einem Begriff bis auf wenige
Buchstaben gleicht, bekommt dessen Schreibweise, aber nur, wenn die Rechtschreibprüfung es nicht kennt. Sonst würde aus
„Datei“ „DATEV“. Ohne Rechtschreibprüfung (Hunspell, im Image enthalten) entfällt die zweite Regel.
"""
import ctypes
import ctypes.util
import re
import threading
from functools import lru_cache
from pathlib import Path

WORT = re.compile(r"[^\W_]+(?:[-'’][^\W_]+)*")
ENDUNGEN = ("s", "n", "e", "en", "er", "es", "em", "ern")


def _kern(s: str) -> str:
    """Nur Buchstaben und Ziffern, klein: „Funk OS“ und „FunkOS“ sind dasselbe."""
    return "".join(c for c in s.casefold() if c.isalnum())


def _erlaubt(n: int) -> int:
    return 0 if n < 5 else 1 if n < 6 else 2 if n < 10 else 3


class _Pruefung:
    """Hunspell für Deutsch und Englisch, direkt über die C-Bibliothek."""
    SPRACHEN = ("de_DE", "de_CH", "en_US")

    def __init__(self, ordner="/usr/share/hunspell"):
        self.sperre, self.buecher = threading.Lock(), []
        name = ctypes.util.find_library("hunspell-1.7") or ctypes.util.find_library("hunspell")
        if not name:
            return
        h = ctypes.CDLL(name)
        h.Hunspell_create.restype = ctypes.c_void_p
        h.Hunspell_create.argtypes = [ctypes.c_char_p, ctypes.c_char_p]
        h.Hunspell_get_dic_encoding.restype = ctypes.c_char_p
        h.Hunspell_get_dic_encoding.argtypes = [ctypes.c_void_p]
        h.Hunspell_spell.argtypes = [ctypes.c_void_p, ctypes.c_char_p]
        for s in self.SPRACHEN:
            aff, dic = Path(ordner) / f"{s}.aff", Path(ordner) / f"{s}.dic"
            if aff.exists() and dic.exists():
                b = h.Hunspell_create(str(aff).encode(), str(dic).encode())
                self.buecher.append((h, b, h.Hunspell_get_dic_encoding(b).decode()))

    def kennt(self, wort: str) -> bool:
        """Ein normales Wort, in irgendeiner Schreibweise? Im Zweifel ja."""
        if not self.buecher:
            return True
        with self.sperre:
            for h, b, kodierung in self.buecher:
                for form in {wort, wort.lower(), wort.capitalize()}:
                    try:
                        if h.Hunspell_spell(b, form.encode(kodierung)):
                            return True
                    except UnicodeEncodeError:
                        continue
        return False


@lru_cache(maxsize=1)
def pruefung() -> _Pruefung:
    return _Pruefung()


def _abstand(a: str, b: str, grenze: int) -> int:
    if abs(len(a) - len(b)) > grenze:
        return grenze + 1
    vorher = list(range(len(b) + 1))
    for i, x in enumerate(a, 1):
        jetzt = [i]
        for j, y in enumerate(b, 1):
            jetzt.append(min(vorher[j] + 1, jetzt[-1] + 1, vorher[j - 1] + (x != y)))
        vorher = jetzt
    return vorher[-1]


def _gebeugt(wort: str, begriff: str) -> bool:
    """„Hostingers“ zu „Hostinger“, „Mantel“ zu „Mantele“: eine andere Form, kein Hörfehler."""
    lang, kurz = (wort, begriff) if len(wort) > len(begriff) else (begriff, wort)
    return lang.startswith(kurz) and lang[len(kurz):] in ENDUNGEN


@lru_cache(maxsize=64)
def _vorbereitet(eintraege: tuple[tuple[str, tuple[str, ...]], ...]):
    fest = {}
    for wort, falsch in eintraege:
        for f in falsch:
            if k := tuple(_kern(t) for t in WORT.findall(f)):
                fest.setdefault(k, wort)
    begriffe = {}
    for wort, _ in eintraege:
        if k := _kern(wort):
            begriffe.setdefault(k, wort)
    teile = {_kern(t) for w, _ in eintraege for t in WORT.findall(w)}
    return fest, begriffe, teile, max([len(k) for k in fest] + [len(WORT.findall(w)) + 1 for w, _ in eintraege] + [1])


def anwenden(text: str, eintraege: list[dict]) -> str:
    if not eintraege or not text:
        return text
    fest, begriffe, teile, laengste = _vorbereitet(tuple((e["word"], tuple(e["wrong"])) for e in eintraege))
    marken = list(WORT.finditer(text))
    kerne = [_kern(m.group()) for m in marken]
    aus, ab, i = [], 0, 0
    while i < len(marken):
        neu, n = None, 0
        for n in range(min(laengste, len(marken) - i), 0, -1):
            # Nur Leerzeichen und Bindestriche dazwischen, nie über ein Satzzeichen hinweg
            if any(text[marken[k].end() : marken[k + 1].start()].strip(" -\u00a0") for k in range(i, i + n - 1)):
                continue
            if neu := fest.get(tuple(kerne[i : i + n])) or begriffe.get("".join(kerne[i : i + n])):
                break
        if not neu and kerne[i] not in teile:
            n, neu = 1, _aehnlich(marken[i].group(), kerne[i], begriffe)
        if neu:
            aus += [text[ab : marken[i].start()], neu]
            ab = marken[i + n - 1].end()
            i += n
        else:
            i += 1
    return "".join(aus) + text[ab:]


def _aehnlich(original: str, wort: str, begriffe: dict[str, str]) -> str | None:
    """Der eine Begriff, der nah genug ist. Passen zwei gleich gut oder ist es ein normales Wort, bleibt es stehen."""
    if len(wort) < 4 or not wort.isalpha():
        return None
    treffer = []
    for kern, begriff in begriffe.items():
        grenze = _erlaubt(len(kern))
        if grenze and not _gebeugt(wort, kern) and (d := _abstand(wort, kern, grenze)) <= grenze:
            treffer.append((d, begriff))
    treffer.sort()
    eindeutig = treffer and (len(treffer) == 1 or treffer[0][0] < treffer[1][0])
    return treffer[0][1] if eindeutig and not all(pruefung().kennt(t) for t in re.split(r"[-'’]", original)) else None
