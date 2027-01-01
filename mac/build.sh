#!/bin/bash
# Baut, testet und installiert die Mac-App. Braucht nur die Command Line Tools: xcode-select --install
#   ./build.sh                bauen, testen, nach ~/Applications legen und starten
#   ./build.sh --nur-bauen    nur mac/dist/Speakling.app
#   ./build.sh --selbsttest   echter Durchlauf gegen den lokalen Server (docker compose up), siehe Selftest.swift
# Mit einem eigenen Zertifikat bleiben die Freigaben von macOS über neue Fassungen hinweg erhalten. signatur.sh legt einmal eins an,
# danach nimmt build.sh es von selbst. Ein anderes: SIGNATUR="Name des Zertifikats"
set -euo pipefail
cd "$(dirname "$0")"
if [ -z "${SIGNATUR:-}" ] && security find-identity -p codesigning | grep -q '"Speakling Signatur"'; then SIGNATUR="Speakling Signatur"; fi

bauen() { swift build -q -c release --product "$@"; }

if [ "${1:-}" = "--selbsttest" ]; then
    ordner=$(mktemp -d)
    bauen Speakling --scratch-path .build/selbsttest -Xswiftc -DSELBSTTEST
    sprich() { say -v "$1" -o "$ordner/$2.wav" --data-format=LEI16@22050 "$3"; }
    sprich Anna kurz "Guten Tag, das ist ein kurzer Test. Der Text soll gleich im Fenster stehen."
    sprich Anna gespraech1 "Guten Morgen zusammen. Heute sprechen wir über den Umbau der Küche und die Kosten dafür."
    sprich Reed gespraech2 "Ich habe gestern mit dem Schreiner telefoniert. Er kann im März anfangen und braucht ungefähr zwei Wochen."
    sprich Anna gespraech3 "Sehr gut. Dann bestelle ich morgen die Geräte und schicke euch die Liste."
    echo "Bilder und Verlauf: $ordner"
    echo "Ohne „ton“ wartet der Test, bis 10 Sekunden niemand am Mac arbeitet. Dann eine Minute nichts anfassen."
    exec .build/selbsttest/release/Speakling "$ordner" "${2:-}"
fi

bauen Tests
.build/release/Tests
bauen Speakling

app=dist/Speakling.app
rm -rf "$app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp Info.plist "$app/Contents/"
cp speakling.icns "$app/Contents/Resources/"
cp .build/release/Speakling "$app/Contents/MacOS/"
codesign --force --sign "${SIGNATUR:--}" "$app" 2>/dev/null || { echo "Signieren hat nicht geklappt. Stimmt der Name in SIGNATUR? Übersicht: security find-identity -p codesigning"; exit 1; }
if [ "${1:-}" = "--nur-bauen" ]; then echo "Fertig: mac/$app"; exit; fi

ziel="$HOME/Applications/Speakling.app"
fassung() { codesign -dvvv "$1" 2>&1 | grep "^CDHash=" || true; }
neu=; if [ -d "$ziel" ] && [ "$(fassung "$ziel")" != "$(fassung "$app")" ]; then neu=ja; fi
# Die alte Fassung bringt laufende Aufnahmen noch zu Ende
if pkill -TERM -f "^$ziel/Contents/MacOS/Speakling"; then
    for _ in $(seq 120); do pgrep -f "^$ziel/Contents/MacOS/Speakling" >/dev/null || break; sleep 0.2; done
fi
mkdir -p "$HOME/Applications"
rm -rf "$ziel"
cp -R "$app" "$ziel"
if [ -z "${SIGNATUR:-}" ] && [ $neu ]; then
    # Ohne Zertifikat hält macOS jede Fassung für ein anderes Programm. Das alte Häkchen stünde noch da, wirkte aber nicht
    tccutil reset Accessibility "$(plutil -extract CFBundleIdentifier raw Info.plist)" >/dev/null 2>&1 || true
    echo "Neue Fassung: Bitte die Freigaben noch einmal erlauben, die Einstellungen von Speakling zeigen, welche."
fi
open "$ziel"
echo "Fertig. Speakling läuft und sitzt oben in der Menüleiste."
