# 01 · App overview

## Identity

| Field | Value |
|---|---|
| Display name | Dynamic Lyrics (中文: 灵动歌词) |
| Bundle id | `com.bing.lyrics` |
| Version | 2.0.3 (build 177). The App Store already lists 2.0.7 |
| Team ID | `NAC5X5LCW4` |
| Developer | 云冰 谭 (Tan Yunbing). Seller is Guangzhou Haoke Information Technology Co., Ltd. |
| Distribution | Mac App Store (`_MASReceipt` present). App id `6476125287` |
| Min macOS | 14.6 (widget 14.0) |
| Built with | Xcode 26.x, macOS 26.5 SDK, universal binary (x86_64 + arm64), hardened runtime |
| Category | `public.app-category.music` |
| `LSUIElement` | `true`: a menu-bar app with no Dock icon |
| Website / docs | `musiclyrics.cn`, help site `dynamic-lyrics.super.site` (Super.so/Notion) |
| China ICP | 粤ICP备2024176912号-2A, shown in the About screen |
| Sibling app | **Dynamic Notch**, direct download from `musiclyrics.cn/mac`, same developer |

The source tree path leaked in the binary is `/Users/bing/Desktop/bing/Lyrics-iOS/`. It is one project for iOS, iPadOS and macOS, and it shows in the Mac build: there are strings for Live Activities, CarPlay, Apple Watch, StandBy, the lock screen and Control Center widgets.

## Bundle layout

```
Dynamic Lyrics.app/Contents
├── MacOS/Dynamic Lyrics                     28.5 MB universal Mach-O
├── PlugIns/lyricsWidgetExtension.appex      WidgetKit extension (19.6 MB, re-embeds the lyrics engine)
├── Frameworks/
│   ├── FirebaseAnalytics.framework
│   ├── GoogleAppMeasurement.framework
│   └── GoogleAppMeasurementIdentitySupport.framework
└── Resources/
    ├── GoogleService-Info.plist             Firebase project "dynamiclyrics-28e7c"
    ├── systemConfig.plist                   default remote config (see 04 / 06)
    ├── singerConfig.plist                   English→Chinese song/artist title map (Jay Chou etc.)
    ├── Metadata.appintents                  App Intents (Shortcuts / Control Center)
    ├── Custom-Regular.otf                   bundled lyric font
    ├── 横向视频*.mov                         onboarding/demo videos ("landscape video")
    ├── sound.m4a
    ├── *.lproj                              en, zh-Hans, zh-Hant, ja, ko, es, fr, ar
    └── <SPM resource bundles>               TCA, Sharing, Kingfisher, Alamofire, SnapKit, Defaults,
                                             KeyboardShortcuts, SwiftyOpenCC, Reachability, Firebase…
```

## Entitlements (main app and widget are nearly identical)

| Entitlement | Why |
|---|---|
| `com.apple.security.app-sandbox` | App Store requirement. **This is the root cause of its Now Playing limits** |
| `com.apple.security.application-groups` = `NAC5X5LCW4.com.bing.lyrics` | Shares state and lyrics with the widget |
| `com.apple.security.automation.apple-events` | AppleScript to music players |
| `com.apple.security.temporary-exception.apple-events` | Allowlist: `com.apple.Music`, `com.apple.iTunes`, `com.spotify.client`, `com.coppertino.Vox`, `com.audirvana.Audirvana[-Studio/-Plus/-Origin]`, `com.swinsian.Swinsian` |
| `com.apple.security.device.audio-input` | Microphone for Shazam mode |
| `com.apple.security.network.client` | Lyrics/API calls |
| `com.apple.security.files.user-selected.read-only` | Import local `.lrc` files |

Info.plist extras:
- `NSAppleEventsUsageDescription` / `NSAppleMusicUsageDescription`: "We need media info to search for lyrics"
- `NSMicrophoneUsageDescription`: song recognition
- `NSPhotoLibraryAddUsageDescription`: save lyric share images
- URL schemes `dynamic-lyrics://`, `spotify-lyrics://` (Spotify OAuth callback `spotify-lyrics://spotify-login-callback`), `spotify-lyrics-quick-start://`
- `LSApplicationQueriesSchemes`: `spotify`
- **ATS:** `NSAllowsArbitraryLoads = true`, plus explicit HTTP exceptions for `126.net, 163.com, gecimi.com, kugou.com, qq.com, search.crintsoft.com, syair.info, ttpod.com, viewlyrics.com, xiami.com, xiami.net`. This list is copied straight from LyricsX.

## Features (from code and localizations)

**Mac display surfaces**
- **Status-bar lyrics:** the current line in the menu bar, with an adjustable character length, optional translation and a merged icon.
- **Floating lyrics panel** (`FloatingPanel`, `MacFloatingLyricsView`): single or two-line, blur background, font and size, alignment, cover-colour tint, shadow, hover-to-hide, controls on hover, auto-hide on pause after 5s, 30s, 1 min, 5 min or never, choice of screen.
- **Notch "Dynamic Island"** (`NotchPanel`, `MacNotchView`, `NotchHomeView`, `NotchViewModel`, `NotchShape`): an island around the MacBook notch that expands on hover, click or two-finger swipe down. It can show lyrics under the notch in one or two lines, with an independent width, a translation line, and a hide-when-fullscreen option (`FullscreenMediaDetector`).
- **Full-screen lyrics window** (`fullScreenLyricsWindow`), optionally opened at launch.
- **Desktop widgets** (WidgetKit) with themes (light/dark × background/artwork), vinyl/cover styles, a refresh button and a "real-time update" toggle.
- **Audio spectrum** visual (`AudioSpectrum`).

**Lyrics features**
- Automatic search and match across many providers, plus a manual search UI (`LyricsSearchView`) with a "supports word-by-word" badge.
- Word-by-word (karaoke) highlighting, with a global or per-song force-disable.
- Translation through Apple's **Translation** framework (choose target language, download language packs). Simplified→Traditional Chinese uses **OpenCC**.
- Lyric delay: global plus per-song (±0.5s steps), and a separate CarPlay delay on iOS.
- Upload local lyric files (`UploadLyricsView`), refresh local lyrics, clear cache.
- **Report wrong lyrics** (wrong lyrics or wrong timing), sent to the backend.
- Mark a song as "pure music" (instrumental).
- Lyric **share cards** as images: 9:16, 3:4, 1:1 and long strip. Premium removes the watermark.
- A credits filter strips lines like "作词:", "Producer:", "Guitar:" (regex list in config).

**Player connection**
- Apple Music (AppleScript and MusicKit), Spotify (desktop app via AppleScript, or Spotify Web API), Vox, Audirvana, Swinsian.
- **Shazam mode**: recognises music from the mic at an interval, for players it can't connect to.
- Playback controls: play/pause, next, previous, seek, and Spotify "Like" (needs a custom Client ID).

**System integration**
- Global hotkeys (`KeyboardShortcuts`), launch at login (`LaunchAtLogin` / ServiceManagement).
- App Intents: toggle the floating lyrics, music actions (play/pause, next, previous), show Premium, Control Center toggle.
- TipKit onboarding tips.

## Monetization

StoreKit 2 (`StoreBrain`):
- `com.bing.lyrics.premium` is lifetime ($9.99), `com.bing.lyrics.premium.year` ($4.99, the default offer, with a free trial), `com.bing.lyrics.premium.month` ($1.49).
- `checkIsNewUser`: some grandfathering logic ("premium is purchased by isNewUser Check").
- There is refund-status checking, and a "👑 Get Free Premium" page (probably free Premium in exchange for a review or share).
- Premium unlocks themes, hides the share watermark, and gives the "full functionality on Mac/mobile".

## Telemetry

- Firebase Analytics (GoogleAppMeasurement) with IDFA/ATT-related paths (`app-analytics-services*.com`, `googleadservices.com` deeplink) and `api-adservices.apple.com` (Apple Search Ads attribution).
- Its own `recordLyricsViewIfNeed()` plus the Musixmatch `tracking_url` pixel.
- The App Store privacy label claims only "Usage Data" and "Diagnostics", not linked to the user.
