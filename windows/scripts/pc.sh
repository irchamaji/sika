#!/bin/zsh
#
# Runs the Windows port on the Windows PC from this Mac, over SSH (docs/windows-port.md §6).
#
#   windows/scripts/pc.sh <host> sync                 copy the working tree (windows/ + version.env + CHANGELOG.md)
#   windows/scripts/pc.sh <host> test                 sync, then all tests that don't need the desktop
#   windows/scripts/pc.sh <host> desktop [app args]   sync, then run in YOUR logged-in session (scheduled task):
#                                                       loopback tests + the app with the given args (default:
#                                                       --demo --show settings,lyrics --screenshot … --after 12 --count 3)
#                                                     and copy screenshots/results back to windows/dist/pc/
#   windows/scripts/pc.sh <host> install              copy dist/Releases to the PC (%USERPROFILE%\SikaReleases)
#
# <host> is an SSH host (e.g. an entry in ~/.ssh/config). One-time setup on the PC (as you, in PowerShell as admin):
#   Add-WindowsCapability -Online -Name OpenSSH.Server~~~~0.0.1.0; Start-Service sshd; Set-Service sshd -StartupType Automatic
#   winget install Microsoft.DotNet.SDK.10
# and add this Mac's public key to C:\Users\<you>\.ssh\authorized_keys (or C:\ProgramData\ssh\administrators_authorized_keys
# for an admin account). The desktop step needs you signed in on the PC (locked is fine for audio; screenshots need it unlocked).

set -euo pipefail
cd "$(dirname "$0")/../.."
host="${1:?usage: pc.sh <host> sync|test|desktop|install}"
cmd="${2:?usage: pc.sh <host> sync|test|desktop|install}"
shift 2
remote='sika-dev'                 # relative to the PC user's home folder (SSH starts there)
out=windows/dist/pc

sync() {
    echo "▸ sync to $host:$remote"
    local tgz
    tgz=$(mktemp -t sika-src).tgz
    COPYFILE_DISABLE=1 tar --exclude='bin' --exclude='obj' --exclude='dist' --exclude='.vs' -czf "$tgz" windows version.env CHANGELOG.md
    ssh "$host" "if not exist $remote mkdir $remote"
    scp -q "$tgz" "$host:$remote/src.tgz"
    ssh "$host" "cd $remote && tar -xzf src.tgz && del src.tgz"
    rm -f "$tgz"
}

case "$cmd" in
    sync) sync ;;

    test)
        sync
        echo "▸ tests on $host (no desktop needed)"
        ssh "$host" "cd $remote && dotnet test windows\\Sika.Windows.slnx --nologo --filter \"FullyQualifiedName!~LoopbackTests\" --logger \"console;verbosity=normal\""
        ;;

    desktop)
        sync
        args=("$@")
        (( ${#args} )) || args=(--demo --show settings,lyrics --screenshot "%USERPROFILE%\\$remote\\shots" --after 12 --count 3 --every 4)
        echo "▸ desktop run on $host: ${args[*]}"
        # A .cmd that the scheduled task runs in the interactive session.
        ssh "$host" "cd $remote && (if exist shots rmdir /s /q shots) & (if exist done.txt del done.txt) & mkdir shots"
        cat > /tmp/sika-desktop.cmd <<EOF
@echo off
cd /d "%USERPROFILE%\\$remote"
dotnet build windows\\src\\Sika.App -c Debug --nologo -v quiet > shots\\build.log 2>&1
dotnet test windows\\tests\\Sika.Windows.Tests --nologo --filter "FullyQualifiedName~LoopbackTests" --logger "console;verbosity=normal" > shots\\loopback-tests.log 2>&1
dotnet run --project windows\\src\\Sika.Cli -f net10.0-windows10.0.22621.0 -- loopback-test > shots\\loopback-cli.log 2>&1
windows\\src\\Sika.App\\bin\\Debug\\net10.0-windows10.0.22621.0\\Sika.exe ${args[*]} > shots\\app.log 2>&1
echo done > done.txt
EOF
        scp -q /tmp/sika-desktop.cmd "$host:$remote/desktop.cmd"
        ssh "$host" "schtasks /create /tn SikaDev /tr \"%USERPROFILE%\\$remote\\desktop.cmd\" /sc once /st 00:00 /it /f >nul && schtasks /run /tn SikaDev >nul"
        echo -n "  waiting"
        for i in {1..120}; do
            if ssh "$host" "if exist $remote\\done.txt (exit 0) else (exit 1)" 2>/dev/null; then break; fi
            echo -n "."; sleep 5
        done
        echo
        rm -rf "$out" && mkdir -p "$out"
        scp -q -r "$host:$remote/shots/*" "$out/" || true
        echo "Results in $out:"
        ls -1 "$out"
        ;;

    install)
        [[ -d windows/dist/Releases ]] || windows/scripts/publish.sh
        echo "▸ copy releases to $host:SikaReleases"
        ssh "$host" "if not exist SikaReleases mkdir SikaReleases"
        scp -q windows/dist/Releases/* "$host:SikaReleases/"
        echo "First install: run %USERPROFILE%\\SikaReleases\\Sika-win-Setup.exe on the PC."
        echo "Later: Settings → About → Updates → %USERPROFILE%\\SikaReleases → Check for Updates."
        ;;

    *) echo "unknown command: $cmd" >&2; exit 2 ;;
esac
