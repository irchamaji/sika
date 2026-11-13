#!/bin/zsh
# Creates a self-signed code-signing identity "sika-dev" (10 years) and imports it into a keychain.
#
# Why: macOS ties the "System Audio Recording" permission to the app's code signature.
# Ad-hoc signatures change on every build, so the permission is lost each rebuild.
# With a fixed certificate the designated requirement stays the same, and the grant sticks.
#
# Usage: scripts/make-cert.sh [keychain]   (default: your login keychain)
# No Apple account involved; the certificate is only trusted for signing your own builds.
set -euo pipefail
NAME="sika-dev"
KEYCHAIN="${1:-$HOME/Library/Keychains/login.keychain-db}"

if security find-certificate -c "$NAME" "$KEYCHAIN" >/dev/null 2>&1; then
  echo "✓ '$NAME' already exists in $KEYCHAIN"
  exit 0
fi

TMP=$(mktemp -d)
trap 'rm -rf "$TMP"' EXIT
cat > "$TMP/cfg" <<EOF
[req]
distinguished_name = dn
x509_extensions = ext
prompt = no
[dn]
CN = $NAME
[ext]
basicConstraints = critical, CA:false
keyUsage = critical, digitalSignature
extendedKeyUsage = critical, codeSigning
EOF

/usr/bin/openssl req -x509 -newkey rsa:2048 -nodes -days 3650 -config "$TMP/cfg" \
  -keyout "$TMP/key.pem" -out "$TMP/cert.pem" 2>/dev/null
PASS=$(/usr/bin/openssl rand -hex 16)
/usr/bin/openssl pkcs12 -export -inkey "$TMP/key.pem" -in "$TMP/cert.pem" -name "$NAME" \
  -out "$TMP/id.p12" -passout "pass:$PASS"
# -T lets codesign use the private key without a prompt.
security import "$TMP/id.p12" -k "$KEYCHAIN" -P "$PASS" -T /usr/bin/codesign >/dev/null

echo "✓ created '$NAME' in $KEYCHAIN"
echo "  (It shows as untrusted in Keychain Access. That's fine: signing works and TCC matches it.)"
