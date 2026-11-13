# 07 · Replacement plan for sika (Shazam-only)

> **Decision (2026-11-12):** sika detects music **only with Shazam**. There are no Spotify, YouTube or Apple Music APIs, no AppleScript player integration, and no MediaRemote. The model is the Dynamic Lyrics "Shazam auto mode, every 10 seconds" workflow, done better.

## Why Shazam-only works

- **It's player-agnostic.** Spotify app, Apple Music (catalog *or* library, so the Tahoe regression doesn't matter), YouTube in a browser, TikTok, a game soundtrack: anything the Mac plays.
- **No OAuth, no developer quotas, no private APIs.** Spotify's Web API lockdown, Apple's private lyrics endpoint and the MediaRemote/perl loophole all stop being our problem.
- **Public Apple APIs only** (ShazamKit + Core Audio taps). Mac App Store distribution stays possible later, unlike a MediaRemote-based design.
- **It gives a playback position for free.** `SHMatchedMediaItem.predictedCurrentMatchOffset` says where in the song we are right now, which is all the lyric sync needs.

## What we do better than Dynamic Lyrics' Shazam mode

| | Dynamic Lyrics | sika |
|---|---|---|
| Audio input | Microphone (`SHManagedSession`) | **System audio through a Core Audio process tap** (macOS 14.2+), with the mic optional for music from a phone or speaker |
| Headphones | ❌ the mic hears nothing | ✅ |
| Room noise / talking | Hurts matching | Not captured |
| Pause detection | Only after the next failed match (up to 10 s) | **Instant**, from a silence/RMS gate on the tapped audio |
| Seek detection | Next match (≤10 s) | Next match, plus an immediate re-match when an audio discontinuity or a silence→sound edge is seen |
| Song change | Next match (≤10 s) | Same, plus an immediate re-match on the silence gap between tracks |
| Duration | Private KVC on Shazam's media item (`_rawResponseSongs` → `durationInMillis`) | Not needed; LRCLIB search results carry duration (no private API) |
| Network use | A match every interval, even while paused | Matching stops during silence |

## Architecture

```
sika.app  (Swift 6, SwiftUI + AppKit panels, LSUIElement menu-bar app)
│
├── Audio/
│   ├── SystemAudioTap        CATapDescription(stereoGlobalTapButExcludeProcesses: [self])
│   │                         → AudioHardwareCreateProcessTap → aggregate device → IOProc
│   │                         → ring buffer of mono PCM (44.1/48 kHz, float32)
│   ├── MicSource (optional)  AVAudioEngine input node → same ring buffer interface
│   └── LevelMeter            RMS per 100 ms → isSilent (with hysteresis, e.g. < −50 dBFS for 1.5 s)
│
├── Recognition/
│   ├── Recognizer            SHSession; every tick: take the last ~5–8 s from the ring buffer
│   │                         → SHSignatureGenerator → session.match(signature)
│   │                         (or matchStreamingBuffer, fed continuously)
│   ├── Scheduler             decides *when* to match (see policy below)
│   └── TrackState            current {shazamID, isrc, title, artist, artworkURL, appleMusicURL}
│
├── Clock/
│   └── PlaybackClock         position = offsetAtMatch + (now − matchTime) × rate(1.0)
│                             frozen while LevelMeter.isSilent; corrected on each match
│
├── Lyrics/
│   ├── LRCLIBProvider        GET /api/search?track_name=&artist_name= → rank → /api/get/{id}
│   ├── LocalFilesProvider    user .lrc files (override)
│   ├── Ranker                title/artist similarity, prefers syncedLyrics, duration sanity
│   ├── Parser                LRC / enhanced LRC (word timing) / LyricsX [tt][tr]
│   └── Cache (SQLite)        key = shazamID (+ isrc) → chosen lyrics id + user offset
│
├── Translation (optional)    Apple Translation framework, cached per line
│
└── UI/
    ├── MenuBarLine           current line in NSStatusItem
    ├── FloatingPanel         NSPanel, non-activating, all Spaces, click-through toggle
    ├── NotchIsland (later)   panel at the notch
    └── Settings              interval, audio source, font/colour, offset hotkeys
```

## Recognition scheduling policy

```
state            action
──────────────── ─────────────────────────────────────────────────────────────
silent           don't match; freeze the clock; show "paused"
sound resumes    match now (~5 s of audio), in case it's a new song or a seek
no track yet     match every 3–5 s until something matches (back off to 15 s after N misses)
tracking         re-match every 10 s (user setting: 5 / 10 / 30 s / "near song end" / manual)
  └ same song, |Δoffset| ≤ 0.7 s   → keep the clock (optionally nudge it smoothly)
  └ same song, |Δoffset| > 0.7 s   → snap the clock (seek)
  └ different shazamID             → new track: fetch lyrics, reset the per-song offset
  └ no match ×2                    → keep the clock running, mark it "uncertain" (dim the lyrics)
manual           ⌥⌘R or click artwork → match now
```

Notes:
- Shazam needs a few seconds of audio to match. Keep a rolling 10–12 s buffer and send the most recent ~5–8 s.
- `predictedCurrentMatchOffset` already accounts for the time between the end of the sample and "now". Still, stamp `matchTime` when the result arrives and measure the real latency once.
- An unpaced 10 s interval costs about 360 matches per hour of listening. That's fine, but silence gating plus a "slow down once confident" option (10 s → 30 s after 3 consistent matches) cuts it by more than half.

## Lyrics side

- **LRCLIB first.** Shazam gives title + artist (+ ISRC). LRCLIB's `/api/get` needs album + duration, which Shazam doesn't give publicly, so use **`/api/search`**, rank by title/artist similarity and prefer entries with `syncedLyrics`.
- Cache the decision per `shazamID`, so a re-match never re-fetches.
- The user's per-song offset (±0.25/0.5 s hotkeys) is stored with the cache entry. This matters because LRCLIB timing comes from a specific release, and Shazam may match a different version.
- Fallbacks: local `.lrc` files, then "no synced lyrics" (show plain lyrics if LRCLIB has only `plainLyrics`).
- Later, opt-in: extra lyric *sources* (NetEase/QQ/Kugou for C/J/K-pop, Syair for Indonesian). These are lyric lookups, not detection, so they don't conflict with the Shazam-only decision.

## MVP (v0.1)

1. System-audio tap + silence gate.
2. ShazamKit match loop with the scheduler above (10 s default).
3. PlaybackClock with snap/seek correction.
4. LRCLIB search + SQLite cache.
5. Floating lyrics panel + menu-bar line, line-level sync, per-song offset hotkeys.
6. Settings: interval, audio source (system/mic), font, size, colours, 1–2 lines.

Then: word-by-word rendering when LRCLIB has enhanced LRC, translation/romanisation, the notch island, a share card, an OBS/web overlay, and a "history" of recognised songs (free, since every match is already logged).

## Requirements and permissions

| Item | Detail |
|---|---|
| macOS | **14.2+** for process taps (also `SHManagedSession`/`SHSession` async APIs). 15+ if we use Apple Translation |
| Apple Developer Program | Needed **only for official ShazamKit** (option A in "Cost" above): enable the ShazamKit App Service on the App ID. Not needed with option B |
| Permission prompts | **System Audio Recording** (process tap; set `NSAudioCaptureUsageDescription`). **Microphone** only if the mic source is enabled |
| Network | Shazam matching is server-side, and LRCLIB is online. Offline = no new recognitions (cached lyrics still display) |

## Cost: does ShazamKit need a paid Apple Developer account?

**Tested on 2026-11-12 (macOS 27.2.1):** an ad-hoc-signed ShazamKit CLI generated a valid signature, but the match request to `https://api.shazam.apple.com/v1/catalog/ID/match?…&meta=matchOffset,confidence,frequencySkew` failed with **HTTP 401** and ShazamCore error 102, *"Please check that you have enabled the ShazamKit App Service for this app identifier"*. Apple authorizes ShazamKit matching by the **signed app identifier**. Enabling the ShazamKit App Service on an App ID requires the Certificates, Identifiers & Profiles portal, which a free Apple ID ("Personal Team") can't use for App Services. **So official ShazamKit = Apple Developer Program, $99/yr, even for personal use.** (The free-Personal-Team part is inferred from how the portal works and wasn't tested with an account.)

Also learned from the test: Shazam accepts signatures **3–12 s** long only (error 201 otherwise). The response metadata includes `matchOffset`, `confidence` and `frequencySkew`.

Options:

| Option | Cost | How | Trade-offs |
|---|---|---|---|
| **A. Official ShazamKit** | $99/yr | Enable the ShazamKit App Service on our App ID, sign with our team | Stable, public API, Mac App Store-compatible. The design above as written |
| **B. Unofficial Shazam protocol** (as [SongRec](https://github.com/marin-m/SongRec) (Rust, GPL-3) / [ShazamIO](https://github.com/shazamio/ShazamIO) (Python, MIT) do it) | Free | Re-implemented Shazam fingerprint algorithm + Shazam's public app endpoint. Feed it the same 3–12 s system-audio clips | No account. Same Shazam catalog, returns title/artist/ISRC/**offset**. Unofficial: may break or get rate-limited, ToS grey. Fine for personal use, not for distribution. GPL if we link SongRec code |
| C. macOS Shortcuts "Recognize Music" / Control Center Music Recognition | Free | Run a shortcut from sika | Mic only, no offset, slow. Not usable for sync (unverified on this macOS) |
| D. AcoustID / Chromaprint | Free | Open fingerprint DB | Needs the start of the track, no mid-song offset. Unsuitable |

**For personal use the recommendation is B**, behind a `Recognizer` protocol so A can be dropped in later.

**Option B is prototyped and working:** see [prototype/README.md](../../prototype/README.md). A Swift fingerprint generator + `amp.shazam.com` client matched real songs with offsets within 0.1 s. A live system-audio tap → 10 s re-match → LRCLIB synced-line loop ran end to end, including silence-based pause and seek correction. Notes from building it:
- The tap captures pure silence (−120 dBFS) until **System Audio Recording** is granted. The process needs its own bundle with `NSAudioCaptureUsageDescription`. An ad-hoc-signed app loses the grant on every rebuild, so sika should be signed with one stable identity (even a self-signed certificate).
- Calling `AudioDeviceStop` at shutdown can block. Private taps and aggregate devices are freed when the process exits.
- Shazam's `matches[0].offset` = the position of the *clip start* in the official release. Position now = offset + clip length + time since the clip was taken. The rest of the pipeline (system-audio tap, 10 s schedule, silence gate, clock, LRCLIB) is identical either way.

## Known limits (accept or mitigate)

| Limit | Mitigation |
|---|---|
| Shazam can't match songs outside its catalog: covers, many live versions, some remixes, DJ mixes, very new or indie releases | Manual search box; "pin lyrics to this sound" |
| A wrong version match means the lyric timing is off | Per-song offset, saved |
| Song changes are caught up to one interval late, unless there's a silence gap | Silence-edge trigger; optional faster interval |
| Talking over music (videos, podcasts), SFX in games | Confidence handling: require 2 consistent matches before switching tracks |
| Muted output / whether a tap sees audio at volume 0 | **Unverified.** Test early |
| Process-tap behaviour inside the App Sandbox | **Unverified.** Target Developer ID first; ShazamKit itself works sandboxed (per Apple DTS) |
| ShazamKit has no published rate limit | Silence gating + adaptive interval keep volume modest |

## Open questions

1. Open source or paid? (Affects licensing if we later port LyricsKit providers, which are MPL-2.0.)
2. Minimum macOS: 14.2 (taps) or 15 (adds Translation)?
3. Keep the mic as a second source (music on a phone or speaker near the Mac), or system audio only?
