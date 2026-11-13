#!/bin/zsh
# Builds sika and installs it as /Applications/Sika.app, then launches it.
# The previous copy is kept in ~/Backups/sika/Sika-<version>-build<N>.app.
# The audio permission carries over between installs as long as the app is signed with the
# same "sika-dev" certificate (scripts/make-cert.sh).
# Run scripts/bump-build.sh first for every build you keep (README → Versioning).
#   scripts/install.sh            build + install + launch
#   SKIP_BUILD=1 scripts/install.sh   install the existing build/Sika.app
set -euo pipefail
cd "$(dirname "$0")/.."
DEST=/Applications/Sika.app
BACKUPS="$HOME/Backups/sika"

# A tagged build number belongs to its commit; building it again from another one means
# bump-build.sh was skipped.
source version.env
TAG="v$MARKETING_VERSION+$CURRENT_PROJECT_VERSION"
if git rev-parse -q --verify "refs/tags/$TAG" >/dev/null \
   && [[ "$(git rev-parse "$TAG^{commit}")" != "$(git rev-parse HEAD)" ]]; then
  echo "⚠︎ build $CURRENT_PROJECT_VERSION is already tagged $TAG on another commit; run scripts/bump-build.sh first." >&2
fi

[[ -n "${SKIP_BUILD:-}" ]] || scripts/build-app.sh

# Quit a running copy (by bundle id), whichever folder it runs from.
if pgrep -f "Sika.app/Contents/MacOS/Sika" >/dev/null; then
  osascript -e 'tell application id "dev.sika.app" to quit' >/dev/null 2>&1 || true
  for _ in {1..20}; do pgrep -f "Sika.app/Contents/MacOS/Sika" >/dev/null || break; sleep 0.25; done
  pkill -f "Sika.app/Contents/MacOS/Sika" 2>/dev/null || true
fi

# Keep the previous build instead of deleting it.
if [[ -d "$DEST" ]]; then
  old_plist="$DEST/Contents/Info.plist"
  old_version=$(/usr/libexec/PlistBuddy -c "Print CFBundleShortVersionString" "$old_plist" 2>/dev/null || echo unknown)
  old_build=$(/usr/libexec/PlistBuddy -c "Print CFBundleVersion" "$old_plist" 2>/dev/null || echo unknown)
  backup="$BACKUPS/Sika-$old_version-build$old_build.app"
  mkdir -p "$BACKUPS"
  if [[ -e "$backup" ]]; then
    backup="$BACKUPS/Sika-$old_version-build$old_build-$(date +%Y%m%d-%H%M%S).app"
  fi
  mv "$DEST" "$backup"
  echo "✓ previous copy kept as $backup"
fi

ditto build/Sika.app "$DEST"
codesign --verify "$DEST"
echo "✓ installed $DEST, Sika $(/usr/libexec/PlistBuddy -c "Print CFBundleShortVersionString" "$DEST/Contents/Info.plist") ($(/usr/libexec/PlistBuddy -c "Print CFBundleVersion" "$DEST/Contents/Info.plist"))"
open "$DEST"
echo "✓ launched. Look for ♪ in the menu bar."
