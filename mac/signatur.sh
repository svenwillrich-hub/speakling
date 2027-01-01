#!/bin/bash
# Legt einmalig ein eigenes Zertifikat „Speakling Signatur“ im Anmelde-Schlüsselbund an. build.sh nimmt es dann von selbst.
# Ohne festes Zertifikat hält macOS jeden neuen Build für ein anderes Programm und vergisst die Freigaben.
# Es gilt nur auf diesem Mac und ersetzt kein Entwicklerkonto bei Apple.
# Entfernen: security delete-identity -c "Speakling Signatur"
set -euo pipefail
name="Speakling Signatur"
if security find-certificate -c "$name" >/dev/null 2>&1; then echo "„${name}“ gibt es schon."; exit; fi

ordner=$(mktemp -d)
trap 'rm -rf "$ordner"' EXIT
cat > "$ordner/angaben" <<EOF
[req]
distinguished_name=wer
x509_extensions=wofuer
prompt=no
[wer]
CN=$name
[wofuer]
basicConstraints=critical,CA:false
keyUsage=critical,digitalSignature
extendedKeyUsage=critical,codeSigning
EOF
/usr/bin/openssl req -x509 -newkey rsa:2048 -nodes -days 7300 -config "$ordner/angaben" -keyout "$ordner/schluessel.pem" -out "$ordner/zertifikat.pem" 2>/dev/null
passwort=$(/usr/bin/openssl rand -hex 16)
/usr/bin/openssl pkcs12 -export -inkey "$ordner/schluessel.pem" -in "$ordner/zertifikat.pem" -name "$name" -passout "pass:$passwort" -out "$ordner/beides.p12"
security import "$ordner/beides.p12" -k "$HOME/Library/Keychains/login.keychain-db" -P "$passwort" -T /usr/bin/codesign >/dev/null
echo "„${name}“ angelegt."
