# Sika roadmap (later)

Everything planned after the MVP (M0–M3 are done; see [mvp-plan.md](mvp-plan.md)). In section 1, 1.1–1.3, 1.5 and 1.7 are done and 1.4 and 1.6 are open; in section 3 only 3.19 (Pear Desktop) is done.
Sizes are rough: **S** = an hour or two, **M** = a session, **L** = several sessions.

## 1. Fixes found in real use (do these first)

From the first day of real listening (2026-11-13, many hours of real songs).

| | What | Why | How | Size |
|---|---|---|---|---|
| 1.1 | ✅ **Confirm big timing jumps** (build 5: a jump over 1 s waits for the next match, 3 s later, to agree) | At 15:58 the lyrics jumped back 16.8 s and came back 10 s later. Shazam matched the wrong spot in a repeating chorus once, and Sika trusted it immediately. | A resync larger than ~3 s waits for a second match that agrees (same idea as the two-match rule for switching songs). Small corrections still apply at once. Add an engine test with a scripted wrong offset. | S |
| 1.2 | ✅ **Tests must not write to the real log** (`Log.enabled` is off under `swift test`; C# had `Log.Enabled = false` already) | The test suite logs fake songs ("Song A — Artist") into `~/Library/Logs/sika/sika.log`, so the log and Copy Diagnostics mix real and fake activity. | Let `Log` write to a temp file (or nowhere) when running under tests, e.g. an override set by the test target or an environment variable. | S |
| 1.3 | ✅ **Test-only `--pid` launch race** (the PID lookup retries for up to 3 s while the process is alive) | Launching Sika in muted test mode within ~0.5 s of the target process starting can fail ("pid → audio process failed"). Normal use is unaffected. | Retry the PID → audio-object lookup for a couple of seconds before giving up. | S |
| 1.4 | **Don't listen to meeting apps** | Found 2026-11-14 while checking what reaches Shazam. The system-audio tap is global with no exclusions (`CATapDescription(stereoGlobalTapButExcludeProcesses: [])`), and the silence gate only checks level (−50 dB), not "is this music". So in a Zoom/Teams call the other people's voices are fingerprinted and sent about every 4 s (searching interval) for as long as they talk. Your own voice is not in system audio; it is in Microphone / "both" mode. | Exclude known meeting apps from the tap by bundle ID (zoom.us, Microsoft Teams, Webex, Slack huddles, FaceTime, Discord…), re-resolving PIDs when apps launch. Browser calls (Google Meet) can't be separated from browser music: document that. Optionally also pause the microphone while one of those apps holds the mic. Windows: WASAPI process loopback can exclude only one process tree, so there it is probably "pause while a meeting app is running" instead. | M |
| 1.5 | ✅ **Pause listening** (Mac, build 7: menu → Pause / Resume Listening above Listen To; no shortcut, not saved across launches; Windows tray still to do) | No manual off switch today: the only "Paused" is automatic on silence. Quitting is the only way to stop requests during a meeting. | Menu item + shortcut "Pause Listening" (optionally "for 1 hour"), stops capture so nothing is fingerprinted; the icon shows it. Same in the Windows tray. | S |
| 1.6 | **Write down what is sent** | Nobody had looked before 2026-11-14. Per request: the fingerprint of a 4–10 s clip (`data:audio/vnd.shazam.sig`, spectral peaks only, a few KB, no raw audio), timezone, timestamps, clip length, two random UUIDs (new each request), a fake Android User-Agent, empty `geolocation`/`context`, plus the IP address. No account or device ID. | A short "Privacy" section in README (and windows/README) stating this, the request rate, and 1.4/1.5. Check whether the response sets cookies or IDs we'd resend (we use `URLSession.shared`, which keeps cookies). | S |
| 1.7 | ✅ **Ignore bogus lyric lengths** (build 7, Mac and Windows: `Lyrics.trustedDuration`) | 2026-11-14: LRCLIB gave 3 s for Senja Sudut Kota and 4 s for Kami Belum Tentu. The engine "ended" the song at once, re-identified it, and looped about twice a second until Shazam answered 429. | A length under 30 s or before the last timed line is ignored, for both the song-end check and the "forget after misses" rule. Engine test with a 3 s length. | S |

## 2. Checks for you

- **Muted volume:** mute the Mac, play music, open the menu → Troubleshooting → Audio level. A number (not "no signal") means Sika keeps working while muted.
- **Open at login:** Settings → General → "Open Sika at login" (left off on purpose).
- **Listen to the microphone:** menu → Listen To → Microphone, allow Microphone when macOS asks, play a song from a phone or TV nearby. It should be identified like system audio. Also try: deny the permission (→ "Sika can’t hear the microphone"), plug in or unplug a headset mid-song, and in a quiet room check the menu's Audio level (below −50 dB means Sika pauses when the music stops). Then Listen To → "Mac Audio, Then Microphone": play on the Mac, pause it, play from the phone (after ~3 s the menu says "(microphone)" and the phone's song is found), then play on the Mac again (back at once).

## 3. Features

### Display

| | Feature | Notes | Size |
|---|---|---|---|
| 3.1 | **Notch mode** (Dynamic Island style) | Lyrics around the MacBook notch, the main thing Dynamic Lyrics has that Sika doesn't. A panel pinned to the notch area (`NSScreen.safeAreaInsets` / `auxiliaryTopLeftArea`), expands on hover, compact current line underneath. Hide in full-screen apps. Option to show on a chosen screen. | L |
| 3.2 | **Word-by-word highlighting** | Karaoke fill as each word is sung. Needs word timing: LRCLIB enhanced LRC (`<mm:ss.xx>word`) when present; NetEase/QQ/Kugou formats (see 3.5) carry it more often. Extend `LyricLine` with word ranges and animate a gradient mask in the panel. | M–L |
| 3.3 | **Menu-bar marquee** | Long lines currently get cut with "…". Scroll them instead, or show the line in two parts. | S |
| 3.4 | **Full-screen lyrics view** | Big lyrics with artwork-tinted background, like Dynamic Lyrics' full-screen window. Shazam already gives artwork URLs. | M |

### Lyrics

| | Feature | Notes | Size |
|---|---|---|---|
| 3.5 | **More lyric sources** | For K-pop, J-pop and C-pop that LRCLIB lacks: NetEase, QQ Music, Kugou (unofficial; port from LyricsKit, MPL-2.0, keep those files open). Indonesian coverage was fine on LRCLIB today; Syair.info as a fallback if gaps appear. Behind toggles in Settings, tried after LRCLIB, with a remote-free kill switch per source. | M per source |
| 3.6 | **Translation under lines** | Apple's on-device Translation framework (macOS 15+), language packs, cached per line. Separate from pronunciation (which shows how it sounds); both can show. | M |
| 3.7 | **Better pronunciation** | Known limits: Japanese verb endings split ("dashi ta" → "dashita"), rare kanji readings follow Apple's dictionary (紅蓮華 → "guren ka"), Korean double-consonant finals simplified (읽어, 없어). Join auxiliary verbs, add a small reading override table, handle the Korean cluster cases. | S–M |
| 3.8 | **Contribute timings to LRCLIB** | When you fix a song's timing or pick lyrics, offer to publish the corrected synced lyrics to LRCLIB (its API takes publishes with a proof-of-work challenge). Never upload third-party lyrics as-is. | M |
| 3.19 | **Follow more music apps** | ✅ Pear Desktop (YouTube Music) since build 9: `PlayerLink` gives the song and exact position, no Shazam while it plays. Next: Spotify and Apple Music report `player position` through AppleScript (Automation permission), a `PlayerLink` each. | S per app |

### Sharing and other uses

| | Feature | Notes | Size |
|---|---|---|---|
| 3.9 | **OBS / stream overlay** | Serve the current line on a local web page (WebSocket) to use as an OBS browser source. Styling from the panel settings. | M |
| 3.10 | **Share as image** | Lyric card (9:16, 1:1, 3:4) with song, artist and artwork, saved or copied. | M |
| 3.11 | **Language learning** | Dual lines (original + pronunciation + translation), save lines to a vocabulary list or export to Anki. | M |
| 3.12 | **Scrobbling** | Last.fm / ListenBrainz from the same recognition feed (history already exists). | S–M |
| 3.13 | **Subtitles for any video** | The same timed-text engine could show `.srt` for videos playing in IINA or VLC. | M |
| 3.14 | **History window** | Recent songs with lyrics, search, and "open lyrics". The data is already stored (last 200). | S |

### App

| | Feature | Notes | Size |
|---|---|---|---|
| 3.15 | **Customisable shortcuts** | Record your own key combos in Settings → Shortcuts (today: fixed ⌃⌥⌘ set). | S–M |
| 3.16 | **Official ShazamKit (optional)** | Only if you ever join the Apple Developer Program ($99/yr): drop in behind the existing `Recognizer` protocol as a fallback if the free endpoint breaks. | S |
| 3.17 | ~~**Auto-update**~~ | Done: Sparkle (Mac) and Velopack (Windows) from GitHub releases (README → Updates). | M |
| 3.18 | **Blur in preview renders** | `--render-preview` can't draw the blur background (ImageRenderer limitation). Render the blur variant via an off-screen window snapshot instead. | S |

## 4. More ideas (2026-11-17)

Brainstormed, not yet sized or decided. Numbered separately so section 3 keeps its numbers.

### Lyrics experience

| | Idea | Notes |
|---|---|---|
| 4.1 | **Moving artwork background** | The lyrics window already has an Artwork background (static, dimmed). Let it drift slowly (blurred colour blobs from the artwork, like Apple Music), optionally also behind the floating panel. Respect Reduce Motion. |
| 4.2 | **Sing-along mode** | Show the next line faintly ~0.5 s early (lead-in), and a ●●● countdown during long instrumental gaps. |
| 4.3 | **Automatic bilingual view** | When lyrics mix two languages or LRCLIB has a translated version, show the lines in pairs. |
| 4.4 | **Plain lyrics → rough sync** | When LRCLIB only has plain lyrics, spread the lines over the song's length as a guess, then refine with the existing click-to-sync editor. |

### Recognition

| | Idea | Notes |
|---|---|---|
| 4.5 | **"What song is this?"** | One click in the menu: title, artist, links (Shazam / YouTube / Spotify), copy to clipboard. Handy for songs in videos or, with the microphone, in a café. |
| 4.6 | **Songs in videos and films** | Recognise background music in Netflix / YouTube and save it to history tagged "from a video", without opening lyrics. |
| 4.7 | **Playlist from history** | Export history to a Spotify or YouTube Music playlist (e.g. "heard this week"). |

### Habits and stats

| | Idea | Notes |
|---|---|---|
| 4.8 | **Listening stats** | A small "Wrapped": top artists, hours listened, most repeated songs. The history store already has the data (may need more than the last 200). |
| 4.9 | **Favourite lines** | Mark a lyric line as a favourite, collect them in one place; feeds Share as image (3.10). |

### macOS integration

| | Idea | Notes |
|---|---|---|
| 4.10 | **Desktop / Notification Center widget** | Current line or last song. Needs a WidgetKit extension (check whether that works without a paid developer account). |
| 4.11 | **Shortcuts / App Intents** | "What song is this?", "Pause Listening", "Open lyrics window", so it can be automated. |
| 4.12 | **Lyrics screensaver** | The lyrics window as a screensaver while the Mac is idle and music plays. |
| 4.13 | **Pause with Focus** | Pause Listening automatically when a chosen Focus (Work, Meeting) is on. Complements 1.4. |

### Creators and learning

| | Idea | Notes |
|---|---|---|
| 4.14 | **Lyric video export** | Render a clip of the song with animated lyrics as a 9:16 MP4 for stories / reels (audio only from the user's own capture; mind copyright). |
| 4.15 | **Tap a word** | In a language-learning mode, tap a word for its meaning and reading (macOS dictionary), save it to a vocabulary list. Extends 3.11. |

### Robustness

| | Idea | Notes |
|---|---|---|
| 4.16 | **When Shazam breaks** | Track the error rate; if the free endpoint changes, say so clearly in the menu, and consider a fallback such as AcoustID / Chromaprint (free, open). |
| 4.17 | **Offline mode** | Pre-cache lyrics for the songs in history. |
| 4.18 | **Sync settings Mac ↔ Windows** | Per-song offsets and picked lyric versions shared through iCloud Drive or a chosen folder (both apps use the same JSON stores). |
