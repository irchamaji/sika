# Changelog

All notable changes to sika. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and versions follow
[Semantic Versioning](https://semver.org/spec/v2.0.0.html): the major version
stays 0 until launch.

Each installed or distributed build gets a git tag `v<version>+<build>`
(e.g. `v0.3.1+4`). The build number never resets. How to cut a build:
[README → Versioning](README.md#versioning).

> **Numbering.** Builds 1–4 were numbered and tagged on 13 Nov 2026, after the
> fact, one per milestone commit. Those app bundles still report version
> `0.1` with the commit hash as build number.

## [Unreleased]

## [0.10.0+25] - 2026-12-08

### Added
- **In-app updates** (Mac, Sparkle): Sika checks the latest GitHub release at
  start and about once a day, and installs when you agree. Menu → Check for
  Updates…, and a switch in Settings → About. `release-github.sh` now publishes
  a signed `appcast.xml`. Debug: `--paused` starts without capturing audio.
- **Updates from GitHub** (Windows): no update source needs to be typed in any
  more. Sika checks at start and once a day, shows a notification, and installs
  only after you confirm. Tray → Check for Updates…, and a switch in
  Settings → About.

Copies of 0.9.11 or older need one manual install to get this.

## [0.9.11+24] - 2026-12-08

### Added
- **GitHub releases**: `scripts/release-github.sh` publishes the tagged build
  on GitHub with both installers, `Sika-mac.dmg` (Mac) and
  `Sika-win-Setup.exe` (Windows), plus the Velopack update files.
- **MIT license** (`LICENSE`): Sika is open source.
- **Lyrics window** (Windows), as on the Mac (0.8.0–0.9.10): tray → Show
  Lyrics Window (off by default) opens every line of the song, large, Apple
  Music style: title card before the first line (Rise / Fade / Zoom / None,
  1 s lead-in), the current line in the upper third or middle, other lines
  dimmed and blurred, a wave when the line changes (same ease curve), blurred
  artwork / gradient / solid background, and a bottom bar (− / offset / +,
  versions, Aa appearance, full screen, close) that fades when the mouse is
  still. No title bar; drag to move. Full screen: double-click, F or F11
  (Esc leaves) covers the screen and hides the taskbar. Settings → Lyrics
  Window has the same appearance form with Replay. Debug: `--show stage`,
  `stage-full-screen`, `stage-appearance`, `stage-versions`, `settings-stage`;
  `--render-preview` writes `stage-*.png`.
- **Find Another Version…** (Windows), as on the Mac (0.9.0): replaces Choose
  Other Lyrics; in the tray menu, the panel buttons, Show All Lyrics… and the
  lyrics window. One click uses a version and the list stays open.
- **Timing and lyrics choice stick to the song** (Windows), as on the Mac:
  per-song prefs and the picked version are also kept under an artist + title
  key; Reload Lyrics forgets the pick. Tests mirror the Swift ones.
- **README → Pear Desktop**: what the Pear Desktop (YouTube Music) link does,
  where to get Pear Desktop, and the setup steps; the release notes point to it.

### Changed
- **README rewritten for users and contributors**: what Sika is, download
  links, features, shortcuts, how it works, privacy, technical overview,
  build from source, contributing and credits. The Dynamic Lyrics research
  moved to a Background section at the end.

## [0.9.10+23] - 2026-11-18

### Added
- **App icon** (Mac): Sika now has its own icon in Finder, Launchpad,
  Spotlight and permission dialogs instead of the generic one. It is drawn by
  `scripts/make-icon.swift` (white note on a purple-to-pink squircle, macOS
  icon grid, 16–1024 px).

### Changed
- **Windows icon redrawn** from the same source as the Mac icon (same design,
  a little smoother).

- **Lyrics window line change easing** (Mac): the lines now start moving with
  a little ease-in and settle with a long, smooth ease-out (cubic-bezier
  0.25, 0, 0.1, 1) instead of a spring; same duration (99 % at ~0.45 s), no
  overshoot. The current line's highlight uses the same curve.

### Fixed
- **Floating lyrics panel keeps its exact position** (Mac): placed low on the
  screen (over the Dock area) or near the menu bar, it came back nudged
  inward after every launch, and that nudged spot overwrote the saved one.
  The panel now saves its frame itself on every move or resize and restores
  it exactly; only a frame that's no longer on any screen (display
  unplugged) falls back to the default bottom-centre spot. The old saved
  position is carried over.

## [0.9.9+22] - 2026-11-17

### Changed
- **Lyrics window clicks back to 0.9.3** (Mac): the first-click rule of
  0.9.7–0.9.8 is gone (it made the buttons need two clicks); a click on the
  unfocused window uses the button again, as in 0.9.3. The bar staying while
  clicked or hovered (0.9.4) stays.

## [0.9.8+21] - 2026-11-17

### Fixed
- **Lyrics window buttons needed two clicks while it looked focused** (Mac):
  with an Aa or versions popover open, the popover has the keyboard, so the
  0.9.7 first-click rule swallowed the click on the bar. A click while one of
  the window's own popovers (or sheets) is focused now closes it and reaches
  the button. Each first click is logged (app active, key window, used or
  not) to find any other case.

## [0.9.7+20] - 2026-11-17

### Changed
- **Lyrics window: first click only focuses it** (Mac), like any Mac window:
  a click on the window while it isn't focused brings it forward, the next
  click uses the button. This replaces the timing workarounds of 0.9.4–0.9.6
  (delays, "focused 0.6 s ago", reopen-once), so popovers open at once and
  never flash shut. Done with the standard AppKit rule (`acceptsFirstMouse`
  false on the window's hosting view).

## [0.9.6+19] - 2026-11-17

### Fixed
- **Lyrics window popover buttons were slow** (Mac): 0.9.5 delayed a popover
  whenever the window had become key in the last 0.6 s, which also happens
  each time a popover closes, so clicks in a focused window waited too. Now
  the window notes on mouse down whether that click is the one focusing it;
  only such a click opens its popover a moment later, every other click opens
  it at once.

## [0.9.5+18] - 2026-11-17

### Fixed
- **Popover still flashed shut on the first click** (Mac): 0.9.4's check
  ("is the window focused?") already said yes, because a click makes the
  window key on mouse down, while the activation still settles after the
  button fires. Now the window counts as focused only 0.6 s after it (or the
  app) became active; until then the popover opens 0.35 s later. And a popover
  that closes by itself within 0.5 s of opening opens again, once.

## [0.9.4+17] - 2026-11-17

### Fixed
- **Lyrics window bar hid while in use** (Mac): it hid 2.5 s after the
  pointer last moved, even while you kept clicking − / +. Clicks now count as
  activity, and the bar stays while the pointer is over it.
- **Appearance / versions popover flashed shut** (Mac): with the window not
  focused, the first click opened the popover and the window's activation
  closed it at once. The click now focuses the window first and opens the
  popover a moment later.

## [0.9.3+16] - 2026-11-17

### Changed
- **Lyrics window: no title bar** (Mac): full screen is now Sika's own
  instead of macOS's, so the menu bar and a title bar with the window buttons
  no longer slide down when the pointer reaches the top. The window covers its
  screen and hides the Dock and the menu bar while Sika is the active app
  (F, ⌃⌘F, double-click or the bar button; Esc leaves). In a window the
  close / minimise / zoom buttons are hidden too: the bottom bar has a close
  button (✕), and ⌘W and the menu toggle still close it. The window opens in
  a window again after it was closed in full screen.

## [0.9.2+15] - 2026-11-17

### Fixed
- **Lyrics window held the title too long** (Mac): during an instrumental
  intro the title card stayed until the first line was being sung, so the
  lines appeared only as they started. The title now gives way 1 s before the
  first words (`LyricsLeadIn`): the lines come in with the first one readable
  but not lit, and it lights up when it is sung. A song that starts singing
  at once shows its lines at once. The floating panel already showed the
  first line under the title (with "Show the next line" on).

## [0.9.1+14] - 2026-11-17

### Changed
- **Lyrics window buttons** (Mac): timing (− / offset / +), Find Another
  Version, Appearance and Full Screen moved from the top-right corner to a bar
  at the bottom centre. The offset now always shows (+0.00 s dimmed). The bar
  still fades out when the mouse is still.

## [0.9.0+13] - 2026-11-17

### Added
- **Find Another Version…** (Mac): when LRCLIB's best match is wrong (other
  lyrics, other length, bad timing), pick another version from a list:
  best match first, synced or plain, the first lines, its length and how far
  that is from the song's (when Pear Desktop says how long the song is). One
  click uses a version and the list stays open, so the next one is one click
  away; "Synced only" hides versions without timing, and a search field finds
  others. In the menu (under Show All Lyrics…), as a button on the floating
  panel and in the lyrics window, and in Show All Lyrics… (was "Choose Other
  Lyrics…").

### Changed
- **Timing and lyrics choice stick to the song** (Mac): the timing you set
  (− / +, Reset, click-to-sync), Instrumental and the version you picked were
  kept only for that exact id. They are now also kept per song (artist and
  title), so the same song played from another YouTube video or recognised by
  Shazam gets them too. A song's own setting still wins over one made under
  another id. Reload Lyrics forgets the picked version.

## [0.8.2+12] - 2026-11-17

### Added
- **Lyrics window → timing buttons** (Mac): − and + next to the Aa and full
  screen buttons move the lyrics 0.25 s later or earlier for this song, as in
  the menu and the floating panel. While the timing isn't zero, the offset
  (e.g. `+0.50 s`) shows between them.

## [0.8.1+11] - 2026-11-17

### Fixed
- **Lyrics window → Intro animation** (Mac): choosing Rise, Fade, Zoom or None
  showed nothing, because the intro only plays when a song starts. A new
  choice now plays at once in the open lyrics window; with no song's lyrics
  on screen, sample lyrics show it for a few seconds. Settings → Lyrics Window
  has a Replay button too (while the window is open), like the Aa popover.

## [0.8.0+10] - 2026-11-17

### Added
- **Show Lyrics Window** (Mac): a new menu toggle (⌥⌘L in the menu, off by
  default) opens a window with every line of the song, large, Apple Music
  style: the current line sits in the upper third (or the middle) and the
  other lines dim and blur around it, scrolling in a short wave. It can go
  full screen (green button, double-click, F or ⌃⌘F; Esc leaves). Before the
  first line it shows the song's title card, which then animates into the
  first line (Rise, Fade, Zoom or None). Background: blurred cover art, a
  gradient or a solid colour. Settings → Lyrics Window, or the Aa button in
  the window, sets size, font, bold, alignment, line spacing, colours, how
  visible and blurred the other lines are, pronunciation, the corner title
  and the intro animation. Closing the window turns the toggle off.

- **Listen To → YouTube Music App (Pear Desktop), Then PC Audio** (Windows):
  the Mac feature from 0.7.0+9, ported. While Pear Desktop plays, the song,
  its length and its exact position come from its API Server plugin; Shazam
  and Windows' media controls hint are not used meanwhile. When Pear Desktop
  is paused while something else plays, or isn't running, Sika recognises what
  the PC plays as before. The token is kept in
  `%APPDATA%\Sika\pear-desktop-token`. Settings explains the setup; the tray
  menu says when Pear Desktop needs Allow or a restart; Copy Diagnostics shows
  the link state. `sika-cli listen --pear` does the same in the terminal.

- **Pause Listening** (Windows), as on the Mac since 0.5.1+7: tray menu →
  Pause Listening, above Listen To, stops capture completely (and the Pear
  Desktop link), so nothing is fingerprinted or sent to Shazam. The item then
  reads "Resume Listening", the tray icon becomes a crossed-out note, and the
  menu says "Listening paused". Choosing another Listen To mode while paused
  takes effect on Resume. Not remembered across launches.

- `sika-cli record <dir> [seconds] [--mic]` (Windows): saves what the capture
  delivers and what the engine hears, and asks Shazam about each.

### Fixed
- **Pear Desktop: lyrics jumped far ahead for a moment after a song change**
  (Mac and Windows): Pear Desktop's PLAYER_INFO message carries the video
  element's time too (seen: 822 s into a 245 s song). Only its whole-second
  ticks set the position now; after connecting or a song change the lyrics
  wait for the first tick (under a second).
- **Listening to the microphone recognised nothing on laptops with a
  microphone array** (Windows): the driver's voice processing gated music out
  and cut everything above ~4 kHz (Intel Smart Sound on an Acer TravelMate).
  Sika now asks Windows for a raw microphone stream when the device offers
  one, like the Mac's unprocessed input: the same song went from no match to a
  match in about 10 s.

### Changed
- **Shorter tray menu** (Windows), as on the Mac: no song title and current
  lyric line at the top; the state line only shows while no song is known or
  with a warning, and the separator under it hides when there is nothing to say.
- **LRCLIB picks the version timed for the song being played** (Windows) when
  its length is known, with the Mac's scoring.

## [0.7.0+9] - 2026-11-14

### Added
- **Listen To → YouTube Music App (Pear Desktop), Then Mac Audio** (Mac): while
  [Pear Desktop](https://github.com/pear-devs/pear-desktop) plays, Sika takes
  the song, its length and its exact position from Pear Desktop's API Server
  plugin instead of Shazam. The lyrics stay in time through seeks and pauses
  (measured: Pear Desktop reports whole seconds 0–250 ms late; Sika locks onto
  the earliest of the last 8, so it runs at most ~60 ms behind). When Pear
  Desktop is paused while something else plays, or isn't running, Sika
  recognises what the Mac plays as before. Setup: in Pear Desktop turn on
  Plugins → API Server, quit and reopen it once (it only sends positions
  after a restart), then click Allow when it asks about "sika". The token is
  kept in `~/Library/Application Support/sika/pear-desktop-token`. The menu
  says when Pear Desktop needs that Allow or that restart.
  `sika-cli listen --pear` does the same in the terminal.

### Changed
- **Shorter menu** (Mac): the menu no longer repeats the song title and the
  current lyric line (with its pronunciation) at the top; the menu bar and the
  panel already show them. The top of the menu now only says what Sika is
  doing when no song is known yet ("Listening…", "Identifying song…",
  "Listening paused") and any warning, and the line under it hides when there
  is nothing to say.
- **LRCLIB picks the version timed for the song being played** when its
  length is known (from Pear Desktop; Shazam doesn't give one): the entry
  closest in length wins, and one more than 15 s off ranks below plain lyrics
  of the right length, as in Pear Desktop's own lyrics plugin.

## [0.6.0+8] - 2026-11-14

### Changed
- **Pronunciation layout in the lyrics panel** (Mac and Windows): Japanese,
  Korean and Chinese lines now read as the pronunciation, large and in the
  text colour, with the original script small above it (in the secondary
  colour). The next line shows its pronunciation too, laid out the same way,
  instead of the script alone. The Settings toggle now reads "Show
  pronunciation for Japanese / Korean / Chinese lines". The Windows panel was
  compiled on the Mac but not yet checked on the PC.

## [0.5.1+7] - 2026-11-14

### Added
- **Pause Listening** (Mac): menu → Pause Listening, above Listen To, stops
  capture completely, so nothing is fingerprinted or sent to Shazam (e.g.
  during a call). The menu item then reads "Resume Listening", the icon turns
  into a crossed-out note, and the menu says "Listening paused". Choosing
  another Listen To mode while paused takes effect on Resume. Not remembered
  across launches: Sika always starts listening.

### Fixed
- **Recognition loop on songs with a bogus LRCLIB length** (Mac and Windows):
  some LRCLIB entries say a song lasts 3 or 4 seconds (Senja Sudut Kota, Kami
  Belum Tentu). Sika took the song as finished right after finding it, found
  it again, and repeated that about twice a second: the lyrics and
  "Identifying…" flickered, and Shazam answered 429 Too Many Requests. A length
  shorter than 30 s or than the last timed line is now ignored.

## [0.5.0+6] - 2026-11-14

### Added
- **Listen to the microphone** (Mac and Windows): Sika can recognise music
  playing around you (a café, the office, a TV). Menu → Listen To, or
  Settings → General → Listen to, has three choices:
  - what the computer plays (the default; the microphone stays off),
  - the microphone only,
  - both: what the computer plays while it plays, and the microphone once the
    computer has been quiet for 3 seconds. It switches back as soon as the
    computer plays again. The microphone stays on the whole time.

  macOS asks for Microphone access the first time; on Windows, desktop apps
  must be allowed to use the microphone. When access is blocked, the panel and
  menu say "Sika can’t hear the microphone" and open the right privacy page.
  Windows media controls aren't used as a hint while the microphone is in use.
- `sika-cli listen --mic` and `--both` on both platforms.

### Fixed
- The test suite no longer writes fake songs ("Song A — Artist") into
  `~/Library/Logs/sika/sika.log`, so the log and Copy Diagnostics only show
  real listening (Windows tests already kept out of the log).
- Test-only `--pid` mode: tapping a process launched a moment earlier no longer
  fails with "pid → audio process failed"; the lookup retries for up to 3 s.

## [0.4.0+5] - 2026-11-14

### Changed
- The app reports its real version and a numeric build number (from
  `version.env`) instead of `0.1` and a commit hash.
- `scripts/install.sh` keeps the previous copy in `~/Backups/sika/` instead of
  deleting it.

### Added
- `scripts/bump-build.sh` and `scripts/tag-release.sh` for versioned builds.
- **Windows 11 port** in `windows/` (C# / .NET 10 / WPF), checked on a
  Windows 11 PC (W0): the same engine (Shazam fingerprint byte-identical to the Mac's),
  a tray icon with the same menu and the current line in its tooltip, the
  floating lyrics panel, Settings, Lyrics and Choose Lyrics windows, and an
  installer built on the Mac (`windows/scripts/publish.sh`). Plan and status:
  `docs/windows-port.md`.
- Windows: Sika uses Windows' media controls (Spotify, browsers, players) as a
  hint. When they move on to another song, Sika identifies it right away and
  switches on one match; while the same song is still playing, a very quiet
  passage no longer pauses the lyrics. Shazam still decides the song. On by
  default (Settings → General); `sika-cli media` shows what Windows reports.

### Fixed
- Lyrics no longer jump back and forth in the middle of a song (Mac and
  Windows). A re-match that puts the song somewhere else (Shazam sometimes places a clip
  at a repeated part, e.g. 15 s off) only moves the lyrics when the next match,
  3 s later, agrees; corrections of up to 1 s still apply at once.

## [0.3.1+4] - 2026-11-13

### Fixed
- No more false "can't hear your Mac" warning after a song ends: sika asks
  macOS for the real System Audio Recording status instead of guessing from
  silence. The status is logged and included in Copy Diagnostics.

## [0.3.0+3] - 2026-11-13

### Added
- **Lyrics window** (⌘⇧L): every line with timestamps and pronunciation;
  click the line being sung to sync, timing editor, and Choose Other Lyrics
  from LRCLIB with a free-text search. The choice sticks per song.
- Lyrics panel appearance: size up to 56 pt, font style, colours for the
  current and next line, background colour and opacity, hide hover controls.
- Copy Diagnostics (app state and recent log lines, never audio).
- `scripts/install.sh` installs `/Applications/Sika.app`.

### Changed
- The panel moves by dragging anywhere and resizes from its edges and corner.
- The menu is reorganised around the current song.

## [0.2.0+2] - 2026-11-13

### Added
- **Floating lyrics panel** on all Spaces and over full-screen apps, with a
  karaoke scroll, pronunciation under the current line and hover controls.
- Settings window: recognition interval, menu-bar lyrics, pronunciation, open
  at login, panel appearance.
- Global hotkeys (⌃⌥⌘ L, R, ], [, P).
- Permission onboarding when sika hears only silence.

## [0.1.0+1] - 2026-11-13

### Added
- First tracked build: menu-bar app that recognises what the Mac plays with
  free Shazam on system audio and shows synced LRCLIB lyrics, with
  pronunciation for Japanese, Korean and Chinese, per-song timing, local
  `.lrc` override, lyrics cache and history.
