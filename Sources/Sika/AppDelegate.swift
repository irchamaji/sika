import AppKit
import SikaCore

/// Menu-bar shell: the current lyric line in the menu bar, plus a menu with per-song controls.
/// The floating panel, settings window and hotkeys come in M2.
final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuDelegate {
    private var statusItem: NSStatusItem!
    private var engine: NowPlayingEngine?
    private let paths = AppPaths()

    private let songItem = NSMenuItem(title: "Not listening", action: nil, keyEquivalent: "")
    private let lineItem = NSMenuItem(title: "", action: nil, keyEquivalent: "")
    private let pronunciationLineItem = NSMenuItem(title: "", action: nil, keyEquivalent: "")
    private var pronunciationToggle: NSMenuItem!

    /// Show Japanese/Chinese/Korean/etc. lyrics as Latin-letter pronunciation in the menu bar.
    private var showPronunciation: Bool {
        get { UserDefaults.standard.object(forKey: "showPronunciation") as? Bool ?? true }
        set { UserDefaults.standard.set(newValue, forKey: "showPronunciation") }
    }
    private let statusInfoItem = NSMenuItem(title: "", action: nil, keyEquivalent: "")
    private let levelItem = NSMenuItem(title: "", action: nil, keyEquivalent: "")
    private let offsetItem = NSMenuItem(title: "", action: nil, keyEquivalent: "")
    private var earlierItem: NSMenuItem!
    private var laterItem: NSMenuItem!
    private var resetOffsetItem: NSMenuItem!
    private var instrumentalItem: NSMenuItem!
    private var reloadItem: NSMenuItem!
    private let historyMenu = NSMenu()

    /// Max characters of lyric shown in the menu bar.
    private let menuBarChars = 48

    func applicationDidFinishLaunching(_ notification: Notification) {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        statusItem.button?.image = NSImage(systemSymbolName: "music.note", accessibilityDescription: "sika")
        statusItem.button?.imagePosition = .imageLeading
        buildMenu()
        startEngine()
    }

    // MARK: Menu

    private func item(_ title: String, _ action: Selector, _ key: String = "", mods: NSEvent.ModifierFlags = .command) -> NSMenuItem {
        let i = NSMenuItem(title: title, action: action, keyEquivalent: key)
        i.keyEquivalentModifierMask = mods
        i.target = self
        return i
    }

    private func buildMenu() {
        let menu = NSMenu()
        menu.delegate = self
        menu.autoenablesItems = false
        for i in [songItem, lineItem, pronunciationLineItem, statusInfoItem, levelItem] { i.isEnabled = false; menu.addItem(i) }
        menu.addItem(.separator())

        menu.addItem(item("Re-identify Now", #selector(reidentify), "r"))
        menu.addItem(.separator())

        offsetItem.isEnabled = false
        menu.addItem(offsetItem)
        earlierItem = item("Lyrics Earlier (+0.25 s)", #selector(lyricsEarlier), "]")
        laterItem = item("Lyrics Later (−0.25 s)", #selector(lyricsLater), "[")
        resetOffsetItem = item("Reset Timing", #selector(resetOffset), "0")
        instrumentalItem = item("Instrumental (No Lyrics)", #selector(toggleInstrumental))
        reloadItem = item("Reload Lyrics", #selector(reloadLyrics))
        [earlierItem, laterItem, resetOffsetItem, instrumentalItem, reloadItem].forEach { menu.addItem($0) }
        menu.addItem(.separator())

        pronunciationToggle = item("Show Pronunciation (Japanese, Korean, Chinese…)", #selector(togglePronunciation), "p")
        pronunciationToggle.state = showPronunciation ? .on : .off
        menu.addItem(pronunciationToggle)
        menu.addItem(.separator())

        let historyItem = NSMenuItem(title: "Recent Songs", action: nil, keyEquivalent: "")
        historyItem.submenu = historyMenu
        menu.addItem(historyItem)
        menu.addItem(item("Open Lyrics Folder", #selector(openLyricsFolder)))
        menu.addItem(item("Open Log", #selector(openLog), "l"))
        menu.addItem(.separator())
        menu.addItem(item("Quit sika", #selector(quit), "q"))
        statusItem.menu = menu
        render(NowPlaying())
    }

    /// Refresh the live bits (level, history) every time the menu opens.
    func menuNeedsUpdate(_ menu: NSMenu) {
        guard menu === statusItem.menu, let engine else { return }
        let s = engine.snapshot
        levelItem.title = String(format: "Audio level: %.0f dB%@", s.levelDB, s.levelDB <= -119 ? " (no signal)" : "")
        if let t = s.track, s.status != .idle {
            let pos = s.position
            songItem.title = "\(t.title) — \(t.artist)  ·  \(Int(pos) / 60):\(String(format: "%02d", Int(pos) % 60))"
        }

        historyMenu.removeAllItems()
        let entries = engine.history?.all.prefix(15) ?? []
        if entries.isEmpty {
            let none = NSMenuItem(title: "Nothing yet", action: nil, keyEquivalent: "")
            none.isEnabled = false
            historyMenu.addItem(none)
        }
        let f = DateFormatter()
        f.dateStyle = .none; f.timeStyle = .short
        for e in entries {
            let i = NSMenuItem(title: "\(f.string(from: e.date))  \(e.track.title) — \(e.track.artist)", action: nil, keyEquivalent: "")
            i.isEnabled = false
            historyMenu.addItem(i)
        }
    }

    // MARK: Engine

    private func startEngine() {
        guard #available(macOS 14.2, *) else {
            songItem.title = "sika needs macOS 14.2 or later"
            return
        }
        // Debug: `--pid <PID>` taps only that process (muted), for automated tests.
        let args = ProcessInfo.processInfo.arguments
        let pid = args.firstIndex(of: "--pid").flatMap { args.indices.contains($0 + 1) ? pid_t(args[$0 + 1]) : nil }

        let engine = NowPlayingEngine.standard(paths: paths, source: SystemAudioTap(onlyPID: pid))
        engine.onChange = { [weak self] in self?.render($0) }
        do {
            try engine.start()
            self.engine = engine
        } catch {
            Log.info("app: failed to start audio capture: \(error.localizedDescription)")
            songItem.title = "Audio capture failed: \(error.localizedDescription)"
        }
        render(engine.snapshot)
    }

    private func render(_ np: NowPlaying) {
        if let track = np.track {
            songItem.title = "\(track.title) — \(track.artist)"
        } else {
            songItem.title = np.status == .idle ? "Not listening" : "Listening…"
        }

        lineItem.title = np.isInstrumental ? "♪ Instrumental" : np.currentLine.map { $0.text.isEmpty ? "♪" : $0.text } ?? ""
        if np.isIdentifying && np.track == nil { songItem.title = "Identifying song…" }
        // In the menu: original line, with its pronunciation underneath.
        let pron = np.isInstrumental ? nil : np.currentLine?.pronunciation
        pronunciationLineItem.title = pron.map { "   \($0)" } ?? ""
        pronunciationLineItem.isHidden = pron == nil
        lineItem.isHidden = lineItem.title.isEmpty

        switch (np.status, np.audioLooksBlocked) {
        case (_, true): statusInfoItem.title = "⚠️ No audio: allow System Audio Recording for sika"
        case (.paused, _): statusInfoItem.title = "Paused (silence)"
        case (.searching, _): statusInfoItem.title = "Identifying…"
        case (.uncertain, _): statusInfoItem.title = "Not sure this song is still playing…"
        case (.tracking, _):
            if np.isInstrumental { statusInfoItem.title = "Instrumental" }
            else if let l = np.lyrics { statusInfoItem.title = l.isSynced ? l.source : "No synced lyrics (\(l.source))" }
            else { statusInfoItem.title = "No lyrics found" }
        case (.idle, _): statusInfoItem.title = ""
        }
        statusInfoItem.isHidden = statusInfoItem.title.isEmpty

        let hasTrack = np.track != nil
        offsetItem.title = String(format: "Timing for this song: %+.2f s", np.lyricsOffset)
        offsetItem.isHidden = !hasTrack
        [earlierItem, laterItem, resetOffsetItem, instrumentalItem, reloadItem].forEach { $0?.isEnabled = hasTrack }
        resetOffsetItem.isEnabled = hasTrack && np.lyricsOffset != 0
        instrumentalItem.state = np.isInstrumental ? .on : .off

        // New song → show its title first (see MenuBarText for the rules).
        if np.track?.id != shownTrackID {
            shownTrackID = np.track?.id
            songShownAt = np.track == nil ? nil : Date()
            titleTimer?.invalidate()
            if np.track != nil {
                titleTimer = Timer.scheduledTimer(withTimeInterval: MenuBarText.titleSeconds + 0.05, repeats: false) {
                    [weak self] _ in self?.refreshMenuBar()
                }
            }
        }
        lastState = np
        refreshMenuBar()
        setAnimating(np.isIdentifying)
    }

    // MARK: Menu-bar title & icon

    private var lastState = NowPlaying()
    private var shownTrackID: String?
    private var songShownAt: Date?
    private var titleTimer: Timer?
    private var animationTimer: Timer?
    private var animationFrame = 0

    private func refreshMenuBar() {
        let text = MenuBarText.text(for: lastState, songShownAt: songShownAt, maxChars: menuBarChars,
                                    pronunciation: showPronunciation)
        statusItem.button?.title = text.isEmpty ? "" : " " + text
        statusItem.button?.appearsDisabled = lastState.status == .paused || lastState.status == .uncertain
    }

    /// Pulsing waveform while identifying; a plain note otherwise.
    private func setAnimating(_ on: Bool) {
        if on {
            guard animationTimer == nil else { return }
            animationFrame = 0
            animationTimer = Timer.scheduledTimer(withTimeInterval: 0.15, repeats: true) { [weak self] _ in
                self?.advanceAnimation()
            }
            advanceAnimation()
        } else {
            animationTimer?.invalidate()
            animationTimer = nil
            statusItem.button?.image = NSImage(systemSymbolName: "music.note", accessibilityDescription: "sika")
        }
    }

    private static let waveFrames: [Double] = [0.0, 0.2, 0.4, 0.6, 0.8, 1.0, 0.8, 0.6, 0.4, 0.2]

    private func advanceAnimation() {
        let v = Self.waveFrames[animationFrame % Self.waveFrames.count]
        animationFrame += 1
        let image = NSImage(systemSymbolName: "waveform", variableValue: v, accessibilityDescription: "sika: identifying")
        image?.isTemplate = true
        statusItem.button?.image = image
    }

    // MARK: Actions

    @objc private func reidentify() { engine?.reidentifyNow() }
    @objc private func lyricsEarlier() { engine?.adjustOffset(by: 0.25) }
    @objc private func lyricsLater() { engine?.adjustOffset(by: -0.25) }
    @objc private func resetOffset() { engine?.resetOffset() }
    @objc private func toggleInstrumental() { engine.map { $0.setInstrumental(!$0.snapshot.isInstrumental) } }
    @objc private func reloadLyrics() { engine?.reloadLyrics() }
    @objc private func togglePronunciation() {
        showPronunciation.toggle()
        pronunciationToggle.state = showPronunciation ? .on : .off
        refreshMenuBar()
    }
    @objc private func openLyricsFolder() {
        try? FileManager.default.createDirectory(at: paths.localLyrics, withIntermediateDirectories: true)
        NSWorkspace.shared.open(paths.localLyrics)
    }
    @objc private func openLog() { NSWorkspace.shared.open(Log.fileURL) }
    @objc private func quit() {
        // Don't stop the tap here (AudioDeviceStop can block); the OS frees private taps on exit.
        NSApp.terminate(nil)
    }
}
