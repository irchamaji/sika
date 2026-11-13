# 05 · Third-party integrations

Every external dependency found, what it is used for, and what a replacement needs.

Legend: **Core** = the app is useless without some equivalent · **Opt** = enhancement · **Biz** = business-only.
Legal risk: 🟢 public/licensed · 🟡 grey (unofficial but widely used) · 🔴 against ToS / private.

## Network services

| Service | Used for | Auth | Tier | Risk | Keep in sika? |
|---|---|---|---|---|---|
| **LRCLIB** (`lrclib.net`) | Synced and plain lyrics | none | Core | 🟢 open DB (community, free, ask for a User-Agent) | **Yes, primary** |
| **api.musiclyrics.cn** (own backend) | Lyrics cache, Musixmatch proxy, fixes, remote config, reports | app params, no user account | Core *for them* | — | Build your own (optional, later) |
| **Apple Music amp-api** `syllable-lyrics` | Word-by-word lyrics | scraped/embedded dev JWT + Music User Token | Opt | 🔴 private API | Optional plugin, off by default |
| **MusicKit / Apple Music API** (`api.music.apple.com`) | Catalog lookup, user token, library playlists | Apple Developer token (MusicKit entitlement) | Opt | 🟢 | Only if you do Apple Music features |
| **Spotify Web API** (`accounts.spotify.com`, `api.spotify.com`) | Now playing (cross-device), controls, Like | OAuth Authorization Code (+ optional token-swap server), user-supplied Client ID/Secret supported | Opt | 🟢 but heavily restricted since 2024–2026 (dev-mode user cap, owner needs Premium, extended quota for big companies only) | Optional, "bring your own Client ID" |
| **Musixmatch** | Licensed lyrics. App fires `tracking_url` pixel | commercial API key (server-side) | Opt | 🟢 if licensed / 🔴 if not | Skip unless you get a licence |
| **QQ Music** (`y.qq.com`, `u.y.qq.com`, `c.y.qq.com`) | Lyrics (QRC word-timed, translations) | none (spoofed clients) | Opt | 🟡/🔴 | Optional, good for C/J/K-pop |
| **Kugou** (`lyrics.kugou.com`) | Lyrics (KRC word-timed) | none | Opt | 🟡 | Optional |
| **NetEase Cloud Music** (`music.163.com`) | Lyrics + translations | none (UA spoof) | Opt | 🟡 | Optional |
| **Syair.info** | Indonesian/Malay lyrics | none (HTML scrape) | Opt | 🟡 | Maybe, since it's relevant for ID users |
| **Lyricsify** | Lyrics (HTML scrape) | none | Opt | 🟡 | Skip |
| Gecimi, ViewLyrics, Xiami, TTPod | Legacy | — | — | dead | Skip |
| **Firebase Analytics** + Google App Measurement, Firebase Installations | Analytics | API key in plist | Biz | 🟢 (privacy cost) | Replace with something privacy-friendly or nothing |
| **Apple AdServices** (`api-adservices.apple.com`) | Search Ads attribution | — | Biz | 🟢 | Skip |
| **App Store / StoreKit 2** | Premium IAP | — | Biz | 🟢 | Only if on the App Store. Direct builds use Paddle, Lemon Squeezy, Dodo… |
| **Super.so** (`dynamic-lyrics.super.site`) | Help docs | — | Biz | 🟢 | Any docs host |

## On-device Apple frameworks (no external account)

| Framework | Used for | Notes |
|---|---|---|
| ScriptingBridge / Apple Events | Read and control Music, Spotify, Vox, Audirvana, Swinsian | Needs Automation permission per app |
| Distributed notifications | Track-change events | Free |
| **ShazamKit** | Song recognition | Needs the ShazamKit App Service enabled on the App ID (Apple Developer account). Free |
| **Translation** | On-device translation | macOS 15+, language packs |
| WidgetKit, AppIntents, TipKit | Widgets, Shortcuts, tips | |
| MusicKit | Apple Music user token, catalog | Needs MusicKit enabled on the App ID |
| StoreKit 2 | IAP | |
| Keychain | Spotify session, tokens | |

## Open-source libraries (re-usable)

| Library | Licence | Notes |
|---|---|---|
| ddddxxx/LyricsKit (`LyricsCore`, `LyricsService`) | **MPL-2.0** | Provider implementations, parsers, QRC/KRC decoders. MPL is file-level copyleft: modified MPL files must stay open. Your own files can be proprietary |
| ddddxxx/MusicPlayer | MPL-2.0 (check repo) | Scriptable player wrappers, notifications |
| ddddxxx/LyricsX / LyricsXCore | MPL-2.0 | Reference app and TCA core |
| ungive/mediaremote-adapter | BSD-3 (check repo) | System Now Playing on macOS 15.4+ |
| Point-Free TCA etc. | MIT | |
| Alamofire, Kingfisher, SnapKit, Defaults, KeyboardShortcuts, LaunchAtLogin, SwiftUIIntrospect, RNCryptor, SwiftyBeaver | MIT | |
| SwiftyOpenCC / OpenCC | Apache-2.0 / MIT | |
| rryam/MusadoraKit | MIT | MusicKit helpers |

> Note: Dynamic Lyrics ships modified LyricsKit/MusicPlayer code (for example `MusicLyricsProvider`, `SpotifyWebPlayer`, `Shazam`) in a closed App Store binary. Whether that meets MPL-2.0 depends on whether those changes went into MPL-covered files. It doesn't affect sika directly, but avoid the same ambiguity: keep MPL-derived files in a public fork.

## sika's actual dependency list (Shazam-only decision)

| Dependency | Why | Cost |
|---|---|---|
| **Shazam** recognition | Song identification + playback offset | Official ShazamKit needs the Apple Developer Program ($99/yr). Confirmed: an unsigned build gets HTTP 401. Free alternative: the unofficial Shazam protocol (SongRec/ShazamIO approach). Either way it needs internet. See 07 → "Cost" |
| **Core Audio process tap** (Apple, macOS 14.2+) | System audio feeding Shazam | "System Audio Recording" permission prompt |
| **LRCLIB** | Synced lyrics | Free, no key. Send a descriptive User-Agent |
| Apple Translation (optional) | Line translation | Free, on-device |

Dropped on purpose: Spotify Web API, YouTube, Apple Music / MusicKit / amp-api, AppleScript player control, MediaRemote, Musixmatch, and the CJK scrapers (they can come back later as opt-in lyric *sources*, which is a separate concern from detection).

## So, does it *need* third parties?

- **To exist at all:** it needs one lyrics source (it could be LRCLIB only) and one Now Playing source (local OS APIs). There's no account and no server.
- **To be as good as Dynamic Lyrics:** add CJK providers (unofficial), Apple syllable lyrics (private), a cache backend, Spotify OAuth, and ShazamKit.
- **Everything else** (Firebase, StoreKit, AdServices, Super.so) is business plumbing.
