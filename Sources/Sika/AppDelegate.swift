import AppKit
import Combine
import SikaCore

/// Wires the engine to the menu bar, the floating lyrics panel, hotkeys and settings.
final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuDelegate {
    private var statusItem: NSStatusItem!
    private var engine: NowPlayingEngine?
    private let paths = AppPaths()
    private let settings = AppSettings.shared
    private var panel: LyricsPanelController!
    private var settingsWindow: SettingsWindowController!
    private var settingsObserver: AnyCancellable?

    // Menu items that change
    private let songItem = NSMenuItem(title: "Not listening", action: nil, keyEquivalent: "")
    private let lineItem = NSMenuItem(title: "", action: nil, keyEquivalent: "")
    private let pronunciationLineItem = NSMenuItem(title: "", action: nil, keyEquivalent: "")
    private let statusInfoItem = NSMenuItem(title: "", action: nil, keyEquivalent: "")
    private let levelItem = NSMenuItem(title: "", action: nil, keyEquivalent: "")
    private var permissionItem: NSMenuItem!
    private let offsetItem = NSMenuItem(title: "", action: nil, keyEquivalent: "")
    private var earlierItem: NSMenuItem!
    private var laterItem: NSMenuItem!
    private var resetOffsetItem: NSMenuItem!
    private var instrumentalItem: NSMenuItem!
    private var reloadItem: NSMenuItem!
    private var panelToggle: NSMenuItem!
    private var clickThroughToggle: NSMenuItem!
    private var pronunciationToggle: NSMenuItem!
    private let historyMenu = NSMenu()

    // Display state
    private var lastState = NowPlaying()
    private var shownTrackID: String?
    private var songShownAt: Date?
    private var titleTimer: Timer?
    private var animationTimer: Timer?
    private var animationFrame = 0

    func applicationDidFinishLaunching(_ notification: Notification) {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        statusItem.button?.image = NSImage(systemSymbolName: "music.note", accessibilityDescription: "sika")
        statusItem.button?.imagePosition = .imageLeading

        panel = LyricsPanelController(settings: settings, actions: PanelActions(
            reidentify: { [weak self] in self?.reidentify() },
            earlier: { [weak self] in self?.lyricsEarlier() },
            later: { [weak self] in self?.lyricsLater() },
            hide: { [weak self] in self?.settings.panelVisible = false },
            openPrivacySettings: { PrivacySettings.open() }))
        settingsWindow = SettingsWindowController(settings: settings, paths: paths)

        buildMenu()
        registerHotKeys()
        startEngine()

        // Settings apply live. objectWillChange fires before the value changes, so hop a runloop turn.
        settingsObserver = settings.objectWillChange.sink { [weak self] _ in
            DispatchQueue.main.async { self?.settingsChanged() }
        }
    }

    // MARK: Menu

    private func item(_ title: String, _ action: Selector, _ key: String = "",
                      mods: NSEvent.ModifierFlags = .command) -> NSMenuItem {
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
        permissionItem = item("Allow System Audio Recording…", #selector(openPrivacy))
        menu.addItem(permissionItem)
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

        panelToggle = item("Show Lyrics Panel", #selector(togglePanel), "l")
        clickThroughToggle = item("Panel Click-Through", #selector(toggleClickThrough))
        pronunciationToggle = item("Show Pronunciation (Japanese, Korean, Chinese…)", #selector(togglePronunciation), "p")
        [panelToggle, clickThroughToggle, pronunciationToggle].forEach { menu.addItem($0) }
        menu.addItem(.separator())

        let historyItem = NSMenuItem(title: "Recent Songs", action: nil, keyEquivalent: "")
        historyItem.submenu = historyMenu
        menu.addItem(historyItem)
        menu.addItem(item("Open Lyrics Folder", #selector(openLyricsFolder)))
        menu.addItem(item("Settings…", #selector(openSettings), ","))
        menu.addItem(.separator())
        menu.addItem(item("Quit sika", #selector(quit), "q"))
        statusItem.menu = menu
        syncToggles()
        render(NowPlaying())
    }

    private func syncToggles() {
        panelToggle.state = settings.panelVisible ? .on : .off
        clickThroughToggle.state = settings.panelClickThrough ? .on : .off
        clickThroughToggle.isEnabled = settings.panelVisible
        pronunciationToggle.state = settings.showPronunciation ? .on : .off
    }

    /// Refresh the live bits (level, position, history) every time the menu opens.
    func menuNeedsUpdate(_ menu: NSMenu) {
        guard menu === statusItem.menu, let engine else { return }
        let s = engine.snapshot
        levelItem.title = String(format: "Audio level: %.0f dB%@", s.levelDB, s.levelDB <= -119 ? " (no signal)" : "")
        if let t = s.track, s.status != .idle {
            let pos = max(0, s.position)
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

    // MARK: Hotkeys

    private func registerHotKeys() {
        let actions: [UInt32: () -> Void] = [
            0: { [weak self] in self?.togglePanel() },
            1: { [weak self] in self?.reidentify() },
            2: { [weak self] in self?.lyricsEarlier() },
            3: { [weak self] in self?.lyricsLater() },
            4: { [weak self] in self?.togglePronunciation() },
        ]
        for (i, (key, display, action)) in HotKeyCenter.defaults().enumerated() {
            if let handler = actions[UInt32(i)] {
                HotKeyCenter.shared.register(keyCode: key, display: display, action: action, handler)
            }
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

        var options = NowPlayingEngine.Options()
        options.scheduler.trackingInterval = settings.recognitionInterval
        let engine = NowPlayingEngine.standard(paths: paths, source: SystemAudioTap(onlyPID: pid), options: options)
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

    private func settingsChanged() {
        engine?.setTrackingInterval(settings.recognitionInterval)
        panel.applySettings()
        syncToggles()
        refreshMenuBar()
        refreshPanel()
    }

    // MARK: Rendering

    private func render(_ np: NowPlaying) {
        if let track = np.track {
            songItem.title = "\(track.title) — \(track.artist)"
        } else {
            songItem.title = np.status == .idle ? "Not listening" : (np.isIdentifying ? "Identifying song…" : "Listening…")
        }
        lineItem.title = np.isInstrumental ? "♪ Instrumental" : np.currentLine.map { $0.text.isEmpty ? "♪" : $0.text } ?? ""
        lineItem.isHidden = lineItem.title.isEmpty
        let pron = np.isInstrumental ? nil : np.currentLine?.pronunciation
        pronunciationLineItem.title = pron.map { "   \($0)" } ?? ""
        pronunciationLineItem.isHidden = pron == nil

        switch (np.status, np.audioLooksBlocked) {
        case (_, true): statusInfoItem.title = "⚠️ sika can't hear your Mac"
        case (.paused, _): statusInfoItem.title = "Paused (silence)"
        case (.searching, _): statusInfoItem.title = np.isIdentifying ? "Identifying…" : "Waiting for music"
        case (.uncertain, _): statusInfoItem.title = "Not sure this song is still playing…"
        case (.tracking, _):
            if np.isInstrumental { statusInfoItem.title = "Instrumental" }
            else if let l = np.lyrics { statusInfoItem.title = l.isSynced ? l.source : "No synced lyrics (\(l.source))" }
            else { statusInfoItem.title = "No lyrics found" }
        case (.idle, _): statusInfoItem.title = ""
        }
        statusInfoItem.isHidden = statusInfoItem.title.isEmpty
        permissionItem.isHidden = !np.audioLooksBlocked

        let hasTrack = np.track != nil
        offsetItem.title = String(format: "Timing for this song: %+.2f s", np.lyricsOffset)
        offsetItem.isHidden = !hasTrack
        [earlierItem, laterItem, resetOffsetItem, instrumentalItem, reloadItem].forEach { $0?.isEnabled = hasTrack }
        resetOffsetItem.isEnabled = hasTrack && np.lyricsOffset != 0
        instrumentalItem.state = np.isInstrumental ? .on : .off

        // New song → its title shows first (see MenuBarText / PanelContent for the rules).
        if np.track?.id != shownTrackID {
            shownTrackID = np.track?.id
            songShownAt = np.track == nil ? nil : Date()
            titleTimer?.invalidate()
            if np.track != nil {
                titleTimer = Timer.scheduledTimer(withTimeInterval: MenuBarText.titleSeconds + 0.05, repeats: false) {
                    [weak self] _ in self?.refreshMenuBar(); self?.refreshPanel()
                }
            }
        }
        lastState = np
        refreshMenuBar()
        refreshPanel()
        setAnimating(np.isIdentifying)
    }

    private func refreshMenuBar() {
        let text = settings.menuBarLyrics
            ? MenuBarText.text(for: lastState, songShownAt: songShownAt, maxChars: settings.menuBarChars,
                               pronunciation: settings.showPronunciation)
            : ""
        statusItem.button?.title = text.isEmpty ? "" : " " + text
        statusItem.button?.appearsDisabled = lastState.status == .paused || lastState.status == .uncertain
    }

    private func refreshPanel() {
        var o = PanelContent.Options()
        o.showNextLine = settings.panelShowNextLine
        o.showPronunciation = settings.panelShowPronunciation
        panel.update(PanelContent.make(for: lastState, options: o, songShownAt: songShownAt))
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
    @objc private func togglePanel() { settings.panelVisible.toggle() }
    @objc private func toggleClickThrough() { settings.panelClickThrough.toggle() }
    @objc private func togglePronunciation() { settings.showPronunciation.toggle() }
    @objc private func openPrivacy() { PrivacySettings.open() }
    @objc private func openSettings() { settingsWindow.show() }
    @objc private func openLyricsFolder() {
        try? FileManager.default.createDirectory(at: paths.localLyrics, withIntermediateDirectories: true)
        NSWorkspace.shared.open(paths.localLyrics)
    }
    @objc private func quit() {
        // Don't stop the tap here (AudioDeviceStop can block); the OS frees private taps on exit.
        NSApp.terminate(nil)
    }
}
