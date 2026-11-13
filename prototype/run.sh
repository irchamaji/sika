#!/bin/zsh
# Runs SikaProto.app with its output in this terminal.
# Launching through `open` makes the app (not Terminal) the process macOS asks
# for "System Audio Recording" permission.
#   ./run.sh listen                 # recognise whatever the Mac plays, every 10 s
#   ./run.sh listen --interval 5
#   ./run.sh recognize song.m4a 30 10
#   ./run.sh lyrics "Title" "Artist"
set -euo pipefail
cd "$(dirname "$0")"
[[ -d build/SikaProto.app ]] || ./build-app.sh
TTY=$(tty)
exec open -n -W --stdout "$TTY" --stderr "$TTY" build/SikaProto.app --args "$@"
