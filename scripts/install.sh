#!/bin/zsh
# Builds sika and installs it as /Applications/Sika.app, then launches it.
# The audio permission carries over between installs as long as the app is signed with the
# same "sika-dev" certificate (scripts/make-cert.sh).
#   scripts/install.sh            build + install + launch
#   SKIP_BUILD=1 scripts/install.sh   install the existing build/Sika.app
set -euo pipefail
cd "$(dirname "$0")/.."
DEST=/Applications/Sika.app

[[ -n "${SKIP_BUILD:-}" ]] || scripts/build-app.sh

# Quit a running copy (by bundle id), whichever folder it runs from.
if pgrep -f "Sika.app/Contents/MacOS/Sika" >/dev/null; then
  osascript -e 'tell application id "dev.sika.app" to quit' >/dev/null 2>&1 || true
  for _ in {1..20}; do pgrep -f "Sika.app/Contents/MacOS/Sika" >/dev/null || break; sleep 0.25; done
  pkill -f "Sika.app/Contents/MacOS/Sika" 2>/dev/null || true
fi

rm -rf "$DEST"
ditto build/Sika.app "$DEST"
codesign --verify "$DEST"
echo "✓ installed $DEST"
open "$DEST"
echo "✓ launched. Look for ♪ in the menu bar."
