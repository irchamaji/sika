#!/bin/zsh
# Builds build/Sika.app (release) and signs it.
# Signs with the "sika-dev" identity if present (stable → audio permission survives rebuilds),
# otherwise ad-hoc (works, but macOS asks for permission again after every rebuild).
#   SIKA_KEYCHAIN=/path/to.keychain-db  use a specific keychain for the identity
#   CONFIG=debug                        debug build
set -euo pipefail
cd "$(dirname "$0")/.."
export DEVELOPER_DIR=/Library/Developer/CommandLineTools
CONFIG="${CONFIG:-release}"
swift build -c "$CONFIG" --product Sika
BIN=$(swift build -c "$CONFIG" --show-bin-path)

APP=build/Sika.app
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS"
cp "$BIN/Sika" "$APP/Contents/MacOS/Sika"
# Version and build number come from version.env (README → Versioning).
source version.env
if ! [[ "$MARKETING_VERSION" =~ '^[0-9]+\.[0-9]+\.[0-9]+$' && "$CURRENT_PROJECT_VERSION" =~ '^[0-9]+$' ]]; then
  echo "version.env must hold MARKETING_VERSION=X.Y.Z and CURRENT_PROJECT_VERSION=<number>." >&2
  exit 1
fi
cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key><string>dev.sika.app</string>
  <key>CFBundleName</key><string>Sika</string>
  <key>CFBundleDisplayName</key><string>Sika</string>
  <key>CFBundleExecutable</key><string>Sika</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>${MARKETING_VERSION}</string>
  <key>CFBundleVersion</key><string>${CURRENT_PROJECT_VERSION}</string>
  <key>LSMinimumSystemVersion</key><string>14.2</string>
  <key>LSUIElement</key><true/>
  <key>NSAudioCaptureUsageDescription</key>
  <string>Sika listens to what your Mac is playing to recognise the song and show synced lyrics.</string>
  <key>NSMicrophoneUsageDescription</key>
  <string>When “Listen to Microphone” is on, Sika listens to music playing around you to recognise the song and show synced lyrics. Audio is only turned into a fingerprint, never saved.</string>
</dict>
</plist>
PLIST

IDENTITY="sika-dev"
KC_ARGS=()
[[ -n "${SIKA_KEYCHAIN:-}" ]] && KC_ARGS=(--keychain "$SIKA_KEYCHAIN")
if security find-certificate -c "$IDENTITY" ${SIKA_KEYCHAIN:-} >/dev/null 2>&1; then
  # No hardened runtime: not needed for local builds, and it would require extra entitlements.
  codesign --force --sign "$IDENTITY" "${KC_ARGS[@]}" "$APP"
  echo "✓ built $APP, Sika $MARKETING_VERSION ($CURRENT_PROJECT_VERSION) (signed: $IDENTITY)"
else
  codesign --force --sign - "$APP"
  echo "✓ built $APP, Sika $MARKETING_VERSION ($CURRENT_PROJECT_VERSION) (ad-hoc signed; run scripts/make-cert.sh so the audio permission survives rebuilds)"
fi
codesign -d -r- "$APP" 2>&1 | sed -n 's/^designated => /  designated requirement: /p'
