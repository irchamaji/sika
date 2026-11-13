#!/bin/zsh
#
# Builds the Windows installer on this Mac (no Windows needed):
#   1. runs the core tests,
#   2. publishes Sika.exe for win-x64 (self-contained: no .NET install needed on the PC),
#   3. packs it with Velopack into windows/dist/Releases (Sika-win-Setup.exe + update files).
#
# The version comes from version.env, like the Mac app (README → Versioning). Velopack needs a version that
# always goes up, so the package version is <MARKETING_VERSION>-build.<CURRENT_PROJECT_VERSION> (e.g. 0.3.1-build.5).
#
# Usage: windows/scripts/publish.sh [--skip-tests]
# Needs: ~/.dotnet (the .NET 10 SDK) and the vpk tool (dotnet tool install -g vpk --version 0.0.1298).

set -euo pipefail
cd "$(dirname "$0")/../.."
export PATH="$HOME/.dotnet:$HOME/.dotnet/tools:$PATH" DOTNET_ROOT="$HOME/.dotnet" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
export DOTNET_ROLL_FORWARD=Major   # vpk 0.0.1298 targets .NET 9; run it on 10

skip_tests=0
[[ "${1:-}" == "--skip-tests" ]] && skip_tests=1

source version.env
version="$MARKETING_VERSION"
build="$CURRENT_PROJECT_VERSION"
pack_version="$version-build.$build"
out=windows/dist
publish="$out/publish"

if (( ! skip_tests )); then
    echo "▸ tests"
    dotnet test windows/tests/Sika.Core.Tests --nologo -v quiet
fi

echo "▸ publish Sika $version ($build) for win-x64"
rm -rf "$publish"
dotnet publish windows/src/Sika.App -c Release -r win-x64 --self-contained \
    -p:PublishReadyToRun=false -o "$publish" --nologo -v quiet

echo "▸ pack $pack_version"
notes="$out/release-notes.md"
mkdir -p "$out"
# The [Unreleased] section (or the section for this build) of CHANGELOG.md.
awk -v want="## [$version+$build]" '
    /^## \[/ { if (on) exit; if ($0 ~ /^## \[Unreleased\]/ || index($0, want) == 1) { on = 1; next } }
    on { print }' CHANGELOG.md > "$notes"
vpk "[win]" pack --packId Sika --packVersion "$pack_version" --packDir "$publish" --mainExe Sika.exe \
    --packTitle Sika --packAuthors Sika --icon windows/src/Sika.App/Assets/Sika.ico \
    --releaseNotes "$notes" --outputDir "$out/Releases" --shortcuts StartMenuRoot

echo
echo "Done: $out/Releases"
ls -1 "$out/Releases"
echo
echo "Install: copy Sika-win-Setup.exe to the PC and run it (Windows SmartScreen: More info → Run anyway)."
echo "Update:  copy the Releases folder to the PC and point Settings → About → Updates at it."
