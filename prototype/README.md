# sika-proto: Shazam-only lyrics, free path

A command-line prototype of sika's core loop:

```
system audio (Core Audio tap) → 16 kHz mono ring buffer → silence gate
   → every 10 s: Shazam fingerprint (3–12 s clip) → Shazam's public endpoint
   → title/artist/ISRC + offset → playback clock → LRCLIB synced lyrics → current line
```

No Apple Developer account, no API keys, no player integrations.

## Run

```bash
./build-app.sh
```

```bash
./run.sh listen
```

Play anything (Spotify, Apple Music, YouTube in a browser…). The first run triggers a macOS prompt for **System Audio Recording**. Allow it. If there was no prompt and the log keeps saying `-120 dBFS`, enable it manually: System Settings → Privacy & Security → Screen & System Audio Recording → *System Audio Recording Only* → **SikaProto**. The build is ad-hoc signed, so **each rebuild needs re-approval**.

Other commands:

```bash
./run.sh listen --interval 5
```

```bash
./run.sh recognize ~/Music/song.m4a 30 10
```

```bash
./run.sh lyrics "Safe & Sound" "Different Heaven"
```

`recognize` and `lyrics` also work directly: `.build/release/sika-proto …`. Only `listen` needs the app bundle, because of the audio permission.

Build requirements: the Command Line Tools Swift toolchain (`build-app.sh` sets `DEVELOPER_DIR=/Library/Developer/CommandLineTools`, so the Xcode licence isn't needed). macOS 14.2+.

## Files

| File | What |
|---|---|
| `ShazamSignature.swift` | Shazam fingerprint generator + binary encoder (a Swift re-implementation of the algorithm documented by [SongRec](https://github.com/marin-m/SongRec)): 2048-pt FFT (Accelerate), peak spreading, 4-band peak picking, CRC32 header |
| `ShazamClient.swift` | POST to `amp.shazam.com/discovery/v5/…/tag/{uuid}/{uuid}`. Parses title, artist, album, ISRC, `matches[0].offset` |
| `SystemAudioTap.swift` | `CATapDescription` global tap (or a single PID, muted, for tests) → private aggregate device → IOProc |
| `AudioConvert.swift` | Any PCM → 16 kHz mono Int16 (`AVAudioConverter`), and a file clip reader |
| `Listener.swift` | Ring buffer + RMS silence gate, scheduler, `PlaybackClock`, seek detection, lyric line rendering |
| `Lyrics.swift` | LRC parser + LRCLIB search/ranking |

## Verified results (2026-11-12, macOS 27.2.1)

| Test | Result |
|---|---|
| Recognise file clips (10 s at 30 s, 8 s at 120 s, 5 s at 250 s) | ✅ "Negoro Angin — Muslih Fvnky", offset −0.10 s at every position |
| Different edit of a song ("Safe and Sound" video) | ✅ matched; offset consistently +12.2 s = position in the *official release*, which is what LRCLIB timings use |
| Track not in Shazam's catalog (a no-copyright stock track) | `noMatch`, as expected |
| Fingerprint cost | ~25 ms per 10 s clip (release build). Network ~450 ms |
| Live tap → match → synced lyrics (afplay, muted single-PID tap) | ✅ matched 4 s after audio started, lines printed on time |
| Pause (process frozen 6 s) | ✅ silence detected ~1.5 s later, clock frozen |
| Resume / seek | ✅ re-matched ~5 s after sound resumed and corrected +6.1 s |
| Permission after rebuild | ⚠️ silent until re-approved (ad-hoc signature changes) |
| Global tap with real players | ⏳ **not yet tested.** Needs you to approve the permission and play music |

## Known gaps (prototype)

- The unofficial endpoint can change or rate-limit. `retryms` from Shazam is logged but not yet honoured.
- A song change without a silence gap is picked up at the next 10 s re-match.
- Shazam matches with no LRCLIB synced lyrics print nothing (plain-lyrics fallback not shown yet).
- Muted system volume: whether the global tap still sees audio is untested.
