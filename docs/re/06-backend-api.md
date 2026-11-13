# 06 · Backend: `api.musiclyrics.cn`

The developer runs a small backend. Everything below is reconstructed from strings and Codable field names in the binary. **No traffic was captured**, so HTTP methods, exact field-to-endpoint mapping and auth details are inferred. Confirm them with a proxy (mitmproxy or Proxyman) before relying on any of it.

## Endpoints

| Endpoint | Caller | Purpose |
|---|---|---|
| `GET/POST /sys_config` | `ConfigManager.checkUpdateSystemConfigServerData(forceUpdate:)` | Remote `systemConfig` (provider order, filters, store products, Apple token blob). Versioned with `ver` |
| `/singer_config` | `checkUpdateSingerConfigServerData` | English→Chinese artist/song title map |
| `/alert_config` | `updateAlertConfigData()` | In-app announcements |
| `/get_lyrics` | `LyricsServiceManager.getLyricsFromService(_:searchReq:)` | **Main lookup**: server-side cached, curated or licensed lyrics |
| `/sync_lyrics` | `syncLyricsToService(_:lyrics:)` | **Upload** lyrics obtained on-device (Apple Music TTML) to the server |
| `/check_lyrics` | `checkLyricsInService(_:)` | "Does the server already have this?" (`exists`), to avoid re-uploading |
| `/get_lyrics_fix_list` | `getLyricsFixList(timestamp:)` | Incremental list of timing fixes |
| `/report_lyrics` | `reportLyrics(_:lyrics:reportType:)` | User reports (wrong lyrics, wrong timing) |

Feedback goes to the email `feedback@musiclyrics.cn`.

## Inferred request fields (common envelope plus track identity)

```jsonc
{
  "app": "mac",            // or ios
  "ver": "2.0.3",
  "osVer": "26.x",
  "lang": "en",
  "region": "ID",
  "songId": "1440…",       // Apple Music catalog id when available
  "isrc": "USRC1…",        // from Apple / Spotify / Shazam
  "spotifyId": "3n3P…",
  "title": "Chandelier",
  "artist": "Sia",
  "album": "1000 Forms of Fear",
  "duration": 216.12,
  "storefront": "id"
  // sync_lyrics adds: "content": "<extended LRC>", "source": "apple"
  // report_lyrics adds: "lyricsId", "reportType"
}
```

## Inferred responses

```jsonc
// envelope
{ "code": 0, "errMsg": "", "data": { … }, "timestamp": 1731400000 }

// get_lyrics → data
{ "lyrics_id": "…", "content": "[00:12.300]…", "source": "mxm|apple|…",
  "tracking_url": "https://…musixmatch…",   // fired by MusixmatchTrackingClient
  "lyrics_copyright": "Lyrics powered by Musixmatch…" }

// check_lyrics → data
{ "exists": true }

// get_lyrics_fix_list → data
{ "list": [ { "lyrics_id": "…", "fix_type": 1, "delay": -0.5, "player": "spotify" } ],
  "timestamp": 1731400000 }
```

## Client behaviour

- **Circuit breaker:** `"Service degraded after 2 consecutive failures"`, then `"Service is degraded, skipping getLyricsFromService"`, then `"Service degradation reset after 10 minutes"`. One success resets the counter.
- A hardcoded 16-character key sits next to the get_lyrics code. It's probably an HMAC or signing key for requests, or the RNCryptor password for the `access` blob. I didn't extract it on purpose.
- Config refresh is throttled per type (`last…UpdateTimeUserDefaultsKEY`) and forced on version bumps.

## How the crowdsourcing loop works

```
Apple Music subscriber plays a song
   └─► app gets TTML syllable lyrics from Apple (private API, user's own token)
         └─► check_lyrics(songId/isrc) → not exists → sync_lyrics(content)
                                                         │
Spotify / other user plays the same song (matched by ISRC) │
   └─► get_lyrics(isrc, spotifyId, title…) ◄──────────────┘  word-by-word lyrics without Apple Music
```

Every Apple Music user's client builds the server's word-timed lyric database for free. Musixmatch fills gaps on the server side, which is why the client has to fire its tracking pixel.

## Implications for sika

- You don't *need* a backend for an MVP. LRCLIB plus a local cache covers most Western catalog songs.
- A backend becomes useful for:
  1. a shared cache (fewer hits on fragile unofficial providers),
  2. user corrections and timing fixes shared across users,
  3. holding API keys you can't ship in a binary (Musixmatch, Spotify token swap),
  4. remote config so you can drop a broken provider without an update.
- Contributing back to **LRCLIB** (it accepts publishes through its API with a proof-of-work challenge) gives you crowdsourcing without running servers. Re-uploading Apple's or Musixmatch's lyrics to a public DB raises copyright problems, so don't do it.
