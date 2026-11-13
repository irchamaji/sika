# 03 · How it knows what's playing

This is the hardest part of the problem, and it is where Dynamic Lyrics is weakest on macOS.

## Player backends (from the `MusicPlayer` module)

| `MusicPlayers.*` | Mechanism | Players |
|---|---|---|
| `Scriptable` | **ScriptingBridge / Apple Events** for state, position and track. ObjC `LXScriptingMusicPlayer` with getters `titleGetter`, `artistGetter`, `durationGetter`, `fileURLGetter`, `artworkGetter`, `favoritedGetter`… | Music (`com.apple.Music`), iTunes, Spotify desktop, Vox, Audirvana (Studio/Plus/Origin), Swinsian |
| `Agent` | Aggregator that follows whichever scriptable player is active | (meta) |
| `SpotifyWeb` | **Spotify Web API**: poll `GET /v1/me/player` (`progress_ms`, `is_playing`, `item{name, duration_ms, external_ids.isrc, album, artists}`), control with `/me/player/{pause,previous,next,seek?position_ms=}`, like with `/me/library` | Spotify on any device, including phone and web |
| `Shazam` | **ShazamKit** on the mic. Gives title, artist, ISRC, Apple Music id and the match offset (`shazamTrackDidUpdate(duration:time:)`). Re-identifies at a configurable interval | Anything audible |
| `NowPlaying` | In upstream LyricsX this wraps private **MediaRemote**. Here the class exists, but **MediaRemote is not linked or referenced**, so it is effectively dead on Mac App Store builds | — |
| `Virtual` | Manual or placeholder player (manual search, previews) | — |

### Change detection: distributed notifications

The app listens on `NSDistributedNotificationCenter` instead of polling AppleScript constantly:

| Notification | Payload used |
|---|---|
| `com.apple.Music.playerInfo` | `Player State` (Playing/Paused/Stopped), `PersistentID` (`%016lX`), title, artist… |
| `com.spotify.client.PlaybackStateChanged` | `Track ID`, `Playback Position`, `Player State` |
| `com.swinsian.Swinsian-Track-{Playing,Paused,Stopped}` | |
| `com.coppertino.Vox.trackChanged` | |
| `com.audirvana.audirvana-plus.playerStatus` | `PlayingTrackURL` |

Position isn't pushed continuously. The app takes a position sample (an AppleScript `player position` or the API's `progress_ms`) and **extrapolates** with a local timer (`MusicPlayerTimerHelper`: `elapsedTime`, `playbackRate`, `timestampDate`). It re-syncs on state changes.

### Apple Music, MusicKit side

MusicKit is used to resolve the catalog song and storefront and to get a **Music User Token** (`MusicUserTokenProvider`, `com.musadorakit.userToken`) for Apple's lyrics endpoint. On iOS it also reads `MPMusicPlayerController.systemMusicPlayer`. That path isn't available on Mac.

## The macOS Tahoe problem (stated by the app itself)

> "After upgrading to macOS Tahoe, due to Apple API changes, we can only get song information when playing **library** music on Apple Music. If you want to play platform music, or support more players, you can use our more feature-rich **Dynamic Notch**."

So on macOS 26, Music.app's scripting and notification interface stopped reporting streamed catalog tracks to sandboxed clients (at least). Library tracks still work. The developer's workaround is a **separate, direct-download app (Dynamic Notch)** that isn't bound by App Store rules. Inference, not verified: it most likely reads system Now Playing through MediaRemote via the adapter technique described below.

### Why MediaRemote matters

- `MediaRemote.framework` (private) exposes the system-wide **Now Playing** info that Control Center shows: any app, including Safari/Chrome tabs (YouTube, SoundCloud, web Spotify), Tidal, Deezer, VLC, IINA and so on. It gives title, artist, album, duration, elapsed time, playback rate, artwork and bundle id.
- From **macOS 15.4**, Apple blocks MediaRemote calls from unentitled processes. The community workaround, [ungive/mediaremote-adapter](https://github.com/ungive/mediaremote-adapter), loads a small framework through **`/usr/bin/perl`**, which *is* entitled, and streams JSON back to your app. It works on 15.4+ and Tahoe, but Apple could break it in any update. There is a Swift fork by ejbills, and the Rust crate `media-remote` documents the same methods.
- None of this is allowed in the Mac App Store (private API, spawning a system binary for privilege). **Direct distribution only.**

## Dynamic Lyrics' Shazam mode in detail

This is the mode sika is built around (see [07](07-replacement-plan.md)).

| Aspect | What the binary shows |
|---|---|
| API | `SHManagedSession` (macOS 14+, iOS 17+). ShazamKit records the **microphone** itself, so there's no custom audio pipeline |
| Audio source | Mic only (`NSMicrophoneUsageDescription`, `device.audio-input`). No process tap, no ScreenCaptureKit. **With headphones on, the mic hears nothing** |
| Interval | `tenSecond`, `thirtySceond` (sic), `songEnd`, `manual` ("Recognition Interval" setting) |
| Position | `SHMatchedMediaItem.predictedCurrentMatchOffset` feeds `shazamTrackDidUpdate(duration:time:)`, and the local timer extrapolates from there |
| Duration | Read from **private** fields of the media item through KVC: `_properties` → `_rawResponseSongs` / `__rawResponseSongsData` → `durationInMillis`. Public ShazamKit has no duration property |
| Metadata used | title, artist, ISRC, Apple Music id, artwork, which then go through the normal lyrics lookup (backend first, then providers) |
| Pause detection | None explicit. It only notices after the next recognition fails ("Song not recognized") |
| Manual re-ID | Tap the cover in the notch island or on the lyrics page |

## Comparison for sika

| Approach | Coverage | Precision | App Store? | Fragility |
|---|---|---|---|---|
| MediaRemote via perl adapter | **Every app**, including browsers | Good (elapsed + rate + timestamp) | ❌ | Medium/high: Apple may close it |
| AppleScript/ScriptingBridge per player | Music, Spotify, a few others | Good | ✅ (with temporary exceptions) | Medium: Tahoe already regressed Music |
| Distributed notifications | Same players | Events only, no ticking position | ✅ | Low |
| Spotify Web API | Spotify, cross-device | Good (polling ~1s) | ✅ | **High** (quota/dev-mode policy, needs OAuth) |
| ShazamKit mic | Anything audible | ±1–2 s, needs re-ID | ✅ | Low, but needs mic permission and is noisy |
| ShazamKit on system audio (Core Audio process tap, macOS 14.4+) | Anything | ±1–2 s | ✅ possible | Low. Better than the mic, and **not used by Dynamic Lyrics** |

**Decision (2026-11-12): sika uses Shazam only.** No Spotify, YouTube or Apple Music APIs, no AppleScript, no MediaRemote. Shazam listens to **system audio through a Core Audio process tap** (so it works with headphones and ignores room noise), with the mic as an optional second source. The full design is in [07-replacement-plan.md](07-replacement-plan.md).
