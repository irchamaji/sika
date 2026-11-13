#!/bin/zsh
#
# Tags the current commit as v<version>+<build> (e.g. v0.3.1+4), the build you
# just installed or handed to someone. Run it after the commit that holds that
# build's version and build number (README → Versioning).
#
# Usage: scripts/tag-release.sh [message]
#
# The tag stays local; push it yourself with `git push origin <tag>`.

set -euo pipefail
cd "$(dirname "$0")/.."

if [[ -n "$(git status --porcelain)" ]]; then
    echo "Commit your changes first: the tag must point at exactly what was built." >&2
    exit 1
fi

source version.env
version=$MARKETING_VERSION
build=$CURRENT_PROJECT_VERSION
tag="v$version+$build"

if git rev-parse -q --verify "refs/tags/$tag" > /dev/null; then
    echo "$tag already exists." >&2
    exit 1
fi
if ! grep -q "^## \[$version+$build\]" CHANGELOG.md; then
    echo "CHANGELOG.md has no \"## [$version+$build]\" section yet; rename [Unreleased] first." >&2
    exit 1
fi

git tag -a "$tag" -m "${1:-sika $version (build $build)}"
echo "Tagged $(git rev-parse --short HEAD) as $tag. Push with: git push origin \"$tag\""
