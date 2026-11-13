#!/bin/zsh
#
# Raises the build number (CURRENT_PROJECT_VERSION in version.env) by one, and
# optionally sets a new version (MARKETING_VERSION). Run it before every build
# you install or hand to someone (README → Versioning).
#
# Usage: scripts/bump-build.sh [--version X.Y.Z]
#   --version X.Y.Z   also set the version (semantic versioning, numbers only:
#                     macOS's CFBundleShortVersionString takes no "-beta")
#
# The build number never goes down and never repeats a tagged build.

set -euo pipefail
cd "$(dirname "$0")/.."
VERSION_FILE=version.env

new_version=""
while [[ $# -gt 0 ]]; do
    case "$1" in
        --version) new_version="${2:-}"; shift 2 ;;
        -h|--help) sed -n '2,11p' "$0"; exit 0 ;;
        *) echo "Unknown argument: $1" >&2; exit 2 ;;
    esac
done

source "$VERSION_FILE"
version=$MARKETING_VERSION
build=$CURRENT_PROJECT_VERSION
if ! [[ "$build" =~ '^[0-9]+$' ]]; then
    echo "CURRENT_PROJECT_VERSION in $VERSION_FILE is not a number (\"$build\")." >&2
    exit 1
fi
next=$((build + 1))

# Never reuse a build number that already has a tag.
highest_tagged=$(git tag --list 'v*+*' | sed 's/.*+//' | sort -n | tail -1)
if [[ -n "$highest_tagged" && $next -le $highest_tagged ]]; then
    echo "Build $next is not above the highest tagged build ($highest_tagged)." >&2
    exit 1
fi

if [[ -n "$new_version" ]]; then
    if ! [[ "$new_version" =~ '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$' ]]; then
        echo "Version must be X.Y.Z with numbers only (got \"$new_version\")." >&2
        exit 2
    fi
    sed -i '' "s/^MARKETING_VERSION=.*/MARKETING_VERSION=$new_version/" "$VERSION_FILE"
    version=$new_version
fi
sed -i '' "s/^CURRENT_PROJECT_VERSION=.*/CURRENT_PROJECT_VERSION=$next/" "$VERSION_FILE"

echo "sika $version ($next)"
echo "Add it to CHANGELOG.md, build, and after committing run scripts/tag-release.sh."
