# sika MVP plan

**Goal:** a menu-bar Mac app that I use every day in place of Dynamic Lyrics. It recognises whatever the Mac plays (Shazam on system audio, re-matching every ~10 s) and shows synced lyrics in a floating panel and the menu bar. Personal use, free, no Apple Developer account.

**Starting point:** [prototype/](../prototype/README.md) already proves the hard parts: the Shazam fingerprint, the free endpoint, the system-audio tap, the silence gate, the clock, and LRCLIB.

## Defaults (change any of these before M0)

| Decision | Default | Why |
|---|---|---|
| macOS minimum | 14.2 | Core Audio taps. Translation (15+) stays optional |
| UI | SwiftUI for views, AppKit `NSPanel` / `NSStatusItem` for windows | A floating, non-activating, click-through panel needs AppKit |
| Build | SwiftPM + bundle script (no Xcode project) | Already works with Command Line Tools. Widgets come later and need Xcode |
| Dependencies | **None** (Apple frameworks only) | Hotkeys via Carbon, login item via `SMAppService`, cache as JSON files |
| Signing | **Self-signed "sika-dev" certificate** | Keeps the audio permission across rebuilds (ad-hoc loses it every build) |
| Recognizer | Unofficial Shazam behind a `Recognizer` protocol | Official ShazamKit can be swapped in later |
| Lyrics | LRCLIB + local `.lrc` override | Free, no keys |

## Project layout

```
sika/
├── Package.swift
├── Sources/
│   ├── SikaCore/            library, no UI, unit-tested
│   │   ├── Audio/           SystemAudioTap, To16kMono, AudioRing (silence gate)
│   │   ├── Recognition/     Recognizer protocol, ShazamSignature, ShazamClient, Scheduler
│   │   ├── Playback/        PlaybackClock, NowPlayingEngine (state machine, publishes state)
│   │   ├── Lyrics/          Lyrics model, LRC parser, LRCLIBProvider, LocalProvider, Ranker
│   │   └── Store/           Cache (lyrics per Shazam key), per-song offsets, history, settings
│   └── Sika/                the app
│       ├── App.swift        NSApplication + LSUIElement, wiring
│       ├── MenuBar/         status item (current line), menu
│       ├── Floating/        lyrics panel
│       ├── LyricsWindow/    full lyrics, scrolling + highlight, pick another match
│       ├── Settings/        SwiftUI settings window
│       └── System/          hotkeys, launch at login, permission onboarding
├── Tests/SikaCoreTests/     signature golden test, LRC parser, ranker, clock, scheduler
└── scripts/ build-app.sh, make-cert.sh, run.sh
```

## Milestones

### M0 · Foundation (small) ✅ done 2026-11-13
Delivered:
- `SikaCore` / `Sika` / `sika-cli` package.
- 30 passing tests (`scripts/test.sh`).
- `make-cert.sh` + `build-app.sh` signing, verified: designated requirement = identifier + certificate leaf.
- `Sika.app` identified a song and loaded lyrics from a live tap.

Fixed on the way: clip length is now measured in captured samples, not wall-clock time.

Confirmed by you on 2026-11-13: the `sika-dev` certificate is in your login keychain, the app runs with real players, and the permission survives a rebuild.

Carried into M1: check the muted-system-volume behaviour.
- Split the prototype into `SikaCore` + `Sika`. Move the prototype code over and add tests:
  - signature encoding golden file,
  - LRC parsing edge cases,
  - clock maths.
- `make-cert.sh`: guides creation of the self-signed code-signing certificate (you approve it in Keychain), and `build-app.sh` signs with it.
- **Done when:** `swift test` passes, and `Sika.app` launches as a menu-bar icon that logs matches. The permission survives a rebuild.

### M1 · Engine hardening (medium) ✅ built 2026-11-13. Pending: your 1-hour real-use check

Delivered:
- `RecognitionScheduler` (pure). Intervals: 4 s searching, 5 s for the first 20 s of a song, 10 s steady, 3 s when confirming. It honours Shazam's `retryms` (capped at 60 s) and backs off exponentially on errors or offline (2 → 60 s).
- `TrackSwitcher` (pure): a different song must match twice, unless the clip came within 30 s after a silence.
- Re-check clips are 7 s (first identification uses 10 s). In a gapless mix the change was noticed 6 s after it happened and switched at 9 s (was 19 s).
- Song end: a position past the LRCLIB duration + 8 s forgets the song. With no duration, 3 misses → *uncertain* and 6 misses → forget.
- Lyrics chain: local `.lrc` (`~/Library/Application Support/sika/Lyrics`, named "Artist - Title.lrc" or "Title.lrc") → cached LRCLIB (misses re-checked after 3 days). Plain-lyrics and instrumental info are carried through.
- Per-song offset (±0.25 s, saved), per-song instrumental flag, reload lyrics, history (last 200).
- Menu: timing ± / reset, Instrumental, Reload Lyrics, Recent Songs, live audio level, Open Lyrics Folder.
- 52 tests, including engine tests for the two-match rule, offset, song end, backoff and the uncertain state.

Bug caught by the new tests: the "fresh after silence" check treated "no silence seen" as fresh, which would have disabled the two-match rule.

Your checks:
- A 1-hour mixed session.
- The muted-volume check: mute the Mac, play music, open the menu. "Audio level" should not say "no signal".

Original scope:
- **NowPlayingEngine state machine:** idle → searching → tracking → paused → uncertain. It publishes `NowPlaying { track, position, isPlaying, lyrics, currentLine }`.
- **Matching rules:**
  - switch tracks only after 2 consistent matches (or 1 match after a silence gap),
  - honour Shazam's `retryms`, with exponential backoff on errors and offline,
  - a song change with no silence gap is caught at the next re-match, with an option for a faster interval in the first 30 s of a track.
- **Lyrics:**
  - cache per Shazam key,
  - fall back to plain lyrics,
  - "instrumental" flag,
  - **per-song offset** (±0.25 s), saved,
  - local `.lrc` folder override (same title/artist matching).
- **History:** last 200 recognised songs (JSON).
- **Done when:** a 1-hour mixed session (Spotify, YouTube, Apple Music) needs no manual fixes except offsets.

### M2 · Everyday UI (medium–large) ✅ done 2026-11-13

Delivered:
- **Floating lyrics panel:** a non-activating `NSPanel` on all Spaces and over full-screen apps.
  - Drag to move, drag the edges to resize; the position is remembered.
  - Hover controls: re-identify, timing −/+, hide.
  - Click-through option; hides on pause.
- **Karaoke scroll:** each line keeps its identity, so the next line slides up and grows into the current slot (your feedback: lines must move, not refresh). The pronunciation fades in under the current line.
- **Settings window:**
  - General: interval, menu bar, launch at login via `SMAppService`.
  - Lyrics Panel: size, bold, colour, background, alignment, behaviour.
  - Shortcuts.
  - About: folders, log, permission.
- **Global hotkeys (Carbon):**

  | Shortcut | Action |
  |---|---|
  | ⌃⌥⌘L | show / hide panel |
  | ⌃⌥⌘R | re-identify |
  | ⌃⌥⌘] / ⌃⌥⌘[ | lyrics earlier / later |
  | ⌃⌥⌘P | pronunciation on / off |

- **Permission onboarding:** when sika only hears silence, the panel and the menu say so, with a button to the Screen & System Audio Recording settings.
- **`PanelContent`:** pure, unit-tested display rules.
- **`Sika --render-preview <dir>`:** renders the panel to PNGs for design review, with no screen permission needed.
- 76 tests.

Not done here: customisable shortcuts and the blur preview in renders (ImageRenderer can't draw `NSVisualEffectView`).

Original scope:
- **Menu bar:** the current line (max width, truncation), and a menu with the song, re-identify now, pause listening, offset −/+, show/hide panel, settings, quit.
- **Floating panel:**
  - non-activating `NSPanel` on all Spaces, draggable, remembers position, optional click-through;
  - 1 or 2 lines (current + next), font, size, colours, blur background, alignment;
  - fades out on silence and in on sound.
- **Hotkeys:** toggle panel, re-identify, offset ±.
- **Settings:** interval (5/10/30 s), silence threshold, appearance, launch at login.
- **Onboarding:** detect the permission-missing case (−120 dBFS while "playing") and show the System Settings path.
- **Done when:** it replaces Dynamic Lyrics for a full day.

### M3 · Polish (medium) ✅ built 2026-11-13. Pending: your check in the app

Delivered:
- **Lyrics window** (⌘⇧L, menu → Show All Lyrics…, or ☰ on the panel):
  - every line with timestamps and pronunciation;
  - the current line highlighted, with auto-scroll (Follow toggle);
  - **click a line to sync**: `syncToLine`, a +0.1 s lead, saved per song.
- **Offset editor:** a slider from −10 to +10 s, ±0.25 s buttons, reset. Values are kept to 0.05 s steps (`LyricsTiming`).
- **Choose Other Lyrics…:** LRCLIB candidates ranked best-first, with a Synced / Plain / Instrumental badge, duration and first lines. There's a free-text search box for a corrected title. **Use** applies the lyrics and saves them in the lyrics cache, so they stick for that song.
- **Copy Diagnostics** (menu + Settings → About): app state + the last 80 log lines (never audio). The log already rotates at 2 MB.

Panel appearance (also requested 2026-11-13):
- Real resizing for the borderless panel: drag any edge or the bottom-right grip (custom `PanelResizeView`, since macOS gives borderless windows no resize edges).
- New settings:
  - font size up to 56 pt and font style (rounded / default / serif / mono);
  - separate colours for the current line and for the next line + pronunciation;
  - background colour and opacity (blur / solid);
  - hide the hover controls;
  - Reset Appearance.
- A **live preview** in Settings → Lyrics Panel. The ⚙︎ button on the panel opens it.
- 83 tests.

Known: the test-only `--pid` mode can fail if launched within ~0.5 s of the target process starting audio (normal mode is unaffected).

Original scope:
- **Lyrics window:** all lines, auto-scroll, highlighted current line, click a line to nudge sync there.
- **Search / pick another LRCLIB candidate,** and an "edit offset" UI.
- **Logging:** a rotating log file, "Copy diagnostics".
- **Done when:** wrong-lyrics and off-timing cases can be fixed in the UI without the terminal.

### Requested by you (2026-11-13)

- ✅ **Song title first:** "♪ Title — Artist" shows before the first lyric (intro, lyrics loading, no synced lyrics). A lyric that's being sung always wins, even right after the song is identified (changed after your feedback: the title was covering lyrics that started straight away). If a song is identified during an instrumental break, the title shows for up to 5 s instead of "♪". (`MenuBarText`, unit-tested)
- ✅ **Animated icon while identifying:** a pulsing `waveform` icon while no song is known, while a possible new song is being confirmed, or after you click Re-identify. Routine background re-checks of a known song don't animate. (`NowPlaying.isIdentifying`)
- ✅ **Pronunciation for non-Latin lyrics (built 2026-11-13, ahead of M2 at your request).** `Romanizer` + `LyricLine.pronunciation`. It's on by default: the menu bar shows the pronunciation, and the menu shows the original with the pronunciation underneath. Toggle with ⌘P. Checked on real LRCLIB lyrics (YOASOBI 夜に駆ける, BTS 봄날, 鄧麗君 月亮代表我的心) and covered by 30+ test cases.
  - Japanese extras: particles は/へ/を → wa/e/o; small っ → doubled consonant (datta, chotto); spacing around 「」.
  - Korean: own Revised Romanization with carry-over, nasalisation (gamsahamnida), ㄹ rules (seollal) and ㅎ aspiration (ireoke, yasokan).
  - Known limits:
    - verb endings are split ("dashi ta", "i te"), which is readable but not elegant;
    - rare kanji readings follow Apple's dictionary (紅蓮華 → "guren ka", not "gurenge");
    - Korean double-consonant finals (읽어, 없어) are simplified.
  - Original plan, all on-device:
  - **Japanese:** `CFStringTokenizer` with the `ja` locale and `kCFStringTokenizerAttributeLatinTranscription`. It reads kanji in context (e.g. 今日は → "kyou wa"). A plain `CFStringTransform(…ToLatin)` would read kanji as Chinese pinyin, which is wrong.
  - **Chinese:** `CFStringTransform` `kCFStringTransformMandarinLatin` → pinyin with tone marks (optionally strip them with `StripDiacritics`).
  - **Korean:** `CFStringTransform` Hangul → Latin (close to Revised Romanization; refine the spacing and particles later).
  - **Language detection:** per line, with `NLLanguageRecognizer`. Mixed lines (e.g. Korean + English) romanise only the non-Latin parts.
  - **Display:** an optional second row under the original line (floating panel, M2), or replacing the original in the menu bar. Toggle in settings. Cache per line.
  - **Better source when available:** some LRCLIB / NetEase / QQ lyrics already ship romanised versions. Prefer them over generated ones when the timing matches.

### After MVP (pick by need)
- Notch "island" mode.
- Apple Translation line + romanisation (JP/KR/CN).
- Word-by-word highlight when LRCLIB has enhanced LRC.
- OBS/browser overlay (local WebSocket).
- Share-card image.
- Extra lyric sources (NetEase/QQ for Asian songs, Syair for Indonesian).
- Official ShazamKit (if you ever join the Developer Program).

## Risks to watch

| Risk | Plan |
|---|---|
| Shazam changes or blocks the unofficial endpoint | `Recognizer` protocol. Log failures clearly. Fallback = official ShazamKit ($99) or another fingerprint service |
| Song changes during continuous mixes (no silence) | Faster interval at track start, plus the 2-match rule |
| Lyrics timing differs per release | Per-song offset, saved (Shazam's offset already maps to the official release) |
| Muted output → tap silence? | Test in M0. If muted output gives silence, document it |
| macOS updates break taps or permissions | Taps are a public API (low risk). Keep the onboarding check |
