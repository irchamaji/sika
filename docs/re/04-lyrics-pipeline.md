# 04 · Lyrics pipeline

## Providers in the binary

The `LyricsService.LyricsProviders` enum, plus the app's own backend:

| Provider class | Codename in config | Endpoint(s) | Notes |
|---|---|---|---|
| `QQMusic` | `quick` | `https://u.y.qq.com/cgi-bin/musicu.fcg` (`music.search.SearchCgiService` / `DoSearchForQQMusicDesktop`), `https://c.y.qq.com/qqmusic/fcgi-bin/lyric_download.fcg?` | Returns **QRC** (encrypted, word-timed). Decrypted by `QQMusicQrcDecrypter` (3DES-like with hardcoded keys, zlib) |
| `QQMusic1` | `quick1` | `https://c.y.qq.com/splcloud/fcgi-bin/smartbox_new.fcg?`, `https://c.y.qq.com/lyric/fcgi-bin/fcg_query_lyric_new.fcg?` | Alternate QQ path, plain LRC + translation |
| `Kugou` | `kite` | `http://lyrics.kugou.com/search?`, `http://lyrics.kugou.com/download?` | **KRC** (word-timed), base64 + XOR + zlib |
| `NetEase` | `now` | `http://music.163.com/api/search/pc?`, `http://music.163.com/api/song/lyric?` | LRC + `tlyric` translation (+ `klyric`/`yrc` word-timed upstream). Spoofs a Safari UA |
| `LrcLib` | `llib` | `https://lrclib.net/api/get/…`, `https://lrclib.net/api/search?` | **Open, free, no key**. Synced LRC + plain |
| `Gecimi` | `guci` | `http://gecimi.com/api/lyric` | Old Chinese DB, mostly dead |
| `Syair` | `say` | `https://syair.info/` | Indonesian/Malay lyrics site (HTML scrape) |
| `ViewLyrics` | — | `http://search.crintsoft.com/searchlyrics.htm` (MiniLyrics XML protocol) | Legacy, dead |
| `Xiami` | — | `http://api.xiami.com/web?` | Service shut down in 2021, dead |
| (Lyricsify) | — | `https://www.lyricsify.com/search?` | HTML regex scrape (`<div class="entry">…`) |
| **Apple** | `act` | `https://amp-api.music.apple.com/v1/catalog/{storefront}/songs/{id}/syllable-lyrics` | **Private API.** TTML with per-syllable timing. See below |
| **Musixmatch** | `mxm` | through the backend (`tracking_url`, `lyrics_copyright`) | Licensed lyrics. The app calls the tracking pixel |
| **MusicLyricsProvider** | — | `https://api.musiclyrics.cn/get_lyrics` | The developer's backend. See [06](06-backend-api.md) |

The codename mapping comes from matching the order of the codename list (`now, quick, quick1, kite, guci, say, act, llib, mxm`) to the order of the rawValue enum (`netease, qq, qq1, kugou, gecimi, syair, apple, lrclib, musixmatch`). It is inferred but consistent with the default config.

### Default remote config (`systemConfig.plist`, ver 26)

```jsonc
{
  "sers":     ["quick", "kite", "now"],   // QQ → Kugou → NetEase
  "backSers": ["llib"],                    // LRCLIB fallback
  "matchQuality": 1,                       // min quality threshold / fuzzy setting
  "musicLyrics": { "fromServer": true, "fromMusic": true,  "upload": true,  "access": "<RNCryptor blob>" },
  "otherLyrics": { "fromServer": true, "fromMusic": false, "upload": false, "access": "" },
  "filtrate": { "enabled": true, "filterKeys": [ /* credit-line regexes, see below */ ] },
  "localLyrics": false, "smoothLA": true, "showSubTitle": true,
  "showFreeShare": true, "showCo": false, "trackCo": true,
  "store": { "defaultId": "com.bing.lyrics.premium.year", "products": [ … ] }
}
```

- `musicLyrics` applies when the source is **Apple Music**: ask the server, ask Apple directly, and **upload** what Apple returned.
- `otherLyrics` applies to Spotify and others: server only.
- `access` is an RNCryptor-encrypted token. Most likely it's an Apple Music developer token (JWT) so the app doesn't have to scrape one. The server can rotate it (`updateRenewAccessToken`, `renewAccessTokenKEY`). The app holds a hardcoded 16-character key for this. I didn't decrypt it.

### Credit-line filter (shipped regexes)

```
/(by|title|song|album|artist|singer|lyrics|at|OP|SP|Producer|House|A&R|Violin|Viola|Cello|Studio|String)s?\s*[:：∶]
/(publisher|Session|technician|PUB|Keyboard|Guitar|Gtrs|Bass|Drums|Synths|Vocal|Arrangement|Editing|Engineer|Synthesizer|Programming)s?\s*[:：∶]
/(作词|作曲|编曲|演唱|制作|歌词|翻译|词|曲|制作人)\s*[:：∶]
/\w+(\.\w+){2}          ← domains / watermarks
```

## Apple Music word-by-word lyrics

From `getLyricsFromAppleMusic(_:searchReq:)` and `SynedLyricTTMLParser`:

1. **Developer token:** use `access` from config, or scrape it. The scraping path fetches `https://music.apple.com`, finds the JS bundle under `https://music.apple.com/assets/`, and regex-matches a JWT `eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+`. Errors: `JSFileNotFound`, `AccessTokenNotFound`. Flag: `isUsingWebToken`.
2. **User token:** get it from MusicKit's `MusicUserTokenProvider`. The header literal in the binary is **`Media-User-Token`** (other open-source clients use `Music-User-Token`, and both appear in the wild). It requires an active Apple Music subscription.
3. `GET https://amp-api.music.apple.com/v1/catalog/{storefront}/songs/{catalogId}/syllable-lyrics` with `Authorization: Bearer <dev token>` and `Origin: https://music.apple.com`.
4. The response holds `data[0].attributes.ttml`. It is parsed (`<p begin end>` lines, `<span begin end>` syllables, with whitespace marking word boundaries, plus background vocals and agents) into the internal format.

⚠️ Private, undocumented endpoint and a scraped token. That is against Apple's terms, and Apple can break it at any time.

## Internal format: LyricsX "extended LRC"

There's a sample (Sia, "Chandelier") embedded for previews:

```
[02:30.525]Through the night
[02:30.525][tr:zh-Hans]做穿越黑夜的百灵
[02:30.525][tt]<0,0><210,8><440,12><840,18><840>
```

- `[mm:ss.xxx]text` is a standard line.
- `[time][tr:<lang>]text` is a translation attached to the line at the same timestamp.
- `[time][tt]<ms,charIndex>…<endMs>` is the **word timing**. Each `<offsetMs,charIndex>` says "at line-start + offsetMs, highlight up to character index". The last `<n>` is the line duration.
- ID tags `[ti:] [ar:] [al:] [by:] [offset:] [length:]` are supported (`^(?!\[[+-]?\d+:\d+(?:\.\d+)?\])\[(.+?):(.+)\]$`).
- Inline translation is also accepted as `text【translation】`.
- Other parsed formats include Kugou KRC `<start,dur,0>word`, QRC `word(start,dur)`, NetEase YRC `[start,dur](start,dur,0)word`, enhanced LRC `<mm:ss.xx>word`, and TTML.

This format is a good choice to adopt (or at least import and export) because LyricsX users already have files in it.

## Matching and quality

- The `Lyrics+Quality` scoring (from LyricsKit) compares title and artist similarity and duration difference, and gives a bonus for being time-tagged or having a translation or word timing. `matchQuality` sets the threshold.
- A "fuzzy matching" toggle can fall back to a looser match from the lyrics library, with a warning that it may pick wrong lyrics.
- `singerConfig.plist` (remote-updatable through `singer_config`) maps English artist and song names to Chinese originals so CJK providers find them.
- `ChineseConverter+Simplify` normalises Traditional to Simplified before comparing.
- Instrumental detection gives "Pure music, please enjoy" (纯音乐，请欣赏), and users can mark a song as pure music.

## Timing / delay

The effective offset = **global delay** + **per-song delay** (±0.5 s steps, persisted) + **server fix** (`get_lyrics_fix_list` returns `lyrics_id`, `fix_type`, `delay`, `player`, synced incrementally by `timestamp`). There's a CarPlay-specific delay on iOS.

## Translation

- `TranslationManager` uses Apple's **Translation** framework (`TranslationSession`, macOS 15+). It runs on-device, needs a downloaded language pack, and auto-detects the source language. It skips translation when source equals target.
- When the provider already has a translation (NetEase `tlyric`, QQ trans, `[tr:]` tags), that one is used first.
- OpenCC (via `SwiftyOpenCC`) gives the "Show Traditional Chinese" option.

## Caching

- Lyrics are cached to disk (`cacheToDiskKey` / `cacheToDiskDate`, `Lyrics+Persist`) in the sandbox and app group.
- User-uploaded files live in Documents and are never cleared by "Clear lyrics cache".
- Config blobs live in UserDefaults with `last…UpdateTime` keys and are refreshed when `ver` changes.
