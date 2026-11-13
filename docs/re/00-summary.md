# Dynamic Lyrics: reverse-engineering summary

**Target:** `/Applications/Dynamic Lyrics.app`, v2.0.3 (build 177), bundle id `com.bing.lyrics`, Team ID `NAC5X5LCW4`.
**Developer:** 云冰 谭 (Tan Yunbing). Seller is Guangzhou Haoke Information Technology Co., Ltd. Brand domain is `musiclyrics.cn`.
**Method:** static analysis only. I read the bundle, plists, entitlements, linked frameworks, Swift symbols, embedded strings and localizations. I did not capture any traffic or patch any binary. The sandbox container (`~/Library/Containers/com.bing.lyrics`) is blocked by TCC, so runtime data was not inspected.

## What the app is

One Swift codebase (`Lyrics-iOS`) shipped to iPhone, iPad and Mac. It is a **SwiftUI + The Composable Architecture (TCA)** app built on a fork of the open-source **LyricsX** stack by ddddxxx (LyricsKit and MusicPlayer, both MPL-2.0). It adds:

- its own backend (`api.musiclyrics.cn`) that serves curated and licensed lyrics, fixes and remote config,
- Apple Music **word-by-word** lyrics pulled from Apple's private `syllable-lyrics` endpoint,
- Spotify playback through the **Spotify Web API** (OAuth),
- **ShazamKit** recognition over the microphone for anything else,
- Apple's **Translation** framework for on-device lyric translation,
- Mac surfaces: menu-bar lyrics, a floating lyrics panel, a **notch "Dynamic Island" panel**, a full-screen lyrics window, and WidgetKit widgets,
- StoreKit 2 Premium (monthly $1.49, yearly $4.99, lifetime $9.99) and Firebase Analytics.

## Does it need third-party integrations?

**Yes, a lot.** Grouped by how much they matter:

| Need | Integration | Required for core? |
|---|---|---|
| Know what's playing | AppleScript/Apple Events to Music, Spotify, Vox, Audirvana, Swinsian, plus their distributed notifications | **Yes** (core, local, free) |
| Know what's playing (Spotify, precise) | Spotify Web API (`/v1/me/player`) with OAuth | Optional (better position and controls) |
| Know what's playing (anything else) | ShazamKit over the mic | Optional fallback |
| Lyrics (synced) | LRCLIB (free, open) | **Yes**: the only clean public source |
| Lyrics (synced, CJK-heavy) | QQ Music, Kugou, NetEase (unofficial, scraped) | Optional, legally grey |
| Lyrics (word-by-word) | Apple Music private `amp-api…/syllable-lyrics` | Optional, private API, needs an Apple Music sub |
| Lyrics (licensed) | Musixmatch, through the developer's backend | Optional, needs a commercial licence |
| Translation | Apple Translation framework (on-device) | Optional, free |
| Analytics | Firebase Analytics | No |
| Payments | StoreKit 2 | No (only if monetizing) |

## The most important findings

1. **Now Playing is the real bottleneck, not lyrics.** The App Store build cannot use the private `MediaRemote` framework (not linked, sandboxed). It only works with players it can script. The app's own UI says that on **macOS Tahoe**, Apple Music only reports track info for *library* tracks, not streamed catalog tracks, and it sends users to the developer's **direct-download** sibling app *Dynamic Notch* for wider player support. → [03-now-playing.md](03-now-playing.md)
2. **The backend is a lyrics cache and crowdsourcing loop.** When an Apple Music track plays, the app fetches the TTML syllable lyrics and **uploads them to `api.musiclyrics.cn/sync_lyrics`** (`musicLyrics.upload = true`). Spotify and other users then get those lyrics from the server. The server also proxies Musixmatch, and the app fires Musixmatch's `tracking_url` pixel as the licence requires. → [06-backend-api.md](06-backend-api.md)
3. **Provider names are obfuscated in remote config:** `now`=NetEase, `quick`=QQ, `quick1`=QQ (alt), `kite`=Kugou, `guci`=Gecimi, `say`=Syair, `act`=Apple, `llib`=LRCLIB, `mxm`=Musixmatch. The default order is QQ → Kugou → NetEase, with LRCLIB as backup. → [04-lyrics-pipeline.md](04-lyrics-pipeline.md)
4. **The internal lyric format is LyricsX's extended LRC:** `[mm:ss.xxx]line`, `[..][tt]<ms,charIndex>…` for word timing, and `[..][tr:zh-Hans]…` for translations.
5. **Spotify uses a Web API OAuth app**, optionally with a token-swap backend. Because Spotify locked down the Web API in 2024–2026 (dev-mode user caps, Premium requirement, extended-quota gate), the app lets users **paste their own Client ID and Client Secret**.

## What this means for sika

**Decision: Shazam-only detection.** sika doesn't integrate with any player or music service (no Spotify, YouTube or Apple Music APIs, no AppleScript, no MediaRemote). It runs ShazamKit on a **Core Audio system-audio tap** and re-identifies every ~10 s, the same habit as Dynamic Lyrics' Shazam auto mode, with these upgrades:

- it works with headphones,
- it notices a pause instantly from silence,
- it catches seeks and song changes quickly.

Lyrics come from LRCLIB with a local cache, and translation from Apple Translation. Because everything is a public Apple API, both direct distribution and the App Store stay possible. Details are in [07-replacement-plan.md](07-replacement-plan.md).
