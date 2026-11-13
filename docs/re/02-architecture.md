# 02 · Architecture

## Source tree (reconstructed from leaked `#file` paths)

```
Lyrics-iOS/
├── LyricsXCore/                         ← local SPM package, forked from ddddxxx/LyricsXCore
│   └── Sources/LyricsXCore/
│       ├── Composable/
│       │   ├── LyricsXCoreModel.swift          root TCA state/action
│       │   ├── LyricsMusicPlayerModel.swift    player state reducer
│       │   ├── LyricsSearchingModel.swift      search reducer
│       │   └── Manager/
│       │       ├── LyricsManager.swift         provider orchestration (Combine publishers)
│       │       └── MusicPlayerManager.swift    picks/aggregates players
│       └── Misc/Lyrics+Persist.swift           disk cache of lyrics
├── lyrics/                              ← app target ("Dynamic_Lyrics" Swift module)
│   ├── lyricsApp.swift                         @main SwiftUI App, AppDelegate
│   ├── Config/ConfigManager.swift              remote config (sys/singer/alert), access tokens
│   ├── WebAPI/
│   │   ├── LyricsServiceManager.swift          backend client: get/sync/check/report/fix list
│   │   └── MusixmatchTrackingClient.swift      fires Musixmatch tracking pixel
│   ├── Shared/Data/
│   │   ├── LyricsBrain.swift                   app-level lyrics coordinator
│   │   ├── Helper/KeychainHelper.swift         Spotify session / tokens
│   │   ├── Helper/MusicPlayerTimerHelper.swift playback-position ticker
│   │   └── AppIntent/*.swift                   Shortcuts / Control Center intents
│   ├── Helper/StoreBrain.swift                 StoreKit 2
│   ├── Helper/Tips/TipsCenter.swift            TipKit
│   ├── Component/TranslationEmptyView/
│   └── Composable/
│       ├── FullLyrics/NowPlayingLyricsView.swift
│       ├── LyricsSearch/{LyricsSearchView,UploadLyricsView}.swift
│       ├── Store/PremiumView.swift
│       └── Mac/
│           ├── MacFloatingLyricsView.swift
│           ├── Notch/{MacNotchView,NotchHomeView}.swift
│           └── Setting/MacGeneralSettingsView.swift
└── lyricsWidget/Widget/Common/LyricsWidget+Provider.swift
```

## Swift modules found in the binary

| Module | Origin | Role |
|---|---|---|
| `Dynamic_Lyrics` | app | UI, config, backend client, store |
| `LyricsXCore` | fork of ddddxxx/LyricsXCore | TCA models, `LyricsManager`, `MusicPlayerManager`, `TranslationManager` |
| `LyricsCore` | ddddxxx/LyricsKit (`LyricsCore` target) | `Lyrics` model, LRC parsing/regex, metadata |
| `LyricsService` | ddddxxx/LyricsKit (`LyricsService` target), **extended** | `LyricsProviders.*`, QRC decrypter, TTML parser, **`MusicLyricsProvider` (own backend)** |
| `MusicPlayer` | ddddxxx/MusicPlayer, **extended** | `MusicPlayers.{Scriptable,Agent,NowPlaying,Virtual,SpotifyWeb,Shazam}`, `SPTWebSessionManager`, ObjC `LXScriptingMusicPlayer` |
| `MusadoraKit` | rryam/MusadoraKit | MusicKit convenience wrapper (catalog, user token) |
| `ComposableArchitecture`, `Dependencies`, `Sharing`, `CasePaths`, `SwiftNavigation`, `IdentifiedCollections`, `CustomDump`, `Clocks`, `CombineSchedulers` | Point-Free | state management |
| `Alamofire` | | HTTP |
| `Kingfisher` | | artwork image loading/cache |
| `SnapKit` | | AppKit/UIKit auto layout |
| `Defaults` (+ iCloud sync), `KeyboardShortcuts`, `LaunchAtLogin` | sindresorhus | prefs, hotkeys, login item |
| `SwiftUIIntrospect` | siteline | reach into SwiftUI's AppKit views |
| `SwiftyOpenCC` | | Simplified↔Traditional Chinese |
| `RNCryptor` | | decrypts the `access` token blob in remote config |
| `SwiftyBeaver` | | logging ("Save Logs" button) |
| `Reachability` | ashleymills | network status |
| `DynamicColor` | | cover-colour extraction and tinting |
| `CXExtensions`, `CXCompatible`, `SwiftCF`, `GenericID`, `CoreGraphicsExt`, `IOKitExt` | ddddxxx utility libs | come with LyricsX |
| Firebase Core / Installations / Analytics | Google | analytics |

Apple frameworks linked: SwiftUI, AppKit, Combine, **MusicKit**, **MediaPlayer**, **ShazamKit**, **Translation** (+ `_Translation_SwiftUI`), **WidgetKit**, **AppIntents**, **StoreKit**, **TipKit**, **ScriptingBridge**, AVFoundation, Accelerate (spectrum FFT), CoreText (ruby/furigana `CTRubyAnnotation`), WebKit (`MacWebView` for help pages), IOKit (display/notch detection), Carbon (hotkeys), ServiceManagement, Charts, PhotosUI, Network, SystemConfiguration, Security (Keychain), libsqlite3.

**Not linked:** `MediaRemote.framework` (private). There is no ScreenCaptureKit and no Core Audio process taps. See [03](03-now-playing.md).

## Processes

```
┌───────────────────────────── Dynamic Lyrics.app (LSUIElement, sandboxed) ─────────────────────────────┐
│ AppDelegate / SwiftUI App                                                                             │
│   ├─ NSStatusItem  → status-bar lyrics + menu                                                         │
│   ├─ FloatingPanel (NSPanel)  → floating lyrics                                                       │
│   ├─ NotchPanel (NSPanel at notch) → "Dynamic Island"                                                 │
│   ├─ Full-screen lyrics window / Settings window                                                      │
│   └─ TCA Store (LyricsXCoreModel)                                                                     │
│        ├─ MusicPlayerManager ─► MusicPlayers.{Scriptable(Music/Spotify/Vox/…), SpotifyWeb, Shazam}    │
│        ├─ LyricsManager ──────► LyricsProviders.Group[ QQ, Kugou, NetEase, LRCLIB, Apple, Server… ]   │
│        └─ TranslationManager ─► Apple Translation session                                             │
│   ConfigManager ─► api.musiclyrics.cn/{sys_config, singer_config, alert_config}                        │
│   LyricsServiceManager ─► api.musiclyrics.cn/{get_lyrics, sync_lyrics, check_lyrics, report_lyrics…}   │
└───────────────────────────────────────────────┬───────────────────────────────────────────────────────┘
                                                │ App Group NAC5X5LCW4.com.bing.lyrics (UserDefaults/files)
┌───────────────────────────────────────────────▼──────────────────────────┐
│ lyricsWidgetExtension.appex (WidgetKit)                                  │
│   LyricsWidget+Provider: timeline built from shared state; can itself    │
│   query players and lyric providers (engine re-linked into the appex)    │
└──────────────────────────────────────────────────────────────────────────┘
```

## Data flow for one song

1. **Track change** arrives through a distributed notification (`com.apple.Music.playerInfo`, `com.spotify.client.PlaybackStateChanged`, …), a Spotify Web API poll, or a Shazam match. The result is a `MusicTrack` (title, artist, album, duration, persistentID, artwork) plus a `PlaybackState` (playing/paused, position).
2. `LyricsBrain` / `LyricsManager` builds a `LyricsSearchRequest`. Title and artist are cleaned, and the `singerConfig` map translates English titles to Chinese (for example "Blue and White Porcelain" → 青花瓷) so CJK providers can match.
3. **Cache check** (`Lyrics+Persist`, `cacheToDiskKey`, `cacheToDiskDate`), plus local user-uploaded lyrics.
4. **Backend first** (`getLyricsFromService`). If the track is Apple Music and there's a token, it also calls **Apple syllable-lyrics** (`getLyricsFromAppleMusic`).
5. Otherwise the **provider fan-out** runs in the configured order, results are ranked by `Lyrics+Quality`, and the `backSers` fallback is tried.
6. The selected lyrics are filtered (credit-line regexes), and **delay** is applied (global, then per-song, then server `fix_list`). Optionally they are translated and converted with OpenCC.
7. **Side effects:** a good Apple Music result is uploaded with `sync_lyrics`. A Musixmatch result fires its `tracking_url`. The view is recorded.
8. A ticker (`MusicPlayerTimerHelper`, which extrapolates from the last known position × playbackRate) drives the line and word highlight across all surfaces and pushes to the widget.

## Patterns worth copying

- **TCA + a shared-core package**: UI targets (app, widget) stay thin, and the core is testable.
- **Provider protocol + Group provider** (from LyricsKit): each source is a Combine publisher, and `Group` merges them with a timeout (`LyricsError.timeOut`).
- **Remote-configurable provider order** (`sers`, `backSers`), with codenames, so you can drop a source without shipping an update.
- **Circuit breaker** on the backend: after 2 consecutive failures the service is "degraded" and skipped for 10 minutes.
