#!/bin/zsh
# Builds SikaProto.app: the CLI wrapped in an app bundle so macOS can grant it
# "System Audio Recording" (needed for the Core Audio tap). Ad-hoc signed, no Apple account.
set -euo pipefail
cd "$(dirname "$0")"
export DEVELOPER_DIR=/Library/Developer/CommandLineTools
swift build -c release

APP=build/SikaProto.app
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS"
cp .build/release/sika-proto "$APP/Contents/MacOS/sika-proto"
cat > "$APP/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key><string>dev.sika.proto</string>
  <key>CFBundleName</key><string>SikaProto</string>
  <key>CFBundleExecutable</key><string>sika-proto</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>0.1</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>LSMinimumSystemVersion</key><string>14.2</string>
  <key>LSUIElement</key><true/>
  <key>NSAudioCaptureUsageDescription</key>
  <string>Sika listens to what your Mac is playing to recognise the song with Shazam and show synced lyrics.</string>
</dict>
</plist>
PLIST
codesign --force --sign - "$APP"
echo "built $APP"
