# Appendix · Evidence and method

## How this was extracted (reproducible)

`lipo`, `strings` and `otool` were blocked because the Xcode licence isn't accepted (`sudo xcodebuild -license`), so I used plain Python:

```bash
A="/Applications/Dynamic Lyrics.app/Contents"
plutil -p "$A/Info.plist"
codesign -d --entitlements - "$A/.."
plutil -p "$A/Resources/systemConfig.plist"
plutil -convert json -o - "$A/Resources/en.lproj/Localizable.strings"
python3 -I tools/extract_strings.py "$A/MacOS/Dynamic Lyrics" | sort -u > main_strings.txt
```

Swift module names come from mangled-symbol prefixes (`$s<len><Module>`), and class names from `_TtC<len><Module><len><Class>`.

Not done: no traffic capture, no disassembly or decompilation, no decryption of the `access` blob, and no reading of the sandbox container (TCC-protected). Next step if needed: run Proxyman/mitmproxy against the app to confirm [06-backend-api.md](06-backend-api.md).

## All network URLs in the main binary (deduplicated, Apple PKI removed)

```
# Own
https://api.musiclyrics.cn/{sys_config,singer_config,alert_config,get_lyrics,sync_lyrics,check_lyrics,get_lyrics_fix_list,report_lyrics}
https://musiclyrics.cn  /mac  /privacy.html  /agreement.html
https://dynamic-lyrics.super.site/…            (help pages, per language)
https://apps.apple.com/app/id6476125287

# Apple
https://amp-api.music.apple.com/v1/catalog/   (+ "/syllable-lyrics")
https://api.music.apple.com/v1/me/library/playlists/
https://music.apple.com  /assets/              (dev-token scraping)
https://api-adservices.apple.com/api/v1/

# Spotify
https://accounts.spotify.com/authorize
https://accounts.spotify.com/api/token
https://api.spotify.com/v1  /me/player  /me/library/contains?uris=spotify:track:

# Lyrics providers
https://lrclib.net/api/get/   https://lrclib.net/api/search?
https://u.y.qq.com/cgi-bin/musicu.fcg
https://c.y.qq.com/qqmusic/fcgi-bin/lyric_download.fcg?
https://c.y.qq.com/lyric/fcgi-bin/fcg_query_lyric_new.fcg?
https://c.y.qq.com/splcloud/fcgi-bin/smartbox_new.fcg?
http://imgcache.qq.com/music/photo/album/
http://lyrics.kugou.com/search?   http://lyrics.kugou.com/download?
http://music.163.com/api/search/pc?   http://music.163.com/api/song/lyric?
http://gecimi.com/api/lyric
https://syair.info/
https://www.lyricsify.com/search?
http://search.crintsoft.com/searchlyrics.htm   http://viewlyrics.com/
http://api.xiami.com/web?   http://h.xiami.com/

# Google / Firebase
https://firebaseinstallations.googleapis.com
https://app-analytics-services.com/…   https://app-analytics-services-att.com/…
https://www.googleadservices.com/pagead/conversion/app/deeplink?…
```

The widget extension contains the same lyrics and player URLs. It re-links the engine but not the config or report endpoints.

## Key class names

```
Dynamic_Lyrics: AppDelegate, LyricsBrain, ConfigManager, LyricsConfigManager, LyricsServiceManager,
                MusixmatchTrackingClient, StoreBrain, TipsCenter, NotchViewModel, FullscreenMediaDetector,
                LyricsDelayHelper, MusicPlayerTimerHelper, AudioSpectrum, DraggableNSView, ToastManager,
                FloatingPanel, NotchPanel, MacWebView, WebAPI, URLTool
LyricsXCore:    LyricsManager, MusicPlayerManager, TranslationManager, Logger
LyricsService:  LyricsProviders.{Group,QQMusic,QQMusic1,Kugou,NetEase,LrcLib,Gecimi,Syair,Xiami,ViewLyrics,Unsupported},
                MusicLyricsProvider, SynedLyricTTMLParser, QrcDecoder, QQMusicQrcDecrypter, Converter
LyricsCore:     Lyrics
MusicPlayer:    MusicPlayers.{Agent,Scriptable,NowPlaying,Virtual,SpotifyWeb,Shazam},
                SpotifyWebPlayer, SPTWebSession, SPTWebSessionManager, SPTWebConfiguration,
                LXScriptingMusicPlayer (ObjC), LXPlayerState (ObjC)
```

## Config and storage keys seen

```
systemConfigUserDefaultsKEY  lastSystemConfigUpdateTimeUserDefaultsKEY
singerConfigUserDefaultsKEY  lastSingerConfigUpdateTimeUserDefaultsKEY
lyricsFixConfigUserDefaultsKEY  lastLyricsFixConfigUpdateTimeUserDefaultsKEY
renewAccessTokenKEY  diskCacheInfoKEY  kBuyAlertShowCountKey
bing.lyrics.SpotifyAccessSession  bing.lyrics.SpotifyWebCustomClientID  bing.lyrics.SpotifyWebCustomClientSecret
com.musadorakit.userToken  cacheToDiskKey  cacheToDiskDate
hideMusicIslandOnFullscreen  expandDynamicIsland  dynamicIslandBottomLyrics  fullScreenLyricsWindow  floatingLyricsPannel
macNotchOpenOnHoverKey  macNotchSelectedScreenKey  showMacNotchPannelKey  …
```

## Spotify OAuth scopes requested

`user-read-playback-state user-modify-playback-state user-read-currently-playing user-read-recently-played user-library-read user-library-modify playlist-read-private playlist-read-collaborative playlist-modify-public playlist-modify-private user-follow-read user-follow-modify user-read-private user-read-birthdate ugc-image-upload app-remote-control`. This is the full default list from Spotify's sample code, far more than a lyrics app needs. sika should request only `user-read-playback-state user-read-currently-playing` (+ `user-modify-playback-state`, `user-library-modify` if controls or likes are wanted).

## Secrets present in the bundle (not reproduced)

- Firebase `API_KEY` in `GoogleService-Info.plist`. Firebase client keys are public by design.
- An RNCryptor-encrypted `musicLyrics.access` token in `systemConfig.plist`.
- A 16-character key literal in `LyricsServiceManager`.

## External sources consulted

- App Store listing: https://apps.apple.com/us/app/dynamic-lyrics/id6476125287
- Dynamic Notch: https://musiclyrics.cn/mac
- LyricsKit (MPL-2.0): https://github.com/ddddxxx/LyricsKit · LyricsX: https://github.com/ddddxxx/LyricsX
- mediaremote-adapter: https://github.com/ungive/mediaremote-adapter
- macOS 15.4 Now Playing breakage: https://forum.keyboardmaestro.com/t/beware-upgrading-to-macos-15-4-if-you-need-now-playing-data/40285
- Spotify extended-access criteria: https://developer.spotify.com/blog/2025-04-15-updating-the-criteria-for-web-api-extended-access · quota modes: https://developer.spotify.com/documentation/web-api/concepts/quota-modes
- Apple syllable-lyrics clients: https://github.com/rryam/MusanovaKit · https://codeberg.org/willooper/LyricaAME-py
