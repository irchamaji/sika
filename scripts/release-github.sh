#!/bin/zsh
#
# Publishes the tagged build as a GitHub release with both installers:
#   Sika-mac.dmg         the Mac app (drag Sika to Applications)
#   appcast.xml          the Mac update feed (Sparkle), signed with the "sika" key in this Mac's
#                        Keychain; installed copies read it from releases/latest/download
#   Sika-win-Setup.exe   the Windows installer (Velopack), plus the Velopack feed files of this
#                        build (releases.win.json, the full .nupkg) so updates can later come from
#                        GitHub. The local delta isn't uploaded: it is against whatever build was
#                        last packed on this Mac, not the previous GitHub release.
# The file names stay the same on every release, so these links always give the newest build:
#   https://github.com/irchamaji/sika/releases/latest/download/Sika-mac.dmg
#   https://github.com/irchamaji/sika/releases/latest/download/Sika-win-Setup.exe
#
# Run it after scripts/tag-release.sh, on the tagged commit (README → Versioning). It pushes the
# tag if GitHub doesn't have it yet. The release notes are the build's CHANGELOG.md section.
#
# Usage: scripts/release-github.sh [--skip-tests] [--draft] [--dry-run]
#   --skip-tests   passed to windows/scripts/publish.sh
#   --draft        create the release as a draft (publish it on GitHub yourself)
#   --dry-run      build both installers into build/release, upload nothing (any tree, any commit)
# Needs: gh (logged in), ~/.dotnet + vpk (windows/scripts/publish.sh), the "sika-dev" certificate
# (scripts/make-cert.sh) and the Sparkle key (README → Updates).

set -euo pipefail
cd "$(dirname "$0")/.."

win_args=()
gh_args=()
dry=0
for arg in "$@"; do
    case "$arg" in
        --skip-tests) win_args+=(--skip-tests) ;;
        --draft) gh_args+=(--draft) ;;
        --dry-run) dry=1 ;;
        *) echo "Unknown option: $arg" >&2; exit 1 ;;
    esac
done

source version.env
version=$MARKETING_VERSION
build=$CURRENT_PROJECT_VERSION
tag="v$version+$build"

if (( ! dry )); then
if [[ -n "$(git status --porcelain --untracked-files=no)" ]]; then
    echo "Commit or stash your changes first: the release must be exactly the tagged build." >&2
    exit 1
fi
if ! git rev-parse -q --verify "refs/tags/$tag" > /dev/null; then
    echo "$tag doesn't exist; run scripts/tag-release.sh first." >&2
    exit 1
fi
if [[ "$(git rev-parse "$tag^{commit}")" != "$(git rev-parse HEAD)" ]]; then
    echo "HEAD is not $tag; check out the tagged commit first." >&2
    exit 1
fi
if gh release view "$tag" > /dev/null 2>&1; then
    echo "GitHub already has a release $tag." >&2
    exit 1
fi
fi

out=build/release
rm -rf "$out"
mkdir -p "$out"

# Release notes: this build's CHANGELOG.md section.
notes="$out/notes.md"
awk -v want="## [$version+$build]" '
    /^## \[/ { if (on) exit; if (index($0, want) == 1) { on = 1; next } }
    on { print }' CHANGELOG.md > "$notes"
cat >> "$notes" <<'EOF'

---
**Install.** Mac (macOS 14.2+): open `Sika-mac.dmg`, drag Sika to Applications. Sika isn't notarized, so the first time right-click Sika → Open (or System Settings → Privacy & Security → Open Anyway). Windows 11: run `Sika-win-Setup.exe` (SmartScreen: More info → Run anyway).

**YouTube Music.** Sika can follow [Pear Desktop](https://github.com/pear-devs/pear-desktop), the open-source YouTube Music desktop app, for the exact song and position (no Shazam, lyrics stay in time through seeks). Setup: in Pear Desktop turn on Plugins → API Server and restart it, choose Listen To → YouTube Music App (Pear Desktop) in Sika, then click Allow when Pear Desktop asks. Details: [README → Pear Desktop](https://github.com/irchamaji/sika#pear-desktop-youtube-music).
EOF

echo "▸ Mac app"
scripts/build-app.sh
# An update signed differently from the installed app would lose the audio permission.
if ! codesign -d -r- build/Sika.app 2>&1 | grep -q 'certificate leaf'; then
    echo "Sika.app is ad-hoc signed; releases need the sika-dev certificate (scripts/make-cert.sh)." >&2
    exit 1
fi
echo "▸ Sika-mac.dmg"
stage="$out/dmg"
mkdir -p "$stage"
ditto build/Sika.app "$stage/Sika.app"
ln -s /Applications "$stage/Applications"
hdiutil create -volname "Sika $version" -srcfolder "$stage" -fs HFS+ -format UDZO -ov "$out/Sika-mac.dmg" > /dev/null
rm -rf "$stage"

echo "▸ appcast.xml (Mac updates)"
feed="$out/appcast"
mkdir -p "$feed"
cp "$out/Sika-mac.dmg" "$feed/"
# Shown in the update window: this build's CHANGELOG section, without the install instructions.
sed '/^---$/,$d' "$notes" > "$feed/Sika-mac.md"
.build/artifacts/sparkle/Sparkle/bin/generate_appcast --account sika --maximum-deltas 0 --embed-release-notes \
    --download-url-prefix "https://github.com/irchamaji/sika/releases/download/${tag//+/%2B}/" \
    -o "$out/appcast.xml" "$feed"
grep -q 'sparkle:edSignature=' "$out/appcast.xml" || { echo "appcast.xml has no signature." >&2; exit 1; }
rm -rf "$feed"

echo "▸ Windows installer"
rel=windows/dist/Releases
pack="Sika-$version-build.$build"
if [[ -f "$rel/$pack-full.nupkg" ]]; then
    # Velopack refuses to pack a version its Releases folder already has.
    echo "  $pack is already packed in $rel; using it (built by windows/scripts/publish.sh)."
else
    # A dry run must not leave its package behind, or the real run couldn't pack this build again.
    if (( dry )) && [[ -d "$rel" ]]; then
        snapshot="$out/Releases.before"
        ditto "$rel" "$snapshot"
    fi
    windows/scripts/publish.sh "${win_args[@]}"
fi
win_files=("$rel/Sika-win-Setup.exe" "$rel/releases.win.json" "$rel/$pack-full.nupkg")
for f in "${win_files[@]}"; do
    [[ -f "$f" ]] || { echo "Missing $f" >&2; exit 1; }
done
cp "${win_files[@]}" "$out/"
if [[ -n "${snapshot:-}" ]]; then
    rm -rf "$rel" && mv "$snapshot" "$rel"
fi

if (( dry )); then
    echo; echo "Dry run: nothing uploaded. Files in $out:"; ls -lh "$out"
    exit 0
fi

if ! gh api "repos/{owner}/{repo}/git/ref/tags/${tag//+/%2B}" > /dev/null 2>&1; then
    echo "▸ push $tag"
    git push origin "refs/tags/$tag"
fi

echo "▸ GitHub release $tag"
gh release create "$tag" --verify-tag --title "Sika $version (build $build)" --notes-file "$notes" \
    "${gh_args[@]}" "$out"/Sika-mac.dmg "$out"/appcast.xml "$out"/Sika-win-Setup.exe "$out"/releases.win.json "$out/$pack-full.nupkg"
