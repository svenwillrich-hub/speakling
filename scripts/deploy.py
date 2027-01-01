#!/usr/bin/env python3
"""Speakling per SSH auf den eigenen Server ausrollen.

    py -3 scripts/deploy.py pruefen     Stand auf dem Server ansehen (ändert nichts)
    py -3 scripts/deploy.py zugang      Passwort für die allererste Anmeldung setzen (fragt verdeckt danach)
    py -3 scripts/deploy.py glaetten    API-Schlüssel fürs Glätten setzen (fragt verdeckt danach)
    py -3 scripts/deploy.py vergessen "Name"   neues Passwort vergeben, falls kein Administrator mehr hineinkommt
    py -3 scripts/deploy.py admin "Name"       Person zum Administrator machen
    py -3 scripts/deploy.py live        zu GitHub übertragen und ausrollen, ohne Rückfrage
    py -3 scripts/deploy.py ausrollen   aktuellen Commit bauen und live schalten (ruft release.bat auf)
    py -3 scripts/deploy.py zurueck     auf die Fassung vor dem letzten Ausrollen zurück

Ausgerollt wird immer der Commit, nie der Arbeitsstand. Antwortet die neue Fassung nicht,
läuft automatisch wieder die vorherige. Server: Datei .deploy.env (nicht in Git) mit SSH_HOST, SSH_KEY, DOMAIN.
Geheimnisse stehen nur auf dem Server in /docker/speakling/.env und werden nie ausgegeben.
"""
import getpass
import json
import os
import re
import subprocess
import sys
import time
import urllib.request
from pathlib import Path

import gleichstand

ROOT = Path(__file__).resolve().parents[1]
CFG = dict(os.environ)
if (ROOT / ".deploy.env").exists():
    for zeile in (ROOT / ".deploy.env").read_text(encoding="utf-8").splitlines():
        if "=" in zeile and not zeile.startswith("#"):
            k, v = zeile.split("=", 1)
            CFG[k.strip()] = v.strip()

GEMEINSAM = r"""
set -euo pipefail
mkdir -p /docker/speakling; cd /docker/speakling; chmod 700 .
dc() { docker compose -f docker-compose.prod.yml "$@" </dev/null; }
gesund() {
  for i in $(seq 1 40); do
    if dc exec -T app python -c "import urllib.request as u; u.urlopen('http://127.0.0.1:8000/api/health', timeout=3)" 2>/dev/null; then return 0; fi
    sleep 3
  done
  return 1
}
zurueck() {
  docker tag speakling:vorher speakling:latest
  if [ -f docker-compose.prod.yml.vorher ]; then cp docker-compose.prod.yml.vorher docker-compose.prod.yml; fi
  dc up -d
}
"""

PRUEFEN = GEMEINSAM + r"""
if [ ! -f docker-compose.prod.yml ]; then echo "Noch nicht ausgerollt."; exit 0; fi
dc ps --format 'table {{.Service}}\t{{.Status}}'
docker stats --no-stream --format '{{.Name}}  CPU {{.CPUPerc}}  RAM {{.MemUsage}}' $(dc ps -q)
df -h / | tail -1 | awk '{print "frei: "$4}'
# Ausgelagert sollte 0 sein, sonst ist die erste Aufnahme nach einer Pause langsam
dc exec -T app sh -c 'cat /proc/[0-9]*/status' | awk '/^VmSwap/ {s += $2} END {printf "ausgelagert: %d MB\n", s / 1024}'
"""

AUSROLLEN = GEMEINSAM + r"""
B=/docker/speakling/.build
trap 'rm -rf $B' EXIT
if [ ! -s .env ]; then echo "FEHLT: Zugangsdaten. Zuerst: deploy.py zugang"; exit 3; fi
ERST=1; if [ -f docker-compose.prod.yml ] && [ -n "$(dc ps -q app)" ]; then ERST=; fi
echo "[1/3] Bauen und testen (beim ersten Mal mit Modell, das dauert) ..."
docker build -q --build-arg VERSION=$SHA -t speakling:$SHA $B/web </dev/null
echo "[2/3] Umschalten ..."
if [ -z "$ERST" ]; then docker tag "$(docker inspect "$(dc ps -q app)" --format '{{.Image}}')" speakling:vorher; cp docker-compose.prod.yml docker-compose.prod.yml.vorher; fi
cp $B/docker-compose.prod.yml docker-compose.prod.yml
docker tag speakling:$SHA speakling:latest
if ! dc up -d || ! { echo "[3/3] Warten, bis alles antwortet ..."; gesund; }; then
  echo "FEHLER: Die neue Fassung antwortet nicht. Protokoll:"; dc logs --tail 30 app || true
  if [ -z "$ERST" ]; then echo "Rolle zurück ..."; zurueck; gesund && echo "Die vorherige Fassung läuft wieder." || echo "ACHTUNG: Auch die vorherige antwortet nicht!"; fi
  exit 1
fi
docker images --format '{{.Repository}}:{{.Tag}}' speakling | grep -vE ":(latest|vorher|$SHA)$" | xargs -r docker rmi >/dev/null 2>&1 || true
echo "      gesund"
"""

ZURUECK = GEMEINSAM + r"""
docker image inspect speakling:vorher >/dev/null
zurueck
gesund && echo "Die vorherige Fassung läuft wieder."
"""

# Werte kommen über die Standardeingabe, nie über die Befehlszeile. Der Signaturschlüssel entsteht auf dem Server.
ZUGANG = r"""
import json, os, secrets, sys
neu = json.load(sys.stdin); d = "/docker/speakling"; p = d + "/.env"
os.makedirs(d, mode=0o700, exist_ok=True)
alt = dict(z.split("=", 1) for z in open(p).read().splitlines() if "=" in z) if os.path.exists(p) else {}
w = {**alt, **neu}; w.setdefault("SPEAKLING_SECRET", secrets.token_hex(32))
fd = os.open(p + ".neu", os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
with os.fdopen(fd, "w") as f: f.write("".join(f"{k}={v}\n" for k, v in w.items()))
os.replace(p + ".neu", p); print("Gespeichert:", ", ".join(sorted(w)))
"""


def ssh(befehl, daten):
    exe = "ssh"
    if os.name == "nt":  # Windows-OpenSSH spricht mit dem SSH-Agenten von 1Password
        exe = os.path.join(os.environ.get("SYSTEMROOT", r"C:\Windows"), "System32", "OpenSSH", "ssh.exe")
    args = [exe, "-T", "-a", "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes", "-o", "ConnectTimeout=12", "-o", "ServerAliveInterval=20"]
    if CFG.get("SSH_KEY"):
        args += ["-o", "IdentitiesOnly=yes", "-i", Path(CFG["SSH_KEY"]).expanduser().as_posix()]
    return subprocess.run([*args, CFG["SSH_HOST"], befehl], input=daten).returncode


def git(*args, roh=False):
    p = subprocess.run(["git", "-C", str(ROOT), *args], capture_output=True)
    if p.returncode:
        sys.exit(f"git {' '.join(args)}: {p.stderr.decode('utf-8', 'replace').strip()}")
    return p.stdout if roh else p.stdout.decode("utf-8").strip()


def apps_gleich():
    if fehler := gleichstand.pruefen():
        sys.exit("Windows und Mac passen nicht zusammen, nichts ausgerollt:\n- " + "\n- ".join(fehler))


def ausrollen():
    apps_gleich()
    if git("status", "--porcelain"):
        sys.exit("Es gibt nicht gesicherte Änderungen. Erst committen.")
    git("fetch", "-q", "origin")
    if git("rev-parse", "HEAD") != git("rev-parse", "origin/main"):
        sys.exit("Dieser Commit ist nicht der Stand von main auf GitHub. Bitte release.bat verwenden.")
    sha = git("rev-parse", "--short=12", "HEAD")
    print(f"Übertrage Commit {sha} ...", flush=True)
    ziel = "/docker/speakling/.build"
    if ssh(f"rm -rf {ziel} && mkdir -p {ziel} && tar -xzf - -C {ziel}", git("archive", "--format=tar.gz", "HEAD", roh=True)):
        sys.exit("Übertragung fehlgeschlagen. Auf dem Server wurde nichts umgeschaltet.")
    if ssh("bash -s", f"SHA={sha}\n{AUSROLLEN}".encode()):
        sys.exit("Ausrollen fehlgeschlagen, siehe oben.")
    url = f"https://{CFG['DOMAIN']}"
    for _ in range(20):  # beim ersten Mal holt Traefik noch das Zertifikat
        try:
            with urllib.request.urlopen(url + "/api/health", timeout=15) as r:
                if json.load(r).get("version") == sha:
                    return print(f"Live: {url} (Commit {sha})")
        except (OSError, ValueError):
            pass
        time.sleep(3)
    sys.exit(f"Der Container läuft, aber {url} liefert die neue Fassung nicht. Gibt es den DNS-Eintrag?")


def live():
    if git("rev-parse", "--abbrev-ref", "HEAD") != "main":
        sys.exit("Live geht nur der Branch main.")
    apps_gleich()
    if git("status", "--porcelain"):
        sys.exit("Es gibt nicht gesicherte Änderungen. Erst committen.")
    git("push", "origin", "main")  # scheitert, wenn auf GitHub Neueres liegt
    ausrollen()


def zugang():
    pw = CFG.get("SPEAKLING_PASSWORD") or getpass.getpass("Neues Passwort für Speakling (ab 12 Zeichen): ")
    if not re.fullmatch(r"[\w.:/-]{12,200}", pw, re.ASCII):
        sys.exit("Mindestens 12 Zeichen, nur Buchstaben ohne Umlaute, Ziffern und . : / _ -")
    daten = json.dumps({"SPEAKLING_PASSWORD": pw, "DOMAIN": CFG["DOMAIN"]}).encode()
    sys.exit(eintragen(daten))


def eintragen(daten):
    return ssh("python3 -c '%s'" % ZUGANG.replace("'", "'\\''"), daten)


def glaetten():
    key = CFG.get("ANTHROPIC_API_KEY") or getpass.getpass("API-Schlüssel von platform.claude.com: ")
    if not re.fullmatch(r"sk-ant-[\w-]{20,300}", key, re.ASCII):
        sys.exit("Das sieht nicht nach einem Schlüssel von Anthropic aus (beginnt mit sk-ant-).")
    if eintragen(json.dumps({"ANTHROPIC_API_KEY": key}).encode()):
        sys.exit("Der Schlüssel ließ sich nicht speichern.")
    sys.exit(ssh("bash -s", (GEMEINSAM + 'dc up -d && gesund && echo "Glätten ist an."\n').encode()))


def konto(was, name):
    if not re.fullmatch(r"[\w .-]{1,40}", name):
        sys.exit("Der Name darf nur Buchstaben, Ziffern, Leerzeichen, Punkt und Bindestrich enthalten.")
    sys.exit(ssh("bash -s", (GEMEINSAM + f'dc exec -T app python -m app.auth {was} "{name}"\n').encode()))


if __name__ == "__main__":
    for strom in (sys.stdout, sys.stderr):
        strom.reconfigure(encoding="utf-8")
    was = sys.argv[1] if len(sys.argv) == (3 if sys.argv[1:2] in (["vergessen"], ["admin"]) else 2) else ""
    if was in ("pruefen", "live", "ausrollen", "zurueck", "zugang", "glaetten", "vergessen", "admin") and not (CFG.get("SSH_HOST") and CFG.get("DOMAIN")):
        sys.exit("Es fehlt die Datei .deploy.env mit SSH_HOST und DOMAIN (Beispiel in der README).")
    if was == "ausrollen":
        ausrollen()
    elif was == "live":
        live()
    elif was == "zugang":
        zugang()
    elif was == "glaetten":
        glaetten()
    elif was == "vergessen":
        konto("passwort", sys.argv[2])
    elif was == "admin":
        konto("admin", sys.argv[2])
    elif was in ("pruefen", "zurueck"):
        sys.exit(ssh("bash -s", (PRUEFEN if was == "pruefen" else ZURUECK).encode()))
    else:
        sys.exit(__doc__)
