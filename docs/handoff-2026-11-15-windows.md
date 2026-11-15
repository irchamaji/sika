# Handoff 2026-11-15 (Windows → Mac): Pear Desktop on Windows

Port of the Mac commit `ca6b330` (build 0.7.0+9) to `windows/`. No version bump and no tag: run
`scripts/bump-build.sh` and `scripts/tag-release.sh` on the Mac when this goes into a build. The CHANGELOG
entries are under `[Unreleased]`.

## What changed

- `Sika.Core/Player/PlayerLink.cs`, `TickLock.cs`, `PearDesktop.cs`: `IPlayerLink`, `PlayerLinkStatus`,
  `PlayerSong`, `PlayerSnapshot`, `TickLock`, `PearEvent` + `PearSong` + `PearDesktopModel`, and
  `PearDesktopLink` (`HttpClient` + `ClientWebSocket` on 127.0.0.1:26538; token in
  `%APPDATA%\Sika\pear-desktop-token`, `AppPaths.PearDesktopToken`).
- `RecognizedTrack.Duration` (optional, last parameter), `LrclibProvider.Score/Ranked/Best` with the Mac's
  length scoring.
- `NowPlayingEngine`: `player:` parameter (constructor and `Standard`), `Options.PlayerPauseHandover`,
  `FollowPlayer` and every `following` guard of the Swift tick. `NowPlaying.Player` / `FollowingPlayer`
  (part of `SameDisplay`).
- `Sika.App`: `ListenMode.PearDesktop` (loopback source + `PearDesktopLink`), Listen To item and tooltip,
  Settings caption and About "Recognition", `PlayerProblem` warnings, "Paused in YouTube Music",
  "Waiting for music (Pear Desktop isn’t running)", diagnostics line. Shorter tray menu: no title / lyric /
  pronunciation lines; the state line only without a song; the separator under it hides when empty.
- `sika-cli listen --pear` (prints 🎵 on each new song, with "(Pear Desktop)" when followed).
- Tests: `tests/Sika.Core.Tests/PlayerTests.cs` mirrors `PlayerTests.swift` one to one, plus one Windows-only
  test (`MediaControlsAreIgnoredWhileThePlayerLeads`). 151/151 pass on Windows.

## Checked live on the PC (Pear Desktop, API Server on)

- First run without a token: "WaitingForApproval" after ~1 s, Shazam identified the song meanwhile; after
  Allow the token was saved and Pear took over (`@ 223.1s from Pear Desktop (257s long)`), and LRCLIB picked
  a different entry (#7152631 instead of #9554250) thanks to the length.
- Next runs reuse the token without a dialog.
- Seek to 60 s / pause / play / seek to 120 s / next, driven through Pear's REST API: each logged within
  ~150 ms (`moved to 60.0s`, `paused at 66.0s`, `playing at 66.0s`, `moved to 120.1s`, new song at 0.0 s).
- Pear killed while playing: `Pear Desktop: NotRunning` → `is gone; recognising audio again`, Shazam
  identified the song from the ring buffer, then `silence → paused`.
- Tray app (dev build, Listen To = Pear Desktop): connected, followed the song; the panel showed the right
  line at 61 s (screenshot). The tray menu itself was not looked at by a person yet.

## Differences from the Mac (not changed silently)

1. **Denied wording.** Mac: "Pear Desktop denied access. Pause and resume listening to ask again". The
   Windows tray has no Pause Listening yet, so Windows says "… Quit and reopen Sika to ask again". Change it
   back when Pause Listening is ported.
2. **`PLAYER_INFO` position is used.** The brief says positions in PLAYER_STATE_CHANGED/PLAYER_INFO are
   video-element time and must not be used. The Swift `PearDesktopModel.apply(.info)` does pass the
   PLAYER_INFO position to `clock.setPlaying(...)` (and `noPositionsWhilePlayingMeansPearNeedsARestart`
   relies on it), so the port does the same. On connect mid-song it gave correct positions here (e.g. 110.0 s,
   then lyrics in time), but after many songs in one Pear session it could be off until the first tick
   (≤ 1 s later, because a tick > 1.5 s away resets the lock). Worth deciding on the Mac.
3. **A `0` tick just before a song change.** Seen twice: `Pear Desktop moved to 0.0s` / `0.1s` is logged
   for the *old* song ~200–300 ms before `VIDEO_CHANGED` arrives, i.e. Pear sends `POSITION_CHANGED 0` first.
   The old song's lyrics jump to the start for that moment. Probably the same on the Mac (same model code).
4. **Status names in logs/diagnostics** are C# enum names (`NotRunning`) instead of Swift raw values
   (`notRunning`).
5. **Token file permissions**: no 0600 equivalent; `%APPDATA%` is per-user already.
6. **WebSocket handshake refused** (if Pear rejected a bad token with an HTTP error instead of close 1008)
   would count as "not running" and retry in 5 s, as on the Mac; close 1008 removes the token and asks again.

## Later the same day: Pause Listening, and the other Mac features checked

- **Pause Listening** ported (tray item above Listen To, same texts as the Mac, crossed-out note icon). With
  it, difference 1 is gone: the "denied" wording is the Mac's again (Resume starts a new Pear Desktop link,
  which asks again). Pause and Resume were clicked through in the tray on the PC (Pear mode) and work.
- **Pronunciation layout (0.6.0+8)** checked with `--render-preview`: matches the Mac layout.
- **Microphone / both (0.5.0+6)**: switching works. The laptop's mic array (Intel Smart Sound) applies voice
  processing that gated music out and cut the highs, so Shazam never matched; Windows now opens the
  microphone in raw mode (`Sika.Windows/RawCapture.cs`) and a song from a phone matched in ~10 s. The Mac's
  microphone input has no voice processing either, so this brings Windows in line; worth checking that the
  Mac still matches as well on a MacBook mic. New `sika-cli record <dir> [s] [--mic]` (Windows only) for this.

## PLAYER_INFO position: no longer used (Windows and Mac source)

Difference 2 above happened for real in the tray app: after a song change Pear Desktop sent PLAYER_INFO
and Sika put "Minor Days" (245 s long) at **822.1 s** until the next tick 1.6 s later. With the user's
agreement, `PearDesktopModel` now ignores the PLAYER_INFO position (like PLAYER_STATE_CHANGED's): it only
sets playing/paused, and the first tick (≤ 1 s) sets the position. Changed in **both**
`windows/src/Sika.Core/Player/PearDesktop.cs` and `Sources/SikaCore/Player/PearDesktop.swift`, with a new
test `infoPositionIsNotTrusted` in both test suites. **The Swift change was written on Windows and has not
been compiled or run: run `swift test` on the Mac first.** Checked live on Windows: connecting mid-song waited
0.66 s for the first tick, then 228.4 s; `next` went to the new song at 0.0 s.

## Installed on the PC as 0.7.0 (9), without a bump

At the user's choice, `publish.ps1 -SkipTests` built **0.7.0-build.9** from version.env as it is, so this
Windows build carries everything above on top of the Mac's build 9 (tag `v0.7.0+9` = Mac commit
`ca6b330`, not this code). The installed 0.3.1 (4) updated to it from the app (Settings → About → Updates),
the first in-app update ever tested. Next Mac session: `bump-build.sh` + CHANGELOG version entry for the
`[Unreleased]` items + `tag-release.sh`; the PC can then update to that build the same way.

## Left for later

- Tray menu checked by the user in the installed build (no title / lyric at the top). Not yet seen: the
  warnings when Pear shows Allow or needs a restart.
- Microphone, still to check by hand: privacy switch off → "Sika can’t hear the microphone" (+ its button),
  and a headset connected mid-song (default input change). Listen To switching from the menu works.
- Japanese language feature: installed but needs a PC restart, then rerun `Sika.Windows.Tests`.
- Pause Listening on Windows (see §8).
