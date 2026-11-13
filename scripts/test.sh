#!/bin/zsh
# Runs the test suite with the Command Line Tools toolchain.
# Swift Testing ships in CLT but outside the default search path, so pass it explicitly;
# its Foundation cross-import overlay has no module there, so disable cross-import overlays.
# --no-parallel: the engine tests run in real time and get flaky when suites compete for CPU.
set -euo pipefail
cd "$(dirname "$0")/.."
export DEVELOPER_DIR=/Library/Developer/CommandLineTools
F=$DEVELOPER_DIR/Library/Developer/Frameworks
exec swift test -Xswiftc -Xfrontend -Xswiftc -disable-cross-import-overlays -Xswiftc -F -Xswiftc "$F" -Xlinker -F -Xlinker "$F" -Xlinker -rpath -Xlinker "$F" --no-parallel "$@"
