# Sika

**Synced lyrics for whatever your computer is playing.** Sika sits in the menu bar (Mac) or the tray (Windows), listens to the music, works out which song it is and where in the song you are, and shows the lyrics line by line, in time.

It works with any player: Spotify, Apple Music, YouTube in a browser, a game, a video. No account, no sign-in, no player plug-ins. Free and open source ([MIT](LICENSE)).

- **Mac:** macOS 14.2 or later, Apple silicon (M1 or newer).
- **Windows:** Windows 11. See [windows/](windows/README.md) for what differs.

## Download

| | Download | First launch |
|---|---|---|
| **Mac** | [Sika-mac.dmg](https://github.com/irchamaji/sika/releases/latest/download/Sika-mac.dmg) | Open the DMG and drag Sika to Applications. Sika isn't notarized by Apple, so the first time right-click Sika → **Open** (or System Settings → Privacy & Security → **Open Anyway**). Allow **System Audio Recording** when asked. |
| **Windows** | [Sika-win-Setup.exe](https://github.com/irchamaji/sika/releases/latest/download/Sika-win-Setup.exe) | Run the installer. SmartScreen may warn about an unknown publisher: **More info → Run anyway**. Sika starts in the tray. |

Every release and what changed: [Releases](https://github.com/irchamaji/sika/releases) and [CHANGELOG.md](CHANGELOG.md).

## Features

**Knows what's playing**
- Recognises the song from what the computer plays (headphones are fine, room noise doesn't matter), from the **microphone** (music from a phone or speaker), or both.
- Follows the YouTube Music app **[Pear Desktop](#pear-desktop-youtube-music)** directly: exact song and position, no recognition needed.
- Notices pauses at once, re-checks after a seek or a song change, and stops listening during silence. **Pause Listening** turns all capture off.

**Shows the lyrics where you want them**
- In the **menu bar**, as the current line (Mac).
- In a **floating panel** with a karaoke-style scroll. Its font, colours and background are yours to set.
- In the **lyrics window**: every line, large, Apple Music style, also full screen. The song's title card animates into the first line.
- **Pronunciation** for Japanese, Korean and Chinese lyrics (romanised: *saranghae*, not a translation), on by default.

**Gets the lyrics right**
- Synced lyrics from [LRCLIB](https://lrclib.net), the free, open lyrics database, or from your own `.lrc` files (menu → Open Lyrics Folder).
- **Timing:** − / + moves the lyrics by 0.25 s; the timing editor lets you click the line being sung to sync it.
- **Find Another Version…** lists the other versions LRCLIB has (with their length next to the song's) and switches with a click.
- Timing, the version you picked, and **Instrumental** are remembered per song.
- **Recent Songs** in the menu.

**Global shortcuts** (Mac)

| Shortcut | Action |
|---|---|
| ⌃⌥⌘L | Show / hide the lyrics panel |
| ⌃⌥⌘R | Identify the song again |
| ⌃⌥⌘] / ⌃⌥⌘[ | Lyrics 0.25 s earlier / later |
| ⌃⌥⌘P | Pronunciation on / off |

## Pear Desktop (YouTube Music)

[Pear Desktop](https://github.com/pear-devs/pear-desktop) is a free, open-source desktop app for YouTube Music (Mac, Windows, Linux). Sika can follow it: while it plays, Sika takes the song, its length and its exact position from Pear Desktop instead of recognising the audio. The lyrics then stay in time through seeks and pauses. When Pear Desktop is paused or not running, Sika recognises what the computer plays, as usual.

Set it up once:

1. Install Pear Desktop from its [releases page](https://github.com/pear-devs/pear-desktop/releases).
2. In Pear Desktop, turn on **Plugins → API Server** (it listens on port 26538 on this computer only).
3. Quit Pear Desktop and open it again. It only sends the song position after a restart.
4. In Sika, choose **Listen To → YouTube Music App (Pear Desktop), Then Mac Audio** (Windows: **…Then PC Audio**), in the menu or in Settings.
5. Play a song. Pear Desktop asks whether to allow "sika": click **Allow**. Sika keeps the token, so it asks only once.

Sika's menu says when it is waiting for that Allow or for the restart. If you clicked Deny, pause and resume listening in Sika to be asked again.

## How it works

```
 what the computer plays ─┐
 microphone (optional) ───┼─► 16 kHz mono ─► Shazam fingerprint ─► Shazam ─► song + position
                          │   + silence gate                                    │
 Pear Desktop (optional) ─┴──────────────── song + exact position ──────────────┤
                                                                                 ▼
                          local .lrc  ─►  LRCLIB  ─►  synced lyrics  ─►  playback clock ─► current line
```

1. **Capture.** On the Mac, a Core Audio process tap records what the Mac plays (not the microphone, so headphones work and room noise stays out). On Windows, WASAPI loopback does the same. The microphone is optional.
2. **Recognise.** A few seconds of audio are turned into a Shazam fingerprint on your computer and sent to Shazam, which answers with the song and how far into it the clip was. Sika matches again on a schedule, sooner after a silence gap or a jump in the audio, and needs two matches before it switches songs.
3. **Lyrics.** Sika looks in your lyrics folder first, then asks LRCLIB, and picks the version whose length fits the song. Results are cached.
4. **Sync.** A playback clock runs from the match position, pauses on silence, and is corrected by each new match (or by Pear Desktop's position ticks). The clock says which line is current.

### Privacy

- Audio is only turned into a fingerprint in memory. It is never recorded or saved.
- What leaves your computer: the fingerprint (to Shazam), the song title and artist (to LRCLIB), and nothing else. No analytics, no account. Sika also asks GitHub whether there is a newer version (turn it off in Settings → About).
- Settings, history, per-song timing and the lyrics cache stay on your computer (Mac: `~/Library/Application Support/sika`).

### Good to know

- Sika uses Shazam's public app endpoint without an official API key, the way [SongRec](https://github.com/marin-m/SongRec) and [ShazamIO](https://github.com/shazamio/ShazamIO) do. It may be rate-limited or change without notice. Sika is not affiliated with Shazam or Apple, LRCLIB, YouTube or Pear Desktop.
- Recognition needs an internet connection. Songs Shazam doesn't know (or LRCLIB has no lyrics for) show no lyrics; your own `.lrc` file fixes the latter.

## Technical overview

| | Mac | Windows |
|---|---|---|
| Language / UI | Swift 6, AppKit + SwiftUI, Swift Package Manager | C# / .NET 10, WPF |
| System audio | Core Audio process tap (macOS 14.2+) | WASAPI loopback |
| Microphone | AVAudioEngine | WASAPI capture (raw stream) |
| Pronunciation | `CFStringTokenizer` (Japanese), `CFStringTransform` (Chinese, other scripts), own Korean Revised Romanization | ICU + WinRT Japanese analyzer |
| Installer | DMG | Velopack (per-user install, updates) |

The two apps are separate code bases that share the design, `version.env` and CHANGELOG.md. The Windows tests mirror the Mac tests case for case, and both produce byte-identical Shazam fingerprints (shared golden hash).

### Code map (Mac)

| Path | What |
|---|---|
| `Sources/SikaCore/Audio` | `SystemAudioTap` (Core Audio process tap), `MicrophoneSource`, `FallbackAudioSource` + `InputArbiter` (the Mac while it plays, else the microphone), `To16kMono`, `AudioRing` (buffer + silence gate) |
| `Sources/SikaCore/Recognition` | `ShazamSignature` (fingerprint, after SongRec's algorithm), `ShazamRecognizer`, `RecognitionScheduler` (when to match, backoff), `TrackSwitcher` (two-match rule) |
| `Sources/SikaCore/Playback` | `PlaybackClock`, `NowPlayingEngine` (scheduling, pause/resume, resync, lyrics, current line), `PanelContent` |
| `Sources/SikaCore/Lyrics` | `LRCParser`, `LRCLIBProvider`, `LyricsChain` (local `.lrc` folder → cached LRCLIB), `Romanizer` |
| `Sources/SikaCore/Player` | `PearDesktopLink` (Pear Desktop's API Server: token + WebSocket), `TickLock` (exact position from whole-second ticks) |
| `Sources/SikaCore/Store` | JSON stores: per-song prefs, history, lyrics cache |
| `Sources/Sika` | The app: menu bar, floating panel (`LyricsPanel`), lyrics window (`LyricsStage`), timing editor (`LyricsWindow`), versions (`LyricsVersions`), settings, global shortcuts |
| `Sources/sika-cli` | Debug CLI |
| `Tests/SikaCoreTests` | Engine tests: fingerprint, Shazam parsing, LRC, ranking, clock, scheduler, stores, romanizer, Pear Desktop, panel content |
| `windows/` | The Windows app ([windows/README.md](windows/README.md)) |

## Build from source (Mac)

Needs macOS 14.2+ and the Command Line Tools (`xcode-select --install`). The scripts use `DEVELOPER_DIR=/Library/Developer/CommandLineTools`, so a full Xcode isn't needed.

One-time step: create a local signing identity, so the System Audio Recording permission survives rebuilds.

```bash
scripts/make-cert.sh
```

Run the tests:

```bash
scripts/test.sh
```

Build and launch with the log in your terminal:

```bash
scripts/run.sh
```

Build `build/Sika.app` only:

```bash
scripts/build-app.sh
```

Install into `/Applications` (builds, quits the running copy, keeps it in `~/Backups/sika/`, launches the new one):

```bash
scripts/install.sh
```

The Windows app builds on the Mac too (engine tests and the installer); see [windows/README.md](windows/README.md).

### Debugging

Recognise a file clip, or follow Pear Desktop, in the terminal:

```bash
swift run sika-cli recognize ~/Downloads/song.mp3 30 10
```

```bash
swift run sika-cli listen --pear --seconds 60
```

The log is written to `~/Library/Logs/sika/sika.log` (menu → Open Log).

The app icon is drawn in code. After changing it, regenerate the Mac and Windows icons and commit the results:

```bash
swift scripts/make-icon.swift
```

## Versioning

`MARKETING_VERSION` and `CURRENT_PROJECT_VERSION` live in [version.env](version.env); `build-app.sh` writes them into the app's `CFBundleShortVersionString` and `CFBundleVersion`.

- **Version** follows [semantic versioning](https://semver.org). The major version stays **0** until Sika launches. Raise the minor for new features (0.4.0), the patch for fixes only (0.3.2). Numbers only: macOS takes no `-beta`.
- **Build number** never resets: it keeps counting across versions and only goes up.
- **Git tag** `v<version>+<build>` (e.g. `v0.3.1+4`) on the commit of every distributed build.
- **[CHANGELOG.md](CHANGELOG.md)** lists the changes per build ([Keep a Changelog](https://keepachangelog.com)); new work goes under `[Unreleased]`.

Not every installed build is a release: `scripts/install.sh` alone installs the current code (changes go under `[Unreleased]`). To cut a release:

```bash
scripts/bump-build.sh                    # build +1; add --version 0.4.0 for a new feature release
# in CHANGELOG.md rename [Unreleased] to [<version>+<build>] - <date>
git commit -am "…"                       # the commit that holds the build
scripts/install.sh                       # keeps the previous copy in ~/Backups/sika/
scripts/tag-release.sh                   # tags HEAD as v<version>+<build>
scripts/release-github.sh                # GitHub release with both installers and update feeds
```

`release-github.sh` builds the Mac DMG and the Windows installer (`windows/scripts/publish.sh`), pushes the tag if needed and creates the GitHub release with the build's CHANGELOG section as notes. The asset names never change, so the download links above always give the newest release. `--dry-run` builds both into `build/release` and uploads nothing; `--draft` makes a draft release.

`bump-build.sh` refuses a version that isn't `X.Y.Z` or a build number at or below the highest tag. `tag-release.sh` refuses a dirty tree or a version with no CHANGELOG section. `install.sh` warns when the build number is already tagged on another commit.

## Updates

Installed copies update themselves from the latest GitHub release. Both check at start and about once a day, install only when you agree, and have **Check for Updates…** in their menu.

| | Mac | Windows |
|---|---|---|
| Updater | [Sparkle](https://sparkle-project.org) | [Velopack](https://velopack.io) |
| Feed (made by `release-github.sh`) | `appcast.xml` | `releases.win.json` + `.nupkg` |

A release marked as latest on GitHub reaches every user, so use `--draft` to look first.

Mac updates are signed twice: with the `sika-dev` certificate (keeps the audio permission) and with a Sparkle EdDSA key, whose public half is in `scripts/build-app.sh`. Both private keys live only in the login Keychain of the Mac that releases. **Back them up**: without them, installed copies can't be updated automatically. To export the Sparkle key to a file (keep it out of the repo):

```bash
.build/artifacts/sparkle/Sparkle/bin/generate_keys --account sika -x ~/sika-sparkle.key
```

On a new Mac, import it with the same command and `-f` instead of `-x`.

## Background

Sika started as a free replacement for the Mac app Dynamic Lyrics, after studying how it works. The plan, the roadmap and that research:

- [docs/mvp-plan.md](docs/mvp-plan.md): the first version's plan.
- [docs/roadmap.md](docs/roadmap.md): what's next (notch mode, more lyric sources, word-by-word, translation and more).
- [docs/windows-port.md](docs/windows-port.md): the Windows port's plan and status.
- [prototype/](prototype/README.md): the original proof-of-concept CLI.
- Research ([docs/re/](docs/re/00-summary.md), start with the summary): [app overview](docs/re/01-app-overview.md), [architecture](docs/re/02-architecture.md), [now playing](docs/re/03-now-playing.md), [lyrics pipeline](docs/re/04-lyrics-pipeline.md), [third-party services](docs/re/05-third-party-integrations.md), [backend API](docs/re/06-backend-api.md), [Sika's design](docs/re/07-replacement-plan.md), [evidence](docs/re/appendix-evidence.md).

## Contributing

Issues and pull requests are welcome. Please run `scripts/test.sh` (and `dotnet test windows/tests/Sika.Core.Tests` for engine changes on Windows) before opening a pull request, note user-visible changes under `[Unreleased]` in CHANGELOG.md, and use [conventional commit](https://www.conventionalcommits.org) messages (`feat:`, `fix:`, `docs:`, `chore:`).

## Credits

- [LRCLIB](https://lrclib.net): the open, community-run synced lyrics database.
- [SongRec](https://github.com/marin-m/SongRec): the documented Shazam fingerprint algorithm that Sika's own implementation follows.
- [Pear Desktop](https://github.com/pear-devs/pear-desktop): the YouTube Music desktop app and its API Server.
- [Velopack](https://velopack.io): the Windows installer and updates.
- [Sparkle](https://sparkle-project.org): Mac updates.

## License

[MIT](LICENSE) © 2026 Ircham Aji Nugroho. The lyrics, song data and services Sika talks to (Shazam, LRCLIB, Pear Desktop) belong to their owners and have their own terms.
