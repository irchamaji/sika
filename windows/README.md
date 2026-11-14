# Sika for Windows

The Windows 11 port of Sika: same engine (Shazam on system audio, LRCLIB lyrics, pronunciation), same floating
lyrics panel, menu and windows. Plan and decisions: [docs/windows-port.md](../docs/windows-port.md).

Written in C# / .NET 10 with WPF. It's a separate code base from the Mac app; the tests mirror the Mac's
`Tests/SikaCoreTests` case for case, and the Shazam fingerprint is byte-identical (same golden hash).

## Layout

| Path | What |
|---|---|
| `src/Sika.Core` | The engine, no Windows APIs (runs and is tested on the Mac too): `To16kMono` resampler, `AudioRing`, `FallbackAudioSource` + `InputArbiter` (the PC while it plays, else the microphone), `ShazamSignature`, `ShazamRecognizer`, scheduler, `NowPlayingEngine`, LRC/LRCLIB/local lyrics, stores, `Romanizer` + `Icu` |
| `src/Sika.Windows` | Windows-only pieces: `WasapiCaptureSource` with `WasapiLoopbackSource` (what the PC plays) and `WasapiMicrophoneSource` (what the microphone hears), `WinJapaneseReader` (WinRT JapanesePhoneticAnalyzer), `WinMediaSessions` (what the media controls say is playing: a hint for song changes) |
| `src/Sika.App` | The tray app (`Sika.exe`): `AppController` (tray icon + menu), `Panel/` (floating lyrics panel), `Windows/` (Settings, Lyrics, Choose Lyrics) |
| `src/Sika.Cli` | `sika-cli`: recognize a file, look up lyrics, romanize, listen, loopback self-test, media controls (`media`) |
| `tests/Sika.Core.Tests` | 132 tests, run anywhere (`dotnet test`) |
| `tests/Sika.Windows.Tests` | Japanese analyzer, Windows ICU, WASAPI loopback (Windows only) |
| `scripts/publish.ps1`, `scripts/publish.sh` | Build `Sika-win-Setup.exe` (Velopack) on the PC or the Mac |
| `scripts/pc.sh` | Optional: run tests / the app on the PC from the Mac over SSH |

## On the Mac

The .NET 10 SDK lives in `~/.dotnet` (installed with Microsoft's `dotnet-install.sh`).

```bash
export PATH="$HOME/.dotnet:$HOME/.dotnet/tools:$PATH"
```

Run the engine tests (no Windows needed):

```bash
dotnet test windows/tests/Sika.Core.Tests
```

Build everything, the WPF app included (compiles on macOS, runs only on Windows):

```bash
dotnet build windows/Sika.Windows.slnx
```

Recognize a song from a WAV file with the C# engine (convert other formats with `afconvert -f WAVE -d LEI16 in.mp3 out.wav`):

```bash
dotnet run --project windows/src/Sika.Cli -f net10.0 -- recognize song.wav 60 10
```

Build the installer (`windows/dist/Releases/Sika-win-Setup.exe`):

```bash
windows/scripts/publish.sh
```

## On the Windows PC

Windows work happens in a Claude Code session **on the PC**, with the repo pulled from GitHub.

One-time setup (PowerShell):

```powershell
winget install Git.Git Microsoft.DotNet.SDK.10
```

Install the Claude desktop app, then clone the repo and open a Claude Code session in that folder:

```powershell
git clone https://github.com/irchamaji/sika.git $HOME\dev\sika
```

```powershell
dotnet tool install -g vpk --version 0.0.1298
```

Every session: `git pull` first. Then:

```powershell
dotnet test windows\Sika.Windows.slnx
```

```powershell
dotnet run --project windows\src\Sika.Cli -f net10.0-windows10.0.22621.0 -- loopback-test
```

```powershell
dotnet run --project windows\src\Sika.App -- --demo --show settings,lyrics --screenshot windows\dist\shots --after 10 --count 3
```

Build and install the installer (`windows\dist\Releases\Sika-win-Setup.exe`):

```powershell
windows\scripts\publish.ps1
```

`scripts/pc.sh` (driving the PC from the Mac over SSH) still works if SSH is ever set up, but it isn't the main route.

## Debug switches (`Sika.exe`)

| Switch | What |
|---|---|
| `--demo` | Fake song with sample lyrics and synthetic audio: no music, network or Shazam needed |
| `--show settings,lyrics` | Open these windows at start |
| `--screenshot <dir> [--after 8] [--count 1] [--every 3]` | Capture the screen and a crop of the panel as PNGs (+ a JSON note of the state), then quit |
| `--render-preview <dir>` | Render the panel in 12 variants to PNGs, then quit |

Data: `%APPDATA%\Sika` (settings, history, lyrics cache, your `.lrc` files in `Lyrics\`). Log:
`%LOCALAPPDATA%\Sika\Logs\sika.log`.

## Differences from the Mac app

- No lyrics in the menu bar: the current line is the tray icon's tooltip; the menu is the same.
- No global shortcuts.
- The panel doesn't follow you to other virtual desktops.
- Windows needs no audio permission; the "can't hear" hint means no output device or a capture error, and it
  opens Sound settings.
- "Rounded" font: Windows has no rounded system font, so it uses Segoe UI Variable Display.
- Japanese readings come from Microsoft's dictionary, so a few words read differently.
