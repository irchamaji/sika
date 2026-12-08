# Sika for Windows: feasibility and plan

**Question:** can every Sika feature (same UI, UX, gestures, same third parties) run on Windows, natively?
**Short answer:** yes for the engine and almost all of the UI. Two things can't be the same: **lyrics in the menu bar** (Windows has no text in the tray) and **"on all Spaces"** (no supported API for "show on all virtual desktops"). Both are accepted as limits (§7). Japanese and Chinese pronunciation work, but give slightly different readings from the Mac.

Status (2026-11-14): **W1–W4 written** in [windows/](../windows/README.md); **W0 done on the Windows PC** except the Japanese analyzer (needs the Japanese language feature) and an update from a later build. See §8. Sizes as in [roadmap.md](roadmap.md): **S** = an hour or two, **M** = a session, **L** = several sessions.

## 1. What carries over unchanged

| Part | Why it's portable |
|---|---|
| **Shazam** (unofficial `amp.shazam.com` endpoint) | Plain HTTPS + JSON. The fingerprint is our own code (FFT + peak picking), not an Apple API. Same request, same risk as on the Mac. |
| **LRCLIB** | Plain HTTPS. No key. |
| **Engine logic** | `NowPlayingEngine`, `RecognitionScheduler`, `TrackSwitcher`, `PlaybackClock`, `PanelContent`, `MenuBarText`, `LRCParser`, ranking, stores, lyrics chain, Korean romanization: pure logic, no Apple API. |
| **Gestures** | Sika uses drag to move, drag edges/corner to resize, hover for controls, click a line to sync, click-through. All exist on Windows (resizing a borderless window is *easier*: `WM_NCHITTEST`). No trackpad-only gestures are used. |

Apple-only APIs in `SikaCore` today: Core Audio tap + `AVAudioConverter` (Audio), `Accelerate` vDSP FFT (signature), `CFStringTokenizer` / `CFStringTransform` (Romanizer), `AVCaptureDevice`-style permission check (AudioCapturePermission). Everything else is Foundation.

## 2. Feature map: macOS → Windows

| Sika feature | macOS today | Windows native equivalent | Same? | Size |
|---|---|---|---|---|
| Hear what the PC plays | Core Audio process tap (14.2+) | **WASAPI loopback** on the default output device (every Windows since Vista). Process loopback (Win10 2004+) for the test `--pid` mode | ✅ | M |
| Permission | "System Audio Recording" prompt + onboarding | **None needed**: loopback has no consent prompt. The onboarding becomes "no output device / device in exclusive mode" diagnostics | ✅ simpler | S |
| 16 kHz mono conversion | `AVAudioConverter` | Media Foundation resampler, or a small library resampler (e.g. NAudio's WDL resampler) | ✅ | S |
| Shazam fingerprint FFT | `vDSP` | Own radix-2 FFT (2048 points) or `MathNet.Numerics`. Must produce **byte-identical** signatures to the Swift golden test | ✅ | S |
| Shazam + LRCLIB requests | `URLSession` | `HttpClient` | ✅ | S |
| Pronunciation, Japanese | `CFStringTokenizer` (ja) Latin transcription | **`Windows.Globalization.JapanesePhoneticAnalyzer`** (WinRT, built in): word breaks + hiragana readings. We add kana → Hepburn romaji and the same particle rules (は→wa, small っ). Readings come from Microsoft's dictionary, so some differ from Apple's | ≈ | M |
| Pronunciation, Chinese | `CFStringTransform` Mandarin→Latin | Windows ships ICU (`icu.dll`, C API, Win10 1903+), but whether its data includes the `Han-Latin` transliterator is **unverified**. Fallback: a bundled pinyin dictionary (CC-CEDICT data, or a pinyin NuGet package) | ≈ | S–M |
| Pronunciation, Korean | Own code | Same code, ported | ✅ | S |
| Other scripts (Cyrillic, Thai…) | `CFStringTransform` Any→Latin | `icu.dll` `Any-Latin` if available (same spike as Chinese), else skip | ≈ | S |
| **Lyrics in the menu bar** | `NSStatusItem` text | **Not possible.** A tray icon is an icon only; text appears only as a hover tooltip. Win11 removed taskbar "deskbands", and embedding in the taskbar (TrafficMonitor-style) is an unsupported hack that breaks. See §3.1 | ❌ | M |
| Animated icon while identifying | Pulsing SF Symbol | Tray icon frames via `Shell_NotifyIcon` `NIM_MODIFY` | ✅ | S |
| Menu (song, line, timing ±, toggles, Recent Songs, Troubleshooting, live audio level) | `NSMenu` | Tray context menu (WPF `ContextMenu` updates live while open; a plain Win32 menu doesn't) | ✅ | M |
| Floating lyrics panel | Non-activating `NSPanel`, `.floating` | Borderless window, `WS_EX_TOPMOST \| WS_EX_NOACTIVATE \| WS_EX_TOOLWINDOW` (no taskbar button, no Alt-Tab, never steals focus) | ✅ | L |
| Over full-screen apps | `.fullScreenAuxiliary` | Works over browsers, video players and borderless-windowed games. **Not** over exclusive full-screen DirectX games | ≈ | — |
| On all Spaces | `.canJoinAllSpaces` | **No documented API** to pin a window to all virtual desktops. Win10 had a manual "Show this window on all desktops"; the programmatic way is an undocumented COM interface that changes between Windows builds. Test what a topmost tool window does first | ❌/≈ | S–M |
| Click-through | `ignoresMouseEvents` | `WS_EX_LAYERED \| WS_EX_TRANSPARENT` | ✅ | S |
| Drag / resize / hover controls / remembered position | Custom `PanelResizeView`, tracking areas | `WM_NCHITTEST` edges, mouse enter/leave. Save position per monitor; handle per-monitor DPI | ✅ | M |
| Blur background | `NSVisualEffectView` | Accent-policy blur (`SetWindowCompositionAttribute`, undocumented but widely used), clipped to rounded corners. Windows 11's documented Acrylic backdrop (`DWMWA_SYSTEMBACKDROP_TYPE`) can't be used: it turns into a flat colour whenever the window is inactive, and the panel never activates. The opacity slider sets the tint over the blur | ≈ | M |
| Solid background + opacity | SwiftUI colour | Per-pixel alpha (layered window) | ✅ | S |
| Karaoke scroll (lines slide up and grow, pronunciation fades in) | SwiftUI animations with stable ids | WPF storyboards / composition animations, same `PanelContent` ids | ✅ | M |
| Fonts: rounded / default / serif / mono | SF Pro Rounded, SF Pro, New York, SF Mono | Segoe UI Variable, Cambria/Georgia, Cascadia Mono. **No built-in rounded font**: bundle one (e.g. an OFL font such as Nunito). CJK fallback: Yu Gothic UI, Malgun Gothic, Microsoft YaHei UI | ≈ | S |
| Settings window (General, Lyrics Panel with live preview, About; no Shortcuts tab) | SwiftUI | Windows 11 Fluent styling (WPF Fluent theme in .NET 9, or WinUI 3) | ✅ (Windows look) | M |
| Lyrics window (timestamps, highlight, auto-scroll, click to sync, offset slider, Choose Other Lyrics with search) | SwiftUI | List view + slider + search box | ✅ | M |
| Global hotkeys ⌃⌥⌘ L/R/]/[/P | Carbon `RegisterEventHotKey` | **Left out on Windows** (decided 2026-11-13). Every action stays reachable from the tray menu and the panel's hover controls. Normal window keys (Esc, Tab, Enter) still work | — | — |
| Open at login | `SMAppService` | `HKCU\…\Run` registry value (or `StartupTask` if packaged as MSIX) | ✅ | S |
| Stores, local `.lrc` folder, log | `~/Library/Application Support/sika`, `~/Library/Logs/sika` | `%APPDATA%\Sika`, `%LOCALAPPDATA%\Sika\Logs`; "Open folder" → Explorer | ✅ | S |
| Copy Diagnostics | Pasteboard | Clipboard | ✅ | S |
| `--render-preview` | `ImageRenderer` | `RenderTargetBitmap` (same blur limitation) | ✅ | S |
| Signing | Self-signed cert so the audio permission survives rebuilds | Not needed for permissions. Unsigned `.exe` triggers SmartScreen ("Run anyway") — fine for personal use; for sharing: Azure Trusted Signing (paid) or SignPath (free for open source) | ✅ | S |
| Install / versioning | `install.sh`, `bump-build.sh`, `tag-release.sh` | Same `version.env` + CHANGELOG; scripts in PowerShell; installer + updates with **Velopack** | ✅ | M |

### Roadmap items ([roadmap.md](roadmap.md))

| Item | Windows |
|---|---|
| 3.1 Notch mode | No notch. Closest: a compact "island" at the top centre of the screen. |
| 3.2 Word-by-word, 3.3 marquee, 3.4 full-screen view, 3.5 more lyric sources, 3.8–3.14 | Portable (HTTP + UI work). The marquee only applies to a taskbar-strip mode (§3.1). |
| 3.6 Translation | Apple's on-device Translation has **no general Windows equivalent** built in. Options: an online service, or a bundled offline model. |
| 3.15 Custom shortcuts | Not on Windows (no hotkeys there). |
| 3.16 Official ShazamKit | **Not available on Windows** (Apple platforms + Android only). The unofficial endpoint stays the only recognizer. |
| 3.17 Auto-update | Velopack instead of Sparkle. |

## 3. The real challenges

### 3.1 No lyrics in the "menu bar"
The menu-bar line is Sika's main glanceable surface on the Mac. On Windows the tray shows icons only. Options, best first:
1. **Floating panel with a "taskbar strip" preset**: one line, docked just above the taskbar (or overlapping its empty area), click-through. Uses the same panel code; no hacks.
2. **Tray tooltip** with the current line (hover only), plus the tray menu showing song + line + pronunciation, as on the Mac.
3. ~~Embed in the taskbar~~: deskbands are gone on Windows 11 and tools that inject into the taskbar (TrafficMonitor, DU Meter) break across updates. Not recommended.

### 3.2 Two code bases
There is no SwiftUI on Windows, and Swift-on-Windows UI (WinRT bindings) is too immature for this. So the app is written again; the risk is the two engines drifting apart. Mitigation:
- Move test data into a shared `fixtures/` folder that **both** test suites read: an audio clip + expected signature bytes, saved Shazam responses, LRC files, panel-content cases, romanizer cases (with per-platform expectations for Japanese, where the dictionaries differ).
- The Swift tests stay the behaviour spec; the C# port must pass the same fixtures.

### 3.3 WASAPI loopback quirks
- **No packets while nothing plays**: the stream just stops delivering data. Treat a gap as silence by time, or the silence gate and pause detection break.
- **Muted output is driver-dependent**: on some hardware loopback still delivers audio when muted, on others silence. Read the endpoint mute state (`IAudioEndpointVolume`) and show it in Troubleshooting, like the Mac's muted-volume check.
- **Default device changes** (headphones, Bluetooth, HDMI): re-open the stream on `IMMNotificationClient` events.
- **Exclusive-mode apps** (some audiophile players, ASIO) bypass the mixer, so loopback hears nothing. Document it.

### 3.4 Windowing details that need a spike
- WinUI 3 doesn't support a transparent, click-through window as a first-class feature; it works through Win32 calls on its window and needs testing. WPF does layered transparency natively. This decides the UI framework (§4).
- "On all virtual desktops" (§2) and "over full-screen" behaviour must be tested on real Windows 11.

### 3.5 Pronunciation differences
Japanese readings will differ in places (different dictionary). `JapanesePhoneticAnalyzer` may return nothing for long inputs (one report says ≥ 100 characters): split lines before analysing. Chinese depends on whether Windows' ICU includes `Han-Latin`; if not, bundle pinyin data.

### 3.6 Developing on two machines
Code was first written on the Mac (the C# engine and its tests run there too, and the WPF app compiles there). Running and testing on Windows happens in a **Claude Code session on the Windows PC itself**, with the repo pulled from GitHub (decided 2026-11-13). That session sees the real desktop, so it can build, run tests, launch the app and take screenshots directly; no SSH or scheduled tasks needed. Build for x64 (the PC); ARM64 only if ever needed.

## 4. Recommended stack

| Decision | Choice | Why |
|---|---|---|
| Language | **C# / .NET 10** (LTS) | First-class access to WASAPI, WinRT (`JapanesePhoneticAnalyzer`), DWM and Win32 interop (CsWin32). Fast to write, good tests. |
| UI | **WPF with the .NET 9 Fluent (Windows 11) theme** — confirm in W0 | Mature layered transparency, click-through and animations for the panel; Windows 11 look for settings and the lyrics window. Alternative: WinUI 3 (+ WinUIEx) if the spike shows WPF looks wrong, at the cost of harder panel transparency. |
| Audio | WASAPI via NAudio (or CsWin32 directly) | Loopback, device notifications, endpoint mute state. |
| Tray | H.NotifyIcon (or a small Win32 wrapper) | Icon animation, context menu, tooltip. |
| Packaging | Velopack | Installer, per-user install, updates; replaces `install.sh` + future Sparkle. |
| Minimum OS | Windows 10 21H2+, best on Windows 11 22H2+ | Acrylic backdrop and modern Fluent look need Win11. |
| Repo | Same repo: `windows/` (C# solution) + shared `fixtures/` | One CHANGELOG/roadmap, shared test data. |

Rejected: Swift on Windows (engine reuse, but no usable UI layer, `Accelerate`/`AVFoundation`/`CFStringTokenizer` gone anyway), Electron/Tauri (not native; a transparent, click-through, non-activating overlay is harder, and memory use is high for an always-on app).

## 5. Milestones

| | Milestone | Done when | Size |
|---|---|---|---|
| **W0** | **Spike** on Windows 11: WASAPI loopback → 16 kHz mono → C# signature byte-equal to the Swift golden → live Shazam match. Prototype panel: topmost, no-activate, click-through, acrylic, resize. Check `JapanesePhoneticAnalyzer` and `icu.dll` `Han-Latin`. Test virtual desktops + full-screen. | A song playing in a browser is identified, and the panel prototype answers WPF vs WinUI 3 | M |
| **W1** | **Core port** (`Sika.Core`): audio source + ring + silence gate, signature, recognizer, scheduler, switcher, engine, clock, LRC, LRCLIB, ranking, stores, lyrics chain, romanizer. Shared `fixtures/`; port the 83 tests. Debug CLI (`sika-cli recognize`). | Tests pass on Windows CI; CLI recognises a file | L |
| **W2** | **Tray app + floating panel**: tray icon/animation/menu/tooltip, panel with karaoke scroll, pronunciation, hover controls, drag/resize, click-through, hide on pause, taskbar-strip preset. | A full listening day without the Mac | L |
| **W3** | **Windows**: Settings (all four tabs, live preview), Lyrics window (click to sync, offset editor, Choose Other Lyrics + search), Copy Diagnostics, log rotation, open at login. | Feature parity with Sika 0.3.x | M–L |
| **W4** | **Ship**: Velopack installer, PowerShell `bump-build`/`tag-release`, version from `version.env`, signing decision, x64 + ARM64. | Installable `.exe`, updates work | M |

Rough total: about 6–9 sessions to parity with the current Mac app (0.3.x).

## 6. How we test during development

Most testing is automatic; looking at the screen is the last layer, not the main one.

| Layer | What it covers | Where it runs | Who looks |
|---|---|---|---|
| **1. Unit tests** (`dotnet test`) | Signature bytes vs the Swift golden, Shazam/LRCLIB parsing, LRC, ranking, clock, scheduler, two-match rule, stores, lyrics chain, Korean romanization, `PanelContent`, `MenuBarText`. The engine runs with a fake audio source, fake clock and fake recognizer, exactly like the Swift engine tests. | `Sika.Core` targets plain `net10.0` (no Windows APIs), so it runs on the Mac too | nobody |
| **2. Windows-only tests** | Japanese/Chinese pronunciation (WinRT / `icu.dll`), settings paths, registry login item | The Windows PC | nobody |
| **3. Audio integration test** | Sika plays a known clip through the default output and captures it with loopback at the same time, then asserts: audio level > silence, Shazam returns the expected song, the offset is close. Also: stop playback → silence detected → pause. Same idea as the Mac's `--pid` muted test mode. | The Windows PC | nobody |
| **4. Render snapshots** | `--render-preview` renders the panel, lyrics window and settings to PNGs (each font style, alignment, colours, pronunciation, long lines, CJK). Claude opens the PNGs and checks them. | The Windows PC | Claude, on change |
| **5. Live screenshots** | A debug flag (`--screenshot <dir>`) makes the running app capture its panel and the screen around it after scripted steps (song recognised, click-through on, two lines, long line). Shows real blur, real position, real DPI. | The Windows PC | Claude |
| **6. Hands-on checks** | What only a person at the PC feels: topmost over full-screen video, no focus stealing, drag/resize, hover controls, animation smoothness, tray menu, DPI 100/150 % and two monitors, headphones plugged in mid-song. A short checklist per milestone. | Windows PC | you (≈ 10 min per milestone) + the final real-use day |

Dev loop:
- **Once (on the PC):** install Git, the .NET 10 SDK and the Claude desktop app; clone the repo from GitHub; open a Claude Code session in it. Steps: [windows/README.md](../windows/README.md#on-the-windows-pc).
- **Every change:** commit and push from whichever machine made it; `git pull` on the other. On the PC, Claude runs `dotnet test windows/Sika.Windows.slnx`, launches `Sika.exe` (`--demo`, `--screenshot`, `--render-preview`) and reads the screenshots itself.
- **Mac only:** the engine tests and a compile check of the WPF app still work there (`EnableWindowsTargeting`, confirmed), so small engine changes don't need the PC.
- `windows/scripts/pc.sh` (driving the PC from the Mac over SSH) stays as an option but isn't the main route.

## 7. Decisions

Settled (2026-11-13):
- **No menu-bar lyrics and no "all virtual desktops"** on Windows: accepted. Tray icon + menu + tooltip, and the floating panel, are enough.
- **Separate code base in C#** (§4). The C# tests mirror the Swift tests case for case and share the signature golden hash (a shared `fixtures/` folder turned out unnecessary).
  C#-only tests (Windows-only features, no Swift twin): `MediaControlsSongChangeReidentifiesAndSwitchesOnOneMatch`, `QuietPassageKeepsTheClockRunningWhileTheSameItemPlays` (the media-controls hint). The resync rule (`OneOffMatchAtAnotherPartOfTheSongDoesNotMoveTheLyrics`, `JumpHeardTwiceInARowMovesTheLyrics`) is in both since build 5.
- **No global hotkeys** on Windows (no Shortcuts tab either).
- **A separate Windows PC** for running and testing, with **Claude Code running on that PC** and the repo pulled from GitHub (§3.6, §6). Not SSH from the Mac.
- **Windows 11 only** (22H2+); no Windows 10 support.
- **Build all of W0–W4 at once** (2026-11-13).
- **Windows media controls as a hint** (2026-11-14, Windows only for now): `WinMediaSessions` (`Sika.Windows`) polls `GlobalSystemMediaTransportControlsSessionManager` once a second and gives the engine a `MediaHint` (app, title, artist, playing). Shazam still decides the song. The engine uses it for two things: (1) when the playing item changes, it listens `HintListenSeconds` (5 s) to the new audio only, re-identifies at once and accepts the new song on one match; (2) when the sound goes quiet but the item the song was matched on still plays, the clock keeps running (a soft intro or bridge is not a pause). Not used for pause detection (the 1.5 s silence gate is already back-dated to the start of the silence) or for lyrics lookup (YouTube titles and channel names are not song metadata). Setting: General → "Use Windows media controls…" (on). Live check: YouTube Next → new song identified 7 s later.

Open:
1. **Menu-bar replacement extras**: also add the taskbar-strip preset of the panel, or not? (Not built.)
2. ~~Windows "now playing" API as a hint~~: **done** (2026-11-14), see below.

## 8. Build status (2026-11-13)

Everything is in [windows/](../windows/README.md). Built and checked **on the Mac only**:

| | What | Checked how |
|---|---|---|
| W1 | Engine port (`Sika.Core`): resampler, ring, signature, Shazam, scheduler, switcher, engine, LRC/LRCLIB/local/cache, stores, romanizer | 121 tests pass on macOS. The signature is **byte-identical** to the Swift one (same golden SHA-256). A real song (Viva la Vida, WAV) matched on Shazam through the C# CLI; LRCLIB lookups work. ICU on macOS gives the same pinyin and Cyrillic as the Mac app |
| W2 | Tray icon + menu + tooltip, animated icon, floating panel (topmost, no focus, no taskbar button, click-through, drag, edge resize, hover controls, blur, karaoke scroll, fades) | Compiles; **never run** |
| W3 | Settings (General, Lyrics Panel with live preview, About with output device, diagnostics, updates), Lyrics window (click to sync, offset editor, follow), Choose Other Lyrics | Compiles; **never run** |
| W4 | `publish.sh` builds `Sika-win-Setup.exe` (self-contained, Velopack) on the Mac; version from `version.env` as `X.Y.Z-build.N`; open at login; updates from a folder | Installer builds; **never installed** |
| W0 | `Sika.Windows.Tests`, debug switches (`--demo`, `--screenshot`, `--render-preview`), `sika-cli loopback-test` | Written; **needs the PC** |

What W0 must confirm on the PC (in this order):
1. `dotnet test windows/Sika.Windows.slnx`: all tests pass on Windows; Windows ICU has Han-Latin; the Japanese analyzer's readings (the Mac expectations may need Windows-specific ones where Microsoft's dictionary differs).
2. `sika-cli loopback-test` hears a played tone; `Sika.exe --demo --show settings,lyrics --screenshot <dir>`: the panel, Settings and Lyrics windows look right in the screenshots; `--render-preview <dir>`.
3. With real music: `--screenshot … --after 30` and a listening session; then the hands-on checklist (§6 layer 6): blur behind the panel, click-through, drag/resize, hover buttons, over full-screen video, DPI 150 %, headphones plugged in mid-song, tray menu.
4. Build and install the installer on the PC (`windows/scripts/publish.ps1`), open at login, an update from a later build.

W0 results so far (2026-11-13, Windows 11 Pro 26200, PC display languages id / en-US, Realtek output):
- Step 1: `Sika.Core.Tests` 121/121 pass on Windows. `icu.dll` has Han-Latin, Any-Latin and Fullwidth-Halfwidth; pinyin and Cyrillic match the Mac. **The Japanese analyzer fails**: `JapanesePhoneticAnalyzer` is registered (`System32\InputMethod\JPN\Windows.Globalization.JapanesePhoneme.dll`), but activation throws `CLASS_E_CLASSNOTAVAILABLE` (0x80040111), because the Japanese IME dictionaries (`System32\IME\IMEJP\DICTS`) are only installed with the Japanese language feature. Without it the romanizer falls back to ICU, which reads kanji as **Mandarin** (夜に駆ける → "yèni qūkeru").
- Step 2: `loopback-test` OK (996 Hz, −15 dBFS, even with the output muted). Panel, Settings and Lyrics windows look right in the demo screenshots (blur, rounded corners, Fluent theme). Fixed: the tray icon threw on every frame (H.NotifyIcon's `IconSource` can't take a `RenderTargetBitmap` and disposes the previous `Icon`), so icons are now built as `System.Drawing.Icon` from cached ICO bytes; `--render-preview` "hover" showed no controls (the fade hadn't run).
- Step 3: a song playing on YouTube in Chrome (Bertaut, Nadin Amizah) was identified about 5 s after start, LRCLIB gave 41 synced lines, and the panel line matched the line shown in the video. Hands-on checklist (2026-11-14): click-through, drag/resize, hover buttons and the rest work.
- Step 4: `publish.ps1` failed to parse in Windows PowerShell 5.1 (UTF-8 without BOM is read as ANSI, and the `→` bytes contain a quote character), so the script is now ASCII-only. With `-SkipTests` (the Japanese tests still fail) it builds `Sika-win-Setup.exe` 0.3.1-build.4. Installed on the PC (2026-11-14) and works. Update from a later build **done 2026-11-15**: `publish.ps1 -SkipTests` on the PC built 0.7.0-build.9 (with a delta from build 4, and the Windows work of 2026-11-15 on top of the Mac's build 9: no bump, see the handoff); the installed 0.3.1 updated itself through Settings → About → Updates (folder `windows\dist\Releases`) and restarted as 0.7.0 (9). The new tray menu, Pause Listening and Pear Desktop work in the installed app. The old app dropped the unknown `listenMode` from settings.json when it saved, so Listen To was back to PC Audio after the update.
- Japanese language feature: installing it from Settings was very slow on this PC; skipped for now.
- Listen to the microphone (added 2026-11-14, `WasapiMicrophoneSource`, and `FallbackAudioSource` for "the PC, else the microphone"): compiles and the engine tests pass on the Mac; **not yet run on the PC**. Check there: `sika-cli listen --mic --seconds 60` with a song playing from a phone, then `--both` (pause the PC → the phone's song after ~3 s; play on the PC → back at once); tray → Listen To switches source live; with Settings → Privacy & security → Microphone → "Let desktop apps access your microphone" off, the panel says "Sika can’t hear the microphone" and its button opens that page; changing the default recording device mid-song re-opens capture.

- Pear Desktop (Mac 2026-11-14, **Windows 2026-11-15**): ported to `Sika.Core/Player` (`IPlayerLink`, `TickLock`, `PearEvent`/`PearDesktopModel`, `PearDesktopLink` on `HttpClient` + `ClientWebSocket`), the engine's `FollowPlayer` (the media-controls hint is ignored while Pear leads), LRCLIB scoring by length, Listen To → "YouTube Music App (Pear Desktop), Then PC Audio", Settings text, tray warnings, diagnostics, `sika-cli listen --pear`; and the shorter tray menu. `PlayerTests.cs` mirrors `PlayerTests.swift` (same numbers, incl. `measuredLag`); 151/151 core tests pass on Windows. Run live against Pear Desktop (YouTube Music.exe, API Server on): the Allow dialog ("Click Allow" after 1 s), the saved token reused on the next run, seek / pause / play / next (driven through Pear's REST API) followed within ~150 ms, Pear killed → "is gone; recognising audio again" and Shazam took over; the tray app followed Pear with the right panel line. Differences from the Mac: see [handoff-2026-11-15-windows.md](handoff-2026-11-15-windows.md).
- Bogus LRCLIB lengths (2026-11-14, `Lyrics.TrustedDuration`, mirrors the Mac): engine tests pass on the Mac. **Pause Listening ported 2026-11-15** (tray item above Listen To, `StopEngine`, "Resume Listening", `TrayIcons.NoteSlash`, "Listening paused" / "Nothing is captured or sent to Shazam", diagnostics "paused by the user"); the icon checked in `--render-preview` (which now also writes `tray-*.png`); Pause and Resume clicked through in the tray on the PC and work.
- Microphone (2026-11-15 on the PC, Acer TravelMate P414, Intel Smart Sound mic array): at first a hardware mute gave digital silence; once on, the default (processed) stream never matched a song from a phone: `sika-cli record --mic` showed gaps of digital silence mid-song and −20…−40 dB above 4 kHz (voice processing). Fixed with a raw stream (`RawCapture`, `IAudioClient2::SetClientProperties` with `AUDCLNT_STREAMOPTIONS_RAW` when `RawProcessingSupported`): Viva la Vida matched ~10 s after start, synced lyrics followed. `--both`: PC → microphone 3 s after Pear Desktop paused, back to the PC at once when it played again.
- Pronunciation layout (0.6.0+8): `--render-preview` on the PC shows the pronunciation large with the script small above it, the next line likewise. Japanese still reads as Mandarin here because the Japanese language feature isn't installed (see Step 1).
- **Ported 2026-12-08 (on a Windows 10 PC, Acer, 1600×900):** the Mac's 0.8.0–0.9.10 lyrics window (`Sika.App/Stage`: `LyricsStageWindow`, `StageLyricsView`, `StageAppearanceForm`; tray → Show Lyrics Window, Settings → Lyrics Window), Find Another Version… (`LyricsVersionsView` / `LyricsVersionsWindow`, replaces Choose Other Lyrics), per-song prefs and the picked lyrics under the song key (`TrackPrefsStore.SongKey` / `PrefsFor` / `Update(track)`, `LyricsCache.PutChoice` / `Choice` / `RemoveChoice`), and `LyricsLeadIn`. Tests mirror the Swift ones (`TrackPrefsCarryOverToTheSameSongUnderAnotherId`, `ChosenLyricsWinUnderAnyIdUntilReload`, `LyricsLeadInTests`); 157/157 core tests pass. Checked with `--render-preview` (`stage-*.png`) and demo screenshots (`--show stage, stage-full-screen, stage-appearance, stage-versions, settings-stage`): window, full screen over the taskbar, Aa and versions popups (dark Fluent), Settings tab. Differences from the Mac: full screen also on F11; Ctrl+W instead of ⌘W; no saturation boost of the blurred artwork in WPF's effect (done on the pixels instead); spring animations approximated with cubic-bezier curves. **Still to check by hand:** keyboard (F / F11 / Esc / Ctrl+W), Alt+F4 turning the toggle off, popups with real clicks, artwork backgrounds with real songs, Windows 11.

Known risks to watch in W0: the accent-policy blur (undocumented API) with rounded corners; WPF's Fluent theme (experimental) look; `JapanesePhoneticAnalyzer` long-input limit; muted output behaviour per driver.

- **To verify on the PC (updates from GitHub, 2026-12-08):** written and compiled on the Mac, never run. Install a build with this change, publish a newer release, then check: the notification and the "Update to Sika …" tray item appear about 15 s after start; Tray → Check for Updates… asks before installing and restarts into the new version; Settings → About → Updates with an empty source says "Sika is up to date" on the newest build. An update source saved by an older build (a local folder) still wins over GitHub until it is cleared.
