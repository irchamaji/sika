# Sika

A replacement for **Dynamic Lyrics** (`com.bing.lyrics`, Mac App Store id 6476125287), with room to grow into more use cases.

- **Plan:** [docs/mvp-plan.md](docs/mvp-plan.md): menu-bar app, Shazam on system audio, LRCLIB lyrics.
- **Later:** [docs/roadmap.md](docs/roadmap.md): fixes from real use, then notch mode, more lyric sources, word-by-word, translation and more.
- **Windows:** [windows/](windows/README.md): the Windows 11 port (C#), plan in [docs/windows-port.md](docs/windows-port.md).
- **Prototype:** [prototype/](prototype/README.md): the original proof-of-concept CLI, superseded by the package below.
- **Research:** the reverse-engineering docs below.

## What it does (Mac)

Current version and every change: [CHANGELOG.md](CHANGELOG.md).

- **Recognises the song** with Shazam on what the Mac plays, the microphone, or both; or takes song and exact position from the YouTube Music app Pear Desktop. Pause Listening stops all capture.
- **Synced lyrics** from LRCLIB or your own `.lrc` files, with pronunciation (romanised) for Japanese, Korean and Chinese.
- **Where the lyrics show:**
  - the menu bar;
  - a floating panel (karaoke scroll, its own look in Settings → Lyrics Panel);
  - **the lyrics window** (menu → Show Lyrics Window, off by default): every line, large, Apple Music style, full screen with F / ⌃⌘F / the green button. The song's title card animates into the first line (Rise, Fade, Zoom or None). Look and intro animation in Settings → Lyrics Window or the Aa button; timing, versions and full screen in the bar at the bottom;
  - Show All Lyrics… (timing editor: click the line being sung to sync).
- **Fixing lyrics:** − / + moves the lyrics 0.25 s; **Find Another Version…** lists the other LRCLIB versions (length vs the song's, synced or plain) and uses one with a click. Timing, Instrumental and the picked version are remembered per song, also when it plays again from another video or a Shazam match.

## Build, test, run

Needs macOS 14.2+ and the Command Line Tools. The scripts use `DEVELOPER_DIR=/Library/Developer/CommandLineTools`, so the Xcode licence isn't needed.

One-time step: create a stable signing identity, so the System Audio Recording permission survives rebuilds.

```bash
scripts/make-cert.sh
```

Run the tests:

```bash
scripts/test.sh
```

Build `build/Sika.app` (menu-bar app):

```bash
scripts/build-app.sh
```

Launch it with its log in your terminal. Allow "System Audio Recording" when asked (and "Microphone", if Sika listens to the microphone).

```bash
scripts/run.sh
```

Install into `/Applications` (builds, quits the running copy, replaces it, launches):

```bash
scripts/install.sh
```

The app icon is drawn in code. After changing the design, regenerate the macOS icon (`assets/icon/`) and the Windows icon (`windows/src/Sika.App/Assets/Sika.png`, `Sika.ico`), then commit the results:

```bash
swift scripts/make-icon.swift
```

### Versioning

`MARKETING_VERSION` and `CURRENT_PROJECT_VERSION` live in [version.env](version.env); `build-app.sh` writes them into the app's `CFBundleShortVersionString` and `CFBundleVersion`.

- **Version** follows [semantic versioning](https://semver.org). The major version stays **0** until sika launches. Raise the minor for new features (0.4.0), the patch for fixes only (0.3.2), and go to 1.0.0 at launch. Numbers only: macOS takes no `-beta`.
- **Build number** never resets: it keeps counting across versions and only goes up.
- **Git tag** `v<version>+<build>` (e.g. `v0.3.1+4`) on the commit of every installed or distributed build. Tags stay local until you push them.
- **[CHANGELOG.md](CHANGELOG.md)** lists the changes per build ([Keep a Changelog](https://keepachangelog.com)); new work goes under `[Unreleased]`. It is the one place that states the current version.

Not every installed build is a release: `scripts/install.sh` alone installs the current code (changes go under `[Unreleased]`). To cut a release (when decided, e.g. before handing a build to someone):

```bash
scripts/bump-build.sh                    # build +1; add --version 0.4.0 for a new feature release
# in CHANGELOG.md rename [Unreleased] to [<version>+<build>] - <date>
git commit -am "…"                       # the commit that holds the build
scripts/install.sh                       # keeps the previous copy in ~/Backups/sika/
scripts/tag-release.sh                   # tags HEAD as v<version>+<build>
```

`bump-build.sh` refuses a version that isn't `X.Y.Z` or a build number at or below the highest tag. `tag-release.sh` refuses a dirty tree or a version with no CHANGELOG section. `install.sh` warns when the build number is already tagged on another commit.

Debug CLI (recognize a file clip, look up lyrics, follow Pear Desktop):

```bash
swift run sika-cli recognize ~/Downloads/song.mp3 30 10
```

```bash
swift run sika-cli listen --pear --seconds 60
```

The log is also written to `~/Library/Logs/sika/sika.log` (menu → Open Log).

| Path | What |
|---|---|
| `Sources/SikaCore/Audio` | `AudioSource` + `AudioInput`, `SystemAudioTap` (Core Audio process tap), `MicrophoneSource` (AVAudioEngine), `FallbackAudioSource` + `InputArbiter` (the Mac while it plays, else the microphone), `To16kMono`, `AudioRing` (buffer + silence gate) |
| `Sources/SikaCore/Recognition` | `Recognizer` protocol, `ShazamSignature` (fingerprint), `ShazamRecognizer` (free endpoint) |
| `Sources/SikaCore/Playback` | `PlaybackClock`, `NowPlayingEngine` (scheduling, pause/resume, resync, lyrics, current line) |
| `Sources/SikaCore/Lyrics` | `Lyrics` model, `LRCParser`, `LyricsProvider` protocol, `LRCLIBProvider` |
| `Sources/SikaCore/Player` | `PlayerLink` (a music app that reports song and position), `PearDesktopLink` (Pear Desktop's API Server: token + WebSocket), `TickLock` (exact position from whole-second ticks) |
| `Sources/SikaCore/Recognition/Scheduling.swift` | `RecognitionScheduler` (when to match, backoff), `TrackSwitcher` (two-match rule) |
| `Sources/SikaCore/Store` | JSON stores in `~/Library/Application Support/sika`: per-song prefs (offset, instrumental; by id and by artist + title), history, lyrics cache (and the version the user picked) |
| `Sources/SikaCore/Lyrics/LyricsChain.swift` | Local `.lrc` folder → cached LRCLIB |
| `Sources/SikaCore/Playback/PanelContent.swift` | What the floating panel shows (lines with stable ids for the scroll animation) |
| `Sources/Sika` | The app: menu bar, floating lyrics panel (`LyricsPanel`), full-screen lyrics window (`LyricsStage`), timing editor (`LyricsWindow`), lyrics versions (`LyricsVersions`), settings window, global hotkeys, `--render-preview` |
| `Sources/sika-cli` | Debug CLI |
| `Tests/SikaCoreTests` | 123 tests: panel content, romanizer, signature, Shazam parsing, LRC, ranking, clock, ring buffer, scheduler, switching, stores, lyrics chain, Pear Desktop and tick lock, engine behaviour |

## Research docs

| # | Doc | What's in it |
|---|-----|--------------|
| 0 | [docs/re/00-summary.md](docs/re/00-summary.md) | **Start here.** Overview and key findings on one page |
| 1 | [docs/re/01-app-overview.md](docs/re/01-app-overview.md) | Identity, bundle, entitlements, features, monetization |
| 2 | [docs/re/02-architecture.md](docs/re/02-architecture.md) | Modules, libraries, source tree, processes, UI surfaces |
| 3 | [docs/re/03-now-playing.md](docs/re/03-now-playing.md) | How it knows what's playing (and the macOS Tahoe problem) |
| 4 | [docs/re/04-lyrics-pipeline.md](docs/re/04-lyrics-pipeline.md) | Lyrics sources, matching, formats, translation, caching, timing |
| 5 | [docs/re/05-third-party-integrations.md](docs/re/05-third-party-integrations.md) | Every external service and SDK: required or not, auth, risk |
| 6 | [docs/re/06-backend-api.md](docs/re/06-backend-api.md) | The `api.musiclyrics.cn` backend, endpoints and inferred schemas |
| 7 | [docs/re/07-replacement-plan.md](docs/re/07-replacement-plan.md) | **sika's design: Shazam-only detection on system audio**, plus MVP, limits and requirements |
| A | [docs/re/appendix-evidence.md](docs/re/appendix-evidence.md) | Raw evidence: URLs, class names, config keys, and how they were extracted |
