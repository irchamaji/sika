#!/bin/zsh
# Launches build/Sika.app with its log in this terminal (it also writes ~/Library/Logs/sika/sika.log).
# Launching via `open` makes sika itself the process macOS asks for System Audio Recording.
#   scripts/run.sh               # normal: listens to everything the Mac plays
#   scripts/run.sh --pid 1234    # debug: tap one process only (muted)
set -euo pipefail
cd "$(dirname "$0")/.."
[[ -d build/Sika.app ]] || scripts/build-app.sh
TTY=$(tty)
exec open -n -W --stdout "$TTY" --stderr "$TTY" build/Sika.app --args "$@"
