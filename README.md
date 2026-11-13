# sika

A replacement for **Dynamic Lyrics** (`com.bing.lyrics`, Mac App Store id 6476125287), with room to grow into more use cases.

- **Plan:** [docs/mvp-plan.md](docs/mvp-plan.md): menu-bar app, Shazam on system audio, LRCLIB lyrics.
- **Prototype:** [prototype/](prototype/README.md): the original proof-of-concept CLI, superseded by the package below.
- **Research:** the reverse-engineering docs below.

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

Launch it with its log in your terminal. Allow "System Audio Recording" when asked.

```bash
scripts/run.sh
```

Install into `/Applications` (builds, quits the running copy, replaces it, launches):

```bash
scripts/install.sh
```

Debug CLI (recognize a file clip, look up lyrics):

```bash
swift run sika-cli recognize ~/Downloads/song.mp3 30 10
```

The log is also written to `~/Library/Logs/sika/sika.log` (menu → Open Log).

| Path | What |
|---|---|
| `Sources/SikaCore/Audio` | `AudioSource`, `SystemAudioTap` (Core Audio process tap), `To16kMono`, `AudioRing` (buffer + silence gate) |
| `Sources/SikaCore/Recognition` | `Recognizer` protocol, `ShazamSignature` (fingerprint), `ShazamRecognizer` (free endpoint) |
| `Sources/SikaCore/Playback` | `PlaybackClock`, `NowPlayingEngine` (scheduling, pause/resume, resync, lyrics, current line) |
| `Sources/SikaCore/Lyrics` | `Lyrics` model, `LRCParser`, `LyricsProvider` protocol, `LRCLIBProvider` |
| `Sources/SikaCore/Recognition/Scheduling.swift` | `RecognitionScheduler` (when to match, backoff), `TrackSwitcher` (two-match rule) |
| `Sources/SikaCore/Store` | JSON stores in `~/Library/Application Support/sika`: per-song prefs (offset, instrumental), history, lyrics cache |
| `Sources/SikaCore/Lyrics/LyricsChain.swift` | Local `.lrc` folder → cached LRCLIB |
| `Sources/SikaCore/Playback/PanelContent.swift` | What the floating panel shows (lines with stable ids for the scroll animation) |
| `Sources/Sika` | The app: menu bar, floating lyrics panel (`LyricsPanel`), settings window, global hotkeys, `--render-preview` |
| `Sources/sika-cli` | Debug CLI |
| `Tests/SikaCoreTests` | 76 tests: panel content, romanizer, signature, Shazam parsing, LRC, ranking, clock, ring buffer, scheduler, switching, stores, lyrics chain, engine behaviour |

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
