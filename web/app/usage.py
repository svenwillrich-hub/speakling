"""Nutzung über die Zeit: eine Zeile je Tag mit Umfang, Dauer je Schritt und den längsten Wartezeiten. Jeder sieht Eigenes, Administratoren auch die Zahlen aller zusammen."""
from . import store
from .mcp import _art, _zeit

LAENGSTE = 5  # Wartezeiten je Tag, daraus stellt die Website die längsten im gewählten Zeitraum zusammen


def _tag(name: str) -> dict:
    return {"day": name, "count": 0, "words": 0, "audio": 0.0, "spoken_words": 0, "spoken": 0.0, "timed": 0, "polished": 0, "ahead": 0.0, "wait": 0.0,
            "steps": dict.fromkeys(store.SCHRITTE, 0.0), "tokens": {}, "slow": [], "people": {}}


def je_tag(person: str | None) -> dict:
    """Ohne Person: alle zusammen, dazu je Tag der Umfang jeder Person. Nur Tage, an denen etwas war. Übernommene Gespräche hat Speakling nicht umgewandelt, sie zählen nur als Anzahl."""
    tage, uebernommen = {}, 0
    for e in store.zeiten(person) if person else store.zeiten_aller():
        zeiten, art = e["times"], _art(e)
        rechnen = sum(zeiten.get(s) or 0 for s in store.SCHRITTE)
        if art == "notes" and not rechnen:
            uebernommen += 1
            continue
        wann = _zeit(e["at"])
        t = tage.setdefault(f"{wann:%Y-%m-%d}", _tag(f"{wann:%Y-%m-%d}"))
        t["count"] += 1
        t["words"] += e["words"]
        t["audio"] += e["audio"]
        if not person:
            p = t["people"].setdefault(e["person"], {"count": 0, "words": 0, "audio": 0.0})
            p["count"] += 1
            p["words"] += e["words"]
            p["audio"] += e["audio"]
        for a, zahl in e["tokens"].items():
            if zahl is not None:
                summe, anzahl = t["tokens"].get(a, (0, 0))
                t["tokens"][a] = (summe + zahl, anzahl + 1)
        if art == "dictation":
            t["spoken_words"] += e["words"]
            t["spoken"] += e["audio"]
        if art == "notes":  # stundenlange Mitschnitte laufen nebenher und verzerren den Schnitt
            continue
        vorab = zeiten.get("ahead") or 0
        warten = max(0, rechnen - vorab)
        t["timed"] += 1
        t["polished"] += zeiten.get("polish") is not None
        t["ahead"] += vorab
        t["wait"] += warten
        for s in store.SCHRITTE:
            t["steps"][s] += zeiten.get(s) or 0
        name = (e["title"] or " ".join(e["text"].split()[:6])) if person else e["person"]
        t["slow"].append({"at": wann.isoformat(timespec="minutes"), "title": name, "wait": warten, "audio": e["audio"], "step": max(store.SCHRITTE, key=lambda s: zeiten.get(s) or 0)})
    for t in tage.values():
        t["slow"] = sorted(t["slow"], key=lambda x: -x["wait"])[:LAENGSTE]
    return {"days": sorted(tage.values(), key=lambda t: t["day"]), "imported": uebernommen}
