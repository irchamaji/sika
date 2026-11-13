# Handoff from the Windows PC session (2026-11-13 → 14)

For the Claude Code session on the Mac. Everything below is committed and pushed to `main`; `git pull` first.
Background: [windows-port.md](windows-port.md) (§7 decisions, §8 status and W0 results).

## Commits

| Commit | What |
|---|---|
| `b3a23f0` | fix: tray icon and hover preview on Windows (W0 steps 1–2) |
| `eb88787` | fix: make `publish.ps1` run in Windows PowerShell 5.1 (W0 steps 3–4) |
| `2e992b3` | docs: record W0 hands-on checks and install on the Windows PC |
| `08c10e5` | feat: use Windows media controls as a hint for song changes (Windows) |
| `a7ffd57` | fix: lyrics jump only when two matches agree (Windows) |

## 1. W0 on the PC: done, except Japanese

- `Sika.Core.Tests` pass on Windows (now 125). ICU (`icu.dll`) has Han-Latin; WASAPI loopback works, even with the
  output muted. Panel, Settings and Lyrics windows look right; WPF + Fluent theme is fine (no WinUI 3 needed).
- A song on YouTube in Chrome is identified in about 5 s with synced LRCLIB lyrics. The user checked click-through,
  drag/resize, hover buttons and the rest by hand.
- `Sika-win-Setup.exe` 0.3.1-build.4 was built on the PC and installed.
- **Japanese pronunciation fails on the PC**: `JapanesePhoneticAnalyzer` throws `CLASS_E_CLASSNOTAVAILABLE` because
  the Japanese IME dictionaries (`System32\IME\IMEJP\DICTS`) aren't there. The Japanese language was added but the
  dictionaries hadn't arrived yet. Postponed by the user. Without the analyzer the romanizer reads kanji as Mandarin
  (夜に駆ける → "yèni qūkeru"); most Windows users won't have Japanese installed, so a better fallback is worth doing.

Fixes found during W0 (Windows only, nothing to port):
- Tray icon threw on every frame: H.NotifyIcon's `IconSource` can't take a `RenderTargetBitmap` and disposes the
  previous `Icon`. `TrayIcons` now returns a fresh `System.Drawing.Icon` from cached ICO bytes.
- `--render-preview` "hover" showed no controls: `SetHovering(on, animate: false)`.
- `publish.ps1` didn't parse in Windows PowerShell 5.1 (UTF-8 without BOM read as ANSI; `→` broke a string). The
  script is ASCII-only now.

## 2. New (Windows only for now): media controls as a hint

`WinMediaSessions` (`windows/src/Sika.Windows`) polls `GlobalSystemMediaTransportControlsSessionManager` once a
second and gives the engine a `MediaHint` (app, title, artist, playing) through `NowPlayingEngine.Options.MediaHint`.
Shazam still decides the song; the hint is never used to look up lyrics (YouTube titles/channels aren't song
metadata) or to detect pauses (the silence gate is already fast).

- **Song change:** when the playing item changes, the engine listens `HintListenSeconds` (5 s) to the new audio only,
  re-identifies at once and accepts the new song on one match. Live check: YouTube "Next" → new song identified 7 s
  later (before: up to the 10 s re-match plus a 3 s confirmation).
- **Quiet passage:** while the item the song was matched on is still playing, sound below −50 dB no longer pauses
  the lyrics clock.
- Setting: General → "Use Windows media controls to notice song changes sooner" (on). Shown in Copy Diagnostics.
  `sika-cli media` prints what Windows reports.
- Tests: `MediaControlsSongChangeReidentifiesAndSwitchesOnOneMatch`,
  `QuietPassageKeepsTheClockRunningWhileTheSameItemPlays` (`windows/tests/Sika.Core.Tests/EngineTests.cs`).

**For the Mac (optional, decide with the user):** the same idea could use the Now Playing info on macOS, but
MediaRemote is private API; leave it unless the user asks.

## 3. Bug fix that the Mac app needs too: lyrics jumping mid-song

**User report:** "the title still shows but the vocals have started, so the lyrics are late; once synced, a re-match
makes them wrong again; it keeps happening, sometimes right, sometimes not."

**Cause:** every re-match of the same song set the lyrics clock to Shazam's position. Shazam sometimes places a clip
at a repeated part of the song. The log for *Love — Keyshia Cole* shows a +15.3 s / −15.3 s jump every 10 s:

```
00:14:21 engine: resync +15.3s → 95.0s
00:14:31 engine: resync -15.4s → 89.7s
00:14:41 engine: resync +15.3s → 115.1s
00:14:51 engine: resync -15.3s → 109.9s
```

A jump back puts the clock before the first lyric, so the panel shows the title while the singer is already singing.

**Fix (C#, `a7ffd57`, `NowPlayingEngine.cs`, the `SameTrack` case):**
- `|drift| ≤ MaxDirectCorrection` (1.0 s): correct the clock at once, as before.
- Bigger drift: store it as a candidate `(position, time)` and don't move. Switch the scheduler to the confirming
  phase (re-match in 3 s instead of 10 s).
- Next match agrees with the candidate (its position minus the time elapsed is within 1.0 s of it): jump, log
  `resync … (heard twice)`.
- A match that agrees with the clock, a no-match, a song switch or forgetting the song clears the candidate.
- Result: a one-off match elsewhere is ignored; a real seek is followed within about 3 s.
- Tests: `OneOffMatchAtAnotherPartOfTheSongDoesNotMoveTheLyrics`, `JumpHeardTwiceInARowMovesTheLyrics`.

**The Mac has the same bug:** `Sources/SikaCore/Playback/NowPlayingEngine.swift`, the `.sameTrack` case (around
line 379) sets `clock.set(posAtClipEnd, at: clipEnd)` on every match. Port the rule above and the two tests to
`Tests/SikaCoreTests` (CLAUDE.md: C# and Swift tests mirror each other). Not yet checked on the PC with real music.

## 4. To do on the Mac

1. Port the fix in §3 to Swift, with its two tests.
2. Add the four new C# engine tests to the "C# only" list in `windows-port.md` if they stay Windows-only (the two
   media-hint tests), so the mirroring rule stays honest.
3. A new build for the PC: `scripts/bump-build.sh`, CHANGELOG (the `[Unreleased]` section already lists the Windows
   changes), commit, push, then `scripts/tag-release.sh` after the build is installed. The PC can't build a new
   installer until the build number goes up: Velopack refuses `0.3.1-build.4` again.
4. Later: Windows CI (`windows-latest` runs the Windows tests, Japanese included), PowerShell versions of
   `bump-build`/`tag-release`, code signing decision, ARM64.
