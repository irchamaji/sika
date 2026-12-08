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
    private var lyricsWindow: LyricsWindowController!
    private var stage: LyricsStageController!
    private var versionsWindow: LyricsVersionsWindowController!
    private var versionsItem: NSMenuItem!
    private var settingsObserver: AnyCancellable?
    private let updater = AppUpdater()
    private var updateItem: NSMenuItem!

    // Menu items that change
    private let songItem = NSMenuItem(title: "Not listening", action: nil, keyEquivalent: "")
    private let statusInfoItem = NSMenuItem(title: "", action: nil, keyEquivalent: "")
    private let levelItem = NSMenuItem(title: "", action: nil, keyEquivalent: "")
    private var permissionItem: NSMenuItem!
    /// Under the state lines; hidden with them, so a normal menu doesn't start with a line.
    private let stateSeparator = NSMenuItem.separator()
    private let adjustItem = NSMenuItem(title: "Adjust Lyrics", action: nil, keyEquivalent: "")
    private let sourceItem = NSMenuItem(title: "", action: nil, keyEquivalent: "")
    private var earlierItem: NSMenuItem!
    private var laterItem: NSMenuItem!
    private var resetOffsetItem: NSMenuItem!
    private var instrumentalItem: NSMenuItem!
    private var reloadItem: NSMenuItem!
    private var menuBarToggle: NSMenuItem!
    private var panelToggle: NSMenuItem!
    private var stageToggle: NSMenuItem!
    private var pronunciationToggle: NSMenuItem!
    private var listenItems: [AppSettings.ListenMode: NSMenuItem] = [:]
    private var pauseItem: NSMenuItem!
    private var reidentifyItem: NSMenuItem!
    /// The user paused listening: no engine runs, nothing is captured or sent. Not saved; Sika listens again at launch.
    private var listeningPaused = false
    /// The mode the running (or last attempted) engine was started with.
    private var engineMode: AppSettings.ListenMode?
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
        statusItem.button?.image = NSImage(systemSymbolName: "music.note", accessibilityDescription: "Sika")
        statusItem.button?.imagePosition = .imageLeading

        panel = LyricsPanelController(settings: settings, actions: PanelActions(
            reidentify: { [weak self] in self?.reidentify() },
            earlier: { [weak self] in self?.lyricsEarlier() },
            later: { [weak self] in self?.lyricsLater() },
            hide: { [weak self] in self?.settings.panelVisible = false },
            openPrivacySettings: { [weak self] in self?.openPrivacy() },
            openSettings: { [weak self] in self?.settingsWindow.show(.panel) },
            openLyricsWindow: { [weak self] in self?.lyricsWindow.show() },
            findVersions: { [weak self] in self?.versionsWindow.show() }))
        updater.start()
        settingsWindow = SettingsWindowController(settings: settings, paths: paths, updater: updater)
        settingsWindow.diagnostics = { [weak self] in self?.diagnosticsText() ?? "" }
        lyricsWindow = LyricsWindowController(actions: LyricsWindowActions(
            syncToLine: { [weak self] in self?.engine?.syncToLine($0) },
            setOffset: { [weak self] in self?.engine?.setOffset($0) },
            useLyrics: { [weak self] in self?.engine?.useLyrics($0) },
            reload: { [weak self] in self?.engine?.reloadLyrics() },
            setInstrumental: { [weak self] in self?.engine?.setInstrumental($0) },
            reidentify: { [weak self] in self?.engine?.reidentifyNow() }),
            settings: settings,
            position: { [weak self] in self?.engine?.snapshot.position ?? 0 })
        versionsWindow = LyricsVersionsWindowController(use: { [weak self] in self?.engine?.useLyrics($0) })
        stage = LyricsStageController(settings: settings, openPrivacySettings: { [weak self] in self?.openPrivacy() },
                                      earlier: { [weak self] in self?.lyricsEarlier() },
                                      later: { [weak self] in self?.lyricsLater() },
                                      useLyrics: { [weak self] in self?.engine?.useLyrics($0) },
                                      position: { [weak self] in self?.engine?.snapshot.position ?? 0 })
        settingsWindow.replayStageIntro = { [weak self] in self?.stage.replayIntro() }

        buildMenu()
        registerHotKeys()
        // Debug: `--paused` starts without capturing audio (no permission prompt), for update tests.
        if ProcessInfo.processInfo.arguments.contains("--paused") {
            listeningPaused = true
            render(NowPlaying())
        } else {
            startEngine()
        }
        stage.setVisible(settings.stageVisible)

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

    private func submenu(_ title: String, _ items: [NSMenuItem], into parent: NSMenuItem? = nil) -> NSMenuItem {
        let m = NSMenu()
        m.autoenablesItems = false
        items.forEach { m.addItem($0) }
        let p = parent ?? NSMenuItem(title: title, action: nil, keyEquivalent: "")
        p.submenu = m
        return p
    }

    private func info(_ i: NSMenuItem) -> NSMenuItem { i.isEnabled = false; return i }

    /// Now playing (read-only) → this song → what to show → app. Rarely used things live in submenus.
    private func buildMenu() {
        let menu = NSMenu()
        menu.delegate = self
        menu.autoenablesItems = false

        // State (the song and its lyrics are in the menu bar and the panel, not repeated here)
        for i in [songItem, statusInfoItem] { menu.addItem(info(i)) }
        permissionItem = item("Allow System Audio Recording…", #selector(openPrivacy))
        menu.addItem(permissionItem)
        menu.addItem(stateSeparator)

        // This song
        menu.addItem(item("Show All Lyrics…", #selector(showLyricsWindow), "l", mods: [.command, .shift]))
        versionsItem = item("Find Another Version…", #selector(findVersions))
        versionsItem.toolTip = "Wrong lyrics or timing? Pick another version from LRCLIB"
        menu.addItem(versionsItem)
        reidentifyItem = item("Re-identify Song", #selector(reidentify), "r")
        menu.addItem(reidentifyItem)
        earlierItem = item("Lyrics Earlier (+0.25 s)", #selector(lyricsEarlier), "]")
        laterItem = item("Lyrics Later (−0.25 s)", #selector(lyricsLater), "[")
        resetOffsetItem = item("Reset Timing", #selector(resetOffset), "0")
        instrumentalItem = item("Instrumental (No Lyrics)", #selector(toggleInstrumental))
        reloadItem = item("Reload Lyrics", #selector(reloadLyrics))
        menu.addItem(submenu("", [earlierItem, laterItem, resetOffsetItem, .separator(),
                                  instrumentalItem, reloadItem, .separator(), info(sourceItem)], into: adjustItem))
        menu.addItem(.separator())

        // Show lyrics in…
        menuBarToggle = item("Show Lyrics in Menu Bar", #selector(toggleMenuBarLyrics))
        panelToggle = item("Show Lyrics Panel", #selector(togglePanel), "l")
        stageToggle = item("Show Lyrics Window", #selector(toggleStage), "l", mods: [.command, .option])
        stageToggle.toolTip = "Every line, large, in a window you can make full screen"
        pronunciationToggle = item("Show Pronunciation", #selector(togglePronunciation), "p")
        pronunciationToggle.toolTip = "Romanised Japanese, Korean and Chinese lyrics"
        [menuBarToggle, panelToggle, stageToggle, pronunciationToggle].forEach { menu.addItem($0) }
        menu.addItem(.separator())

        // Listen to…
        pauseItem = item("Pause Listening", #selector(togglePauseListening))
        pauseItem.toolTip = "Stop capturing audio, e.g. during a call. Nothing is sent to Shazam while paused."
        menu.addItem(pauseItem)
        var listen: [NSMenuItem] = []
        for mode in AppSettings.ListenMode.allCases {
            let i = item(mode.menuTitle, #selector(chooseListenMode(_:)))
            i.representedObject = mode.rawValue
            listenItems[mode] = i
            listen.append(i)
        }
        listenItems[.microphone]?.toolTip = "Recognise music playing around you (café, office, TV)"
        listenItems[.both]?.toolTip = "What the Mac plays while it plays; the microphone when the Mac is quiet"
        listenItems[.pearDesktop]?.toolTip = "Exact song and position from the Pear Desktop app (turn on its API Server "
            + "plugin); Shazam on what the Mac plays when it isn't playing"
        menu.addItem(submenu("Listen To", listen))
        menu.addItem(.separator())

        // App
        let historyItem = NSMenuItem(title: "Recent Songs", action: nil, keyEquivalent: "")
        historyItem.submenu = historyMenu
        menu.addItem(historyItem)
        menu.addItem(submenu("Troubleshooting", [
            info(levelItem),
            item("Copy Diagnostics", #selector(copyDiagnostics)),
            item("Open Lyrics Folder", #selector(openLyricsFolder)),
        ]))
        updateItem = item("Check for Updates…", #selector(checkForUpdates))
        updateItem.isHidden = !updater.isAvailable
        updater.onPendingUpdate = { [weak self] version in
            self?.updateItem.title = version.map { "Update to Sika \($0)…" } ?? "Check for Updates…"
        }
        menu.addItem(updateItem)
        menu.addItem(item("Settings…", #selector(openSettings), ","))
        menu.addItem(.separator())
        menu.addItem(item("Quit Sika", #selector(quit), "q"))
        statusItem.menu = menu
        syncToggles()
        render(NowPlaying())
    }

    private func syncToggles() {
        menuBarToggle.state = settings.menuBarLyrics ? .on : .off
        panelToggle.state = settings.panelVisible ? .on : .off
        stageToggle.state = settings.stageVisible ? .on : .off
        pronunciationToggle.state = settings.showPronunciation ? .on : .off
        for (mode, i) in listenItems { i.state = settings.listenMode == mode ? .on : .off }
    }

    /// Refresh the live bits (level, position, history) every time the menu opens.
    func menuNeedsUpdate(_ menu: NSMenu) {
        guard menu === statusItem.menu else { return }
        if let engine {
            let s = engine.snapshot
            levelItem.title = String(format: "Audio level: %.0f dB%@", s.levelDB, s.levelDB <= -119 ? " (no signal)" : "")
        } else {
            levelItem.title = listeningPaused ? "Audio level: paused" : "Audio level: no signal"
        }

        historyMenu.removeAllItems()
        let entries = (engine?.history ?? HistoryStore(paths: paths)).all.prefix(15)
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
            songItem.title = "Sika needs macOS 14.2 or later"
            return
        }
        // Debug: `--pid <PID>` taps only that process (muted), for automated tests.
        let args = ProcessInfo.processInfo.arguments
        let pid = args.firstIndex(of: "--pid").flatMap { args.indices.contains($0 + 1) ? pid_t(args[$0 + 1]) : nil }

        var options = NowPlayingEngine.Options()
        options.scheduler.trackingInterval = settings.recognitionInterval
        let mode = settings.listenMode
        engineMode = mode
        let source: AudioSource
        var player: PlayerLink?
        switch mode {
        case .systemAudio: source = SystemAudioTap(onlyPID: pid)
        case .microphone: source = MicrophoneSource()
        case .both: source = FallbackAudioSource(primary: SystemAudioTap(onlyPID: pid), fallback: MicrophoneSource())
        case .pearDesktop:
            source = SystemAudioTap(onlyPID: pid)
            player = PearDesktopLink(tokenFile: paths.pearDesktopToken)
        }
        let engine = NowPlayingEngine.standard(paths: paths, source: source, player: player, options: options)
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

    /// Switch between system audio and the microphone: a new engine on the new source.
    private func restartEngine() {
        stopEngine()
        Log.info("app: listen to \(settings.listenMode.rawValue) now")
        startEngine()
    }

    /// Stops capture completely (tap / microphone closed).
    private func stopEngine() {
        if let old = engine {
            old.onChange = nil
            old.stop()
            engine = nil
            // Tearing down the system-audio tap can block inside CoreAudio: not on the main thread.
            DispatchQueue.global(qos: .utility).async { old.stop(stopAudio: true) }
        }
    }

    @objc private func togglePauseListening() {
        listeningPaused.toggle()
        if listeningPaused {
            stopEngine()
            Log.info("app: listening paused by the user")
            render(NowPlaying())
        } else {
            Log.info("app: listening resumed by the user")
            startEngine()
        }
    }

    private func settingsChanged() {
        // While paused the new mode just waits for Resume.
        if !listeningPaused, engineMode != nil, engineMode != settings.listenMode { restartEngine() }
        engine?.setTrackingInterval(settings.recognitionInterval)
        panel.applySettings()
        stage.setVisible(settings.stageVisible)
        syncToggles()
        refreshMenuBar()
        refreshPanel()
    }

    // MARK: Rendering

    private func render(_ np: NowPlaying) {
        // Only while no song is known: what Sika is doing.
        songItem.title = listeningPaused ? "Listening paused"
            : np.status == .idle ? "Not listening" : (np.isIdentifying ? "Identifying song…" : "Listening…")
        songItem.isHidden = np.track != nil && !listeningPaused
        pauseItem.title = listeningPaused ? "Resume Listening" : "Pause Listening"
        reidentifyItem.isEnabled = !listeningPaused

        // Only say something here when it isn't the normal "playing with synced lyrics" case.
        switch (np.status, np.audioLooksBlocked) {
        case _ where Self.playerProblem(np.player) != nil && !(np.status == .tracking && !np.followingPlayer):
            statusInfoItem.title = "⚠️ " + Self.playerProblem(np.player)!
        case (.paused, _) where np.followingPlayer: statusInfoItem.title = "Paused in YouTube Music"
        case (_, true):
            statusInfoItem.title = np.input == .microphone ? "⚠️ Sika can’t hear the microphone" : "⚠️ Sika can’t hear your Mac"
        case (.paused, _): statusInfoItem.title = "Paused (silence)"
        case (.searching, _) where np.player == .notRunning && !np.isIdentifying:
            statusInfoItem.title = "Waiting for music (Pear Desktop isn’t running)"
        case (.searching, _):
            let via = settings.listenMode == .both ? (np.input == .microphone ? " (microphone)" : " (Mac audio)") : ""
            statusInfoItem.title = (np.isIdentifying ? "Identifying…" : "Waiting for music") + via
        case (.uncertain, _): statusInfoItem.title = "Not sure this song is still playing…"
        case (.tracking, _):
            if np.isInstrumental { statusInfoItem.title = "" }
            else if let l = np.lyrics { statusInfoItem.title = l.isSynced ? "" : "No synced lyrics for this song" }
            else { statusInfoItem.title = "No lyrics found" }
        case (.idle, _): statusInfoItem.title = listeningPaused ? "Nothing is captured or sent to Shazam" : ""
        }
        statusInfoItem.isHidden = statusInfoItem.title.isEmpty
        permissionItem.isHidden = !np.audioLooksBlocked
        permissionItem.title = np.input == .microphone ? "Allow Microphone Access…" : "Allow System Audio Recording…"
        stateSeparator.isHidden = songItem.isHidden && statusInfoItem.isHidden && permissionItem.isHidden

        let hasTrack = np.track != nil
        adjustItem.title = np.lyricsOffset == 0 ? "Adjust Lyrics"
            : String(format: "Adjust Lyrics (%+.2f s)", np.lyricsOffset)
        adjustItem.isEnabled = hasTrack
        sourceItem.title = np.lyrics.map { "Source: \($0.source)" } ?? "No lyrics source"
        [earlierItem, laterItem, resetOffsetItem, instrumentalItem, reloadItem, versionsItem].forEach { $0?.isEnabled = hasTrack }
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
        lyricsWindow.update(np)
        versionsWindow.update(np)
        setAnimating(np.isIdentifying)
    }

    /// Something the user must do in Pear Desktop before Sika can follow it.
    static func playerProblem(_ status: PlayerLinkStatus?) -> String? {
        switch status {
        case .waitingForApproval: return "Click Allow in YouTube Music (Pear Desktop)"
        case .denied: return "Pear Desktop denied access. Pause and resume listening to ask again"
        case .needsRestart: return "Quit and reopen YouTube Music (Pear Desktop) once to get the song position"
        default: return nil
        }
    }

    // MARK: Diagnostics

    /// App state + recent log for bug reports. Never includes audio.
    private func diagnosticsText() -> String {
        let s = engine?.snapshot ?? NowPlaying()
        let info = Bundle.main.infoDictionary
        var out = """
        Sika \(info?["CFBundleShortVersionString"] as? String ?? "dev") (\(info?["CFBundleVersion"] as? String ?? "-"))
        macOS \(ProcessInfo.processInfo.operatingSystemVersionString)
        status: \(listeningPaused ? "paused by the user" : s.status.rawValue)\(s.isIdentifying ? " (identifying)" : "")\(s.audioLooksBlocked ? " — CAN'T HEAR THE \(s.input == .microphone ? "MICROPHONE" : "MAC")" : "")
        listen to: \(settings.listenMode.rawValue), in use now: \(s.followingPlayer ? "Pear Desktop" : s.input == .microphone ? "microphone" : "system audio")\(s.player.map { " (Pear Desktop: \($0.rawValue))" } ?? "")
        \(s.input.permissionName) permission: \(engine?.audioPermission.rawValue ?? "-")
        audio level: \(String(format: "%.0f", s.levelDB)) dBFS
        track: \(s.track.map { "\($0.title) — \($0.artist) [\($0.id)] isrc=\($0.isrc ?? "-")" } ?? "none")
        position: \(String(format: "%.1f", s.position)) s, offset \(String(format: "%+.2f", s.lyricsOffset)) s
        lyrics: \(s.lyrics.map { "\($0.source), \($0.lines.count) lines, synced=\($0.isSynced)" } ?? "none")\(s.isInstrumental ? ", instrumental" : "")
        settings: interval \(Int(settings.recognitionInterval)) s, panel \(settings.panelVisible ? "on" : "off"), lyrics window \(settings.stageVisible ? "on" : "off"), pronunciation \(settings.showPronunciation ? "on" : "off")

        --- last log lines ---

        """
        if let log = try? String(contentsOf: Log.fileURL, encoding: .utf8) {
            out += log.split(separator: "\n").suffix(80).joined(separator: "\n")
        }
        return out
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
        stage.update(lastState, songShownAt: songShownAt, paused: listeningPaused)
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
            statusItem.button?.image = listeningPaused
                ? NSImage(systemSymbolName: "music.note.slash", accessibilityDescription: "Sika: listening paused")
                : NSImage(systemSymbolName: "music.note", accessibilityDescription: "Sika")
        }
    }

    private static let waveFrames: [Double] = [0.0, 0.2, 0.4, 0.6, 0.8, 1.0, 0.8, 0.6, 0.4, 0.2]

    private func advanceAnimation() {
        let v = Self.waveFrames[animationFrame % Self.waveFrames.count]
        animationFrame += 1
        let image = NSImage(systemSymbolName: "waveform", variableValue: v, accessibilityDescription: "Sika: identifying")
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
    @objc private func toggleStage() { settings.stageVisible.toggle() }
    @objc private func toggleMenuBarLyrics() { settings.menuBarLyrics.toggle() }
    @objc private func togglePronunciation() { settings.showPronunciation.toggle() }
    @objc private func chooseListenMode(_ sender: NSMenuItem) {
        if let raw = sender.representedObject as? String, let mode = AppSettings.ListenMode(rawValue: raw) {
            settings.listenMode = mode
        }
    }
    @objc private func openPrivacy() { PrivacySettings.open(lastState.input) }
    @objc private func openSettings() { settingsWindow.show() }
    @objc private func checkForUpdates() { updater.checkForUpdates() }
    @objc private func showLyricsWindow() { lyricsWindow.show() }
    @objc private func findVersions() { versionsWindow.show() }
    @objc private func copyDiagnostics() {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(diagnosticsText(), forType: .string)
        Log.info("app: diagnostics copied to clipboard")
    }
    @objc private func openLyricsFolder() {
        try? FileManager.default.createDirectory(at: paths.localLyrics, withIntermediateDirectories: true)
        NSWorkspace.shared.open(paths.localLyrics)
    }
    @objc private func quit() {
        // Don't stop the tap here (AudioDeviceStop can block); the OS frees private taps on exit.
        NSApp.terminate(nil)
    }
}
