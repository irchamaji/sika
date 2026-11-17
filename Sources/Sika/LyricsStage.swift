import AppKit
import Combine
import SikaCore
import SwiftUI

/// The lyrics window: every line of the song, large, Apple Music style. Resizable, and full screen
/// with the green button, double-click, F or ⌃⌘F. Turned on and off from the menu (Show Lyrics Window).
/// Not the "Show All Lyrics…" window, which is the timing editor.

struct StageActions {
    var openPrivacySettings: () -> Void
    var toggleFullScreen: () -> Void
    /// Lyrics earlier / later by 0.25 s (the same as the menu and the panel buttons).
    var earlier: () -> Void = {}
    var later: () -> Void = {}
    var useLyrics: (Lyrics) -> Void = { _ in }
    var close: () -> Void = {}
    /// Makes the lyrics window the key window; true if it already was.
    var focus: () -> Bool = { true }
}

final class StageModel: ObservableObject {
    @Published var state = NowPlaying()
    /// The song's title card instead of the lines: before the first line, or a moment after a new song.
    @Published var showsIntro = true
    /// "Replay" in the appearance popover: shows the title card briefly so the intro animation plays again.
    @Published var forcedIntro = false
    @Published var artwork: NSImage?
    @Published var listeningPaused = false
    @Published var isFullScreen = false

    /// Sample lyrics shown while replaying the intro when no song with synced lyrics is on screen.
    @Published var sample: NowPlaying?
    private var replayGeneration = 0

    /// Artwork of the song on screen (none for the sample).
    var shownArtwork: NSImage? { sample == nil ? artwork : nil }

    /// Plays the intro again: the title card for a moment, then the lines come in with the chosen
    /// animation. With no song's lyrics on screen, sample lyrics play it and leave after a few seconds.
    func replayIntro() {
        replayGeneration += 1
        let generation = replayGeneration
        let lyricsOnScreen = state.track != nil && state.lyrics?.isSynced == true && state.lineIndex != nil
            && !state.isInstrumental && !state.audioLooksBlocked && !listeningPaused && !showsIntro
        let useSample = !lyricsOnScreen
        withAnimation(.easeOut(duration: 0.25)) {
            if useSample { sample = Self.sampleState }
            forcedIntro = true
        }
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.4) { [weak self] in
            guard let self, self.replayGeneration == generation else { return }
            self.forcedIntro = false
        }
        guard useSample else { return }
        DispatchQueue.main.asyncAfter(deadline: .now() + 6.5) { [weak self] in
            guard let self, self.replayGeneration == generation else { return }
            withAnimation(.easeInOut(duration: 0.6)) { self.sample = nil }
        }
    }

    static let sampleState: NowPlaying = {
        var np = NowPlaying()
        np.status = .tracking
        np.track = RecognizedTrack(id: "sika-sample", title: "Sample Song", artist: "Sika", album: "Lyrics preview",
                                   isrc: nil, artworkURL: nil, offset: 0)
        np.lyrics = Lyrics(source: "sample", lines: LRCParser.parse("""
            [00:01]This is how the lyrics come in
            [00:04]Line by line, as the song goes on
            [00:07]The current line stays bright
            [00:10]The others wait their turn
            [00:13]Pick Rise, Fade or Zoom
            """), plain: nil)
        np.lineIndex = 0
        return np
    }()
}

/// Keys: F or ⌃⌘F toggles full screen, Esc leaves it, ⌘W closes (the app has no main menu for these).
///
/// Full screen is Sika's own, not macOS's: the window drops its frame, covers its screen and hides the
/// Dock and the menu bar, so no title bar with window buttons slides down at the top. The window
/// buttons are hidden in a window too; the bar at the bottom has close and full screen.
final class StageWindow: NSWindow {
    var onClose: () -> Void = {}
    var onFullScreenChange: (Bool) -> Void = { _ in }
    private(set) var isStageFullScreen = false
    private var windowedFrame = NSRect.zero
    static let windowedStyle: NSWindow.StyleMask = [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView]

    // Borderless in full screen: still takes the keyboard (Esc, F).
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }

    /// When Sika last became the active app.
    static var appActivatedAt = Date.distantPast
    /// The last mouse-down came while the window wasn't focused yet: that click focuses it, and the
    /// activation still settling would close a popover opened by the same click. Decided on mouse
    /// down (the window is key by the time a button fires), so focused clicks are never delayed.
    private(set) var clickActivates = false

    override func sendEvent(_ event: NSEvent) {
        if event.type == .leftMouseDown {
            clickActivates = !NSApp.isActive || !isKeyWindow || Date().timeIntervalSince(Self.appActivatedAt) < 0.3
        }
        super.sendEvent(event)
    }

    func hideWindowButtons() {
        for b in [NSWindow.ButtonType.closeButton, .miniaturizeButton, .zoomButton] { standardWindowButton(b)?.isHidden = true }
    }

    override func toggleFullScreen(_ sender: Any?) { setStageFullScreen(!isStageFullScreen) }

    func setStageFullScreen(_ on: Bool, animated: Bool = true) {
        guard on != isStageFullScreen else { return }
        let apply = { [self] in
            if on {
                guard let screen = screen ?? NSScreen.main else { return }
                windowedFrame = frame
                setFrameAutosaveName("")                         // don't remember the full-screen size
                styleMask = [.borderless]
                setFrame(screen.frame, display: true)
                NSApp.presentationOptions = [.hideDock, .hideMenuBar]   // only while Sika is the active app
            } else {
                NSApp.presentationOptions = []
                styleMask = Self.windowedStyle
                titleVisibility = .hidden
                titlebarAppearsTransparent = true
                hideWindowButtons()
                setFrame(windowedFrame, display: true)
                setFrameAutosaveName("sikaLyricsStage")
            }
            isMovable = !on                                      // dragging the background moves a window only
            isStageFullScreen = on
            onFullScreenChange(on)
            makeKeyAndOrderFront(nil)
        }
        guard animated, isVisible else { apply(); return }
        NSAnimationContext.runAnimationGroup({ $0.duration = 0.15; animator().alphaValue = 0 }) {
            apply()
            NSAnimationContext.runAnimationGroup { $0.duration = 0.25; self.animator().alphaValue = 1 }
        }
    }

    override func keyDown(with event: NSEvent) {
        let mods = event.modifierFlags.intersection(.deviceIndependentFlagsMask)
        if event.keyCode == 53, isStageFullScreen { toggleFullScreen(nil); return }    // Esc
        if mods.isEmpty, event.charactersIgnoringModifiers?.lowercased() == "f" { toggleFullScreen(nil); return }
        super.keyDown(with: event)
    }

    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        let mods = event.modifierFlags.intersection(.deviceIndependentFlagsMask)
        let key = event.charactersIgnoringModifiers?.lowercased()
        if mods == .command, key == "w" { onClose(); return true }
        if mods == [.command, .control], key == "f" { toggleFullScreen(nil); return true }
        return super.performKeyEquivalent(with: event)
    }
}

/// Owns the lyrics window. The menu toggle (AppSettings.stageVisible) is the one switch: closing the
/// window turns the setting off, and the setting shows or hides the window.
final class LyricsStageController: NSObject, NSWindowDelegate {
    let model = StageModel()
    private let settings: AppSettings
    private let openPrivacySettings: () -> Void
    private let earlier: () -> Void
    private let later: () -> Void
    private let useLyrics: (Lyrics) -> Void
    /// Live song position (the snapshot's position is only as fresh as the last change).
    private let position: () -> Double
    private var window: StageWindow?
    /// Hide was asked while in full screen: leave full screen first, then hide.
    private var artworkURL: URL?
    private var artworkTask: URLSessionDataTask?
    private var introObserver: AnyCancellable?

    init(settings: AppSettings, openPrivacySettings: @escaping () -> Void,
         earlier: @escaping () -> Void, later: @escaping () -> Void, useLyrics: @escaping (Lyrics) -> Void,
         position: @escaping () -> Double) {
        self.settings = settings
        self.openPrivacySettings = openPrivacySettings
        self.earlier = earlier
        self.later = later
        self.useLyrics = useLyrics
        self.position = position
        super.init()
        // Picking another intro animation plays it right away, so the choice is visible.
        introObserver = settings.$stageIntro.dropFirst().removeDuplicates().sink { [weak self] _ in
            DispatchQueue.main.async { self?.replayIntro() }       // @Published fires before the value is stored
        }
        activeObserver = NotificationCenter.default.addObserver(
            forName: NSApplication.didBecomeActiveNotification, object: nil, queue: .main) { _ in
            StageWindow.appActivatedAt = Date()
        }
    }

    private var activeObserver: NSObjectProtocol?

    /// Settings → Lyrics Window → Replay, and a new intro choice. Only while the window is open.
    func replayIntro() {
        guard isVisible else { return }
        model.replayIntro()
    }

    var isVisible: Bool { window?.isVisible ?? false }

    func setVisible(_ on: Bool) { on ? show() : hide() }

    private func show() {
        if window == nil { window = makeWindow() }
        guard let window, !window.isVisible else { return }
        NSApp.activate(ignoringOtherApps: true)
        window.makeKeyAndOrderFront(nil)
        loadArtwork(model.state.track?.artworkURL)
        setLeadInTimer(true)
    }

    private func hide() {
        guard let window, window.isVisible else { return }
        setLeadInTimer(false)
        window.setStageFullScreen(false, animated: false)   // hidden in a window, so it opens in one next time
        window.orderOut(nil)
    }

    private func makeWindow() -> StageWindow {
        let w = StageWindow(contentRect: NSRect(x: 0, y: 0, width: 960, height: 680),
                            styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView],
                            backing: .buffered, defer: false)
        w.title = "Sika Lyrics"
        w.titleVisibility = .hidden
        w.titlebarAppearsTransparent = true
        w.isMovableByWindowBackground = true
        w.collectionBehavior = [.fullScreenNone, .managed]      // Sika's own full screen, see StageWindow
        w.hideWindowButtons()
        w.backgroundColor = .black
        w.appearance = NSAppearance(named: .darkAqua)
        w.minSize = NSSize(width: 480, height: 360)
        w.isReleasedWhenClosed = false
        let actions = StageActions(openPrivacySettings: openPrivacySettings,
                                   toggleFullScreen: { [weak w] in w?.toggleFullScreen(nil) },
                                   earlier: earlier, later: later, useLyrics: useLyrics,
                                   close: { [weak self] in self?.settings.stageVisible = false },
                                   focus: { [weak self] in self?.focusWindow() ?? true })
        let host = NSHostingView(rootView: LyricsStageView(model: model, settings: settings, actions: actions))
        host.sizingOptions = []                      // the window decides its size, not the SwiftUI content
        w.contentView = host
        if !w.setFrameUsingName("sikaLyricsStage") { w.center() }
        w.setFrameAutosaveName("sikaLyricsStage")
        w.delegate = self
        w.onClose = { [weak self] in self?.settings.stageVisible = false }
        w.onFullScreenChange = { [weak self] in self?.model.isFullScreen = $0 }
        return w
    }

    /// False when the click being handled is the one that focuses the window (see
    /// `StageWindow.clickActivates`); then it also makes sure the window ends up focused.
    private func focusWindow() -> Bool {
        guard let w = window, w.clickActivates || !(NSApp.isActive && w.isKeyWindow) else { return true }
        NSApp.activate(ignoringOtherApps: true)
        w.makeKeyAndOrderFront(nil)
        return false
    }

    /// The red button: turn the setting off (which hides the window) instead of closing it directly.

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        settings.stageVisible = false
        hide()
        return false
    }


    func update(_ np: NowPlaying, songShownAt: Date?, paused: Bool) {
        if model.state != np { model.state = np }
        self.songShownAt = songShownAt
        if model.listeningPaused != paused { model.listeningPaused = paused }
        refreshIntro()
        if isVisible { loadArtwork(np.track?.artworkURL) }
    }

    private var songShownAt: Date?
    /// While the window is open: the title gives way to the lines `LyricsLeadIn.leadIn` s before the
    /// first words, a moment the engine doesn't announce (no line changes then), so check often.
    private var leadInTimer: Timer?

    private func refreshIntro() {
        let intro = LyricsLeadIn.showsTitle(model.state, position: position(), songShownAt: songShownAt)
        if model.showsIntro != intro { model.showsIntro = intro }
    }

    private func setLeadInTimer(_ on: Bool) {
        leadInTimer?.invalidate()
        leadInTimer = nil
        guard on else { return }
        let t = Timer(timeInterval: 0.1, repeats: true) { [weak self] _ in self?.refreshIntro() }
        RunLoop.main.add(t, forMode: .common)
        leadInTimer = t
    }

    /// Cover art for the background and the header, fetched only while the window is open.
    private func loadArtwork(_ url: URL?) {
        guard url != artworkURL else { return }
        artworkURL = url
        artworkTask?.cancel()
        guard let url else {
            withAnimation(.easeInOut(duration: 0.8)) { model.artwork = nil }
            return
        }
        artworkTask = URLSession.shared.dataTask(with: url) { [weak self] data, _, _ in
            let image = data.flatMap(NSImage.init(data:))
            DispatchQueue.main.async {
                guard let self, self.artworkURL == url else { return }
                withAnimation(.easeInOut(duration: 0.8)) { self.model.artwork = image }
            }
        }
        artworkTask?.resume()
    }
}

// MARK: - SwiftUI

struct LyricsStageView: View {
    @ObservedObject var model: StageModel
    @ObservedObject var settings: AppSettings
    let actions: StageActions
    @State private var controlsVisible = true
    @State private var hideControls: DispatchWorkItem?
    @State private var showAppearance = false
    @State private var showVersions = false
    /// The pointer is over the bottom bar: keep it.
    @State private var overBar = false
    @State private var popoverOpenedAt: Date?

    private var np: NowPlaying { model.sample ?? model.state }
    private var size: CGFloat { CGFloat(settings.stageFontSize) }
    private var design: Font.Design { settings.stageFontDesign.design }

    private enum Screen: Equatable { case status, intro, lyrics, plain, instrumental, noLyrics }

    private var screen: Screen {
        if model.sample == nil, model.listeningPaused { return .status }
        if np.audioLooksBlocked || np.track == nil { return .status }
        if np.isInstrumental { return .instrumental }
        guard let lyrics = np.lyrics else { return .intro }              // loading (or none found)
        if lyrics.isSynced { return (model.sample == nil && model.showsIntro) || model.forcedIntro ? .intro : .lyrics }
        if let p = lyrics.plain, !p.isEmpty { return .plain }
        return .noLyrics
    }

    var body: some View {
        ZStack {
            StageBackgroundView(model: model, settings: settings)
                .onTapGesture(count: 2, perform: actions.toggleFullScreen)
            ZStack {
                switch screen {
                case .status: status.transition(.opacity)
                case .intro: titleCard(caption: nil).transition(introRemoval)
                case .lyrics:
                    if let lyrics = np.lyrics, let first = LyricsLeadIn.firstWords(in: lyrics) {
                        let lit = LyricsLeadIn.litLine(np)
                        StageLyricsView(lines: lyrics.lines, current: lit, focus: lit ?? first, settings: settings)
                            .id("\(np.track?.id ?? "")|\(lyrics.source)")   // new song → measure and reveal again
                            .transition(.identity)                          // the rows animate themselves
                    }
                case .plain: plain.transition(.opacity)
                case .instrumental: titleCard(caption: "♪ Instrumental").transition(.opacity)
                case .noLyrics: titleCard(caption: "No lyrics found").transition(.opacity)
                }
            }
            .animation(introAnimation, value: screen)
            .animation(.easeInOut(duration: 0.4), value: np.track?.id)
            header
            controls
        }
        .ignoresSafeArea()
        .foregroundStyle(settings.stageTextColor)
        .environment(\.colorScheme, .dark)
        .onContinuousHover { _ in poke() }
        .onAppear { poke() }
    }

    // MARK: Pieces

    private var horizontal: HorizontalAlignment { settings.stageAlignment.horizontal }
    private var frameAlignment: Alignment { Alignment(horizontal: horizontal, vertical: .center) }

    private func font(_ scale: CGFloat, _ weight: Font.Weight) -> Font {
        .system(size: size * scale, weight: weight, design: design)
    }

    /// Big title, artist and artwork: shown before the lyrics start, then it gives way to the first line.
    private func titleCard(caption: String?) -> some View {
        let track = np.track
        let hint = np.lyrics?.romanizationHint ?? .none
        return VStack(alignment: horizontal, spacing: size * 0.22) {
            if let art = model.shownArtwork {
                Image(nsImage: art).resizable().aspectRatio(1, contentMode: .fill)
                    .frame(width: size * 4, height: size * 4)
                    .clipShape(RoundedRectangle(cornerRadius: size * 0.3, style: .continuous))
                    .shadow(color: .black.opacity(0.45), radius: 24, y: 10)
                    .padding(.bottom, size * 0.2)
            }
            Text(track?.title ?? "")
                .font(font(1.15, settings.stageBold ? .bold : .semibold))
            if settings.stageShowPronunciation, let t = track?.title, let r = Romanizer.romanize(t, hint: hint) {
                Text(r).font(font(0.6, .medium)).opacity(0.75)
            }
            Text([track?.artist, track?.album].compactMap { $0 }.joined(separator: " · "))
                .font(font(0.55, .medium)).opacity(0.65)
            if let caption {
                Text(caption).font(font(0.5, .semibold)).opacity(0.5).padding(.top, size * 0.3)
            }
        }
        .multilineTextAlignment(settings.stageAlignment.text)
        .lineLimit(3)
        .padding(.horizontal, sidePadding)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: frameAlignment)
    }

    private var sidePadding: CGFloat { max(40, size * 1.4) }

    @ViewBuilder private var status: some View {
        let blocked = np.audioLooksBlocked && !model.listeningPaused
        let (title, symbol): (String, String) =
            model.listeningPaused ? ("Listening paused", "music.note.slash")
            : blocked ? (np.input == .microphone ? "Sika can’t hear the microphone" : "Sika can’t hear your Mac", "speaker.slash")
            : np.status == .idle ? ("Not listening", "music.note")
            : np.isIdentifying ? ("Identifying song…", "waveform") : ("Waiting for music", "waveform")
        VStack(spacing: size * 0.35) {
            Image(systemName: symbol)
                .font(.system(size: size * 1.1, weight: .medium))
                .symbolEffect(.variableColor.iterative, isActive: np.isIdentifying && !model.listeningPaused)
                .opacity(0.8)
            Text(title).font(font(0.7, .semibold))
            if blocked {
                Button(np.input == .microphone ? "Allow Microphone Access…" : "Allow System Audio Recording…",
                       action: actions.openPrivacySettings)
                    .controlSize(.large)
            } else if !model.listeningPaused {
                Text("Play some music. Sika recognises it with Shazam.").font(font(0.4, .regular)).opacity(0.55)
            }
        }
        .multilineTextAlignment(.center)
        .padding(sidePadding)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    private var plain: some View {
        ScrollView {
            VStack(alignment: horizontal, spacing: size * 0.5) {
                Label("These lyrics aren’t synced", systemImage: "info.circle")
                    .font(font(0.4, .medium)).opacity(0.55)
                Text(np.lyrics?.plain ?? "")
                    .font(font(0.7, settings.stageBold ? .semibold : .regular))
                    .lineSpacing(size * 0.25)
                    .multilineTextAlignment(settings.stageAlignment.text)
                    .textSelection(.enabled)
            }
            .padding(.horizontal, sidePadding)
            .padding(.vertical, 110)
            .frame(maxWidth: .infinity, alignment: frameAlignment)
        }
        .scrollIndicators(.never)
    }

    /// Small title, artist and artwork in the corner while the lyrics play.
    @ViewBuilder private var header: some View {
        if settings.stageShowHeader, let t = np.track, screen != .intro, screen != .status {
            HStack(spacing: 12) {
                if let art = model.shownArtwork {
                    Image(nsImage: art).resizable().aspectRatio(1, contentMode: .fill)
                        .frame(width: 46, height: 46)
                        .clipShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
                }
                VStack(alignment: .leading, spacing: 2) {
                    Text(t.title).font(.system(size: 15, weight: .bold, design: design)).lineLimit(1)
                    Text(t.artist).font(.system(size: 13, weight: .medium, design: design)).opacity(0.65).lineLimit(1)
                }
            }
            .padding(.leading, 28)
            .padding(.top, 26)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            .opacity(np.status == .tracking ? 1 : 0.55)
            .transition(.opacity)
            .allowsHitTesting(false)
        }
    }

    /// Appearance and full screen, top-right; fade out (with the pointer, in full screen) when idle.
    /// Timing, versions, appearance and full screen in a bar at the bottom centre; it fades out
    /// (with the pointer, in full screen) when the mouse is still.
    private var controls: some View {
        HStack(spacing: 8) {
            if model.sample == nil, np.track != nil {
                controlButton("minus", "Lyrics later (−0.25 s)", actions.later)
                Text(String(format: "%+.2f s", np.lyricsOffset))
                    .font(.system(size: 12, weight: .semibold).monospacedDigit())
                    .foregroundStyle(.white.opacity(np.lyricsOffset == 0 ? 0.5 : 1))
                    .frame(minWidth: 52)
                    .help("Lyrics timing for this song")
                controlButton("plus", "Lyrics earlier (+0.25 s)", actions.earlier)
                divider
                controlButton("music.note.list", "Find another version of the lyrics") { present($showVersions) }
                    .popover(isPresented: $showVersions, arrowEdge: .top) {
                        if let track = np.track {
                            LyricsVersionsView(track: track, current: np.lyrics?.source, use: actions.useLyrics,
                                               done: { showVersions = false })
                                .frame(width: 560, height: 520)
                        }
                    }
            }
            controlButton("textformat.size", "Appearance") { present($showAppearance) }
                .popover(isPresented: $showAppearance, arrowEdge: .top) {
                    StageAppearanceForm(settings: settings, replayIntro: model.replayIntro)
                        .frame(width: 380, height: 560)
                }
            controlButton(model.isFullScreen ? "arrow.down.right.and.arrow.up.left" : "arrow.up.left.and.arrow.down.right",
                          model.isFullScreen ? "Exit Full Screen (Esc)" : "Full Screen (F)", actions.toggleFullScreen)
            controlButton("xmark", "Close the lyrics window (⌘W)", actions.close)
        }
        .padding(.horizontal, 10)
        .padding(.vertical, 7)
        .background(Capsule().fill(.black.opacity(0.35)))
        .background(Capsule().fill(.ultraThinMaterial))
        .overlay(Capsule().strokeBorder(.white.opacity(0.1)))
        .onHover { overBar = $0; poke() }
        .padding(.bottom, 24)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottom)
        .opacity(controlsVisible || showAppearance || showVersions ? 1 : 0)
        .animation(.easeOut(duration: 0.3), value: controlsVisible)
        .onChange(of: showAppearance) { _, open in poke(); reopenIfClosedAtOnce(open, $showAppearance) }
        .onChange(of: showVersions) { _, open in poke(); reopenIfClosedAtOnce(open, $showVersions) }
    }

    /// Opens a popover. When the window isn't focused yet, the click first focuses it, and that
    /// activation would close a popover opened in the same moment: focus first, open a moment later.
    private func present(_ shown: Binding<Bool>) {
        if shown.wrappedValue { popoverOpenedAt = nil; shown.wrappedValue = false; return }   // closed on purpose
        let open = { popoverOpenedAt = Date(); shown.wrappedValue = true }
        if actions.focus() { open(); return }
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.35, execute: open)
    }

    /// Safety net: a popover that closes by itself right after opening (the window's activation
    /// still settling) opens again, once.
    private func reopenIfClosedAtOnce(_ isOpen: Bool, _ shown: Binding<Bool>) {
        guard !isOpen, let t = popoverOpenedAt, Date().timeIntervalSince(t) < 0.5 else { return }
        popoverOpenedAt = nil
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.15) { shown.wrappedValue = true }
    }

    private var divider: some View {
        Rectangle().fill(.white.opacity(0.2)).frame(width: 1, height: 18).padding(.horizontal, 4)
    }

    private func controlButton(_ symbol: String, _ help: String, _ action: @escaping () -> Void) -> some View {
        Button(action: { poke(); action() }) {                     // a click counts as activity
            Image(systemName: symbol)
                .font(.system(size: 13, weight: .semibold))
                .frame(width: 30, height: 30)
                .background(Circle().fill(.white.opacity(0.14)))
                .foregroundStyle(.white)
        }
        .buttonStyle(.plain)
        .help(help)
    }

    /// The pointer moved: show the controls, hide them (and the pointer, in full screen) after a pause.
    private func poke() {
        if !controlsVisible { controlsVisible = true }
        hideControls?.cancel()
        let work = DispatchWorkItem { [model] in
            guard !showAppearance, !showVersions, !overBar else { return }   // not under the pointer
            controlsVisible = false
            if model.isFullScreen { NSCursor.setHiddenUntilMouseMoves(true) }
        }
        hideControls = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 2.5, execute: work)
    }

    // MARK: Intro animation

    /// How the title card leaves when the first line starts (the lines rise in on their own).
    private var introRemoval: AnyTransition {
        switch settings.stageIntro {
        case .rise: .asymmetric(insertion: .opacity, removal: .opacity.combined(with: .offset(y: -size * 2)))
        case .fade: .opacity
        case .zoom: .asymmetric(insertion: .opacity,
                                removal: .modifier(active: BlurFade(blur: 18, opacity: 0, scale: 1.12),
                                                   identity: BlurFade(blur: 0, opacity: 1, scale: 1)))
        case .none: .identity
        }
    }

    private var introAnimation: Animation? {
        switch settings.stageIntro {
        case .rise: .spring(response: 0.7, dampingFraction: 0.9)
        case .fade: .easeInOut(duration: 0.7)
        case .zoom: .easeOut(duration: 0.6)
        case .none: nil
        }
    }
}

struct BlurFade: ViewModifier {
    var blur: CGFloat
    var opacity: Double
    var scale: CGFloat
    func body(content: Content) -> some View {
        content.blur(radius: blur).opacity(opacity).scaleEffect(scale)
    }
}

/// Every line of the song, stacked; the current line sits at a fixed height (upper third or middle)
/// and the stack scrolls under it. Rows follow one after another (a short stagger), so a line change
/// reads as a wave. When the lyrics first appear, the rows rise / fade / zoom in from the first line down.
struct StageLyricsView: View {
    /// `--render-preview` only: ImageRenderer never runs onAppear, so start with the rows in place.
    static var startRevealed = false
    let lines: [LyricLine]
    /// The line being sung; nil in the lead-in, while the first line is on screen but not sung yet.
    let current: Int?
    /// The line held at the current-line height: the current one, else the first line with words.
    let focus: Int
    @ObservedObject var settings: AppSettings
    @State private var heights: [Int: CGFloat] = [:]
    @State private var revealed = StageLyricsView.startRevealed

    private var size: CGFloat { CGFloat(settings.stageFontSize) }
    private var spacing: CGFloat { size * CGFloat(settings.stageLineSpacing) }
    private var anchor: UnitPoint {
        switch settings.stageAlignment { case .leading: .leading; case .center: .center; case .trailing: .trailing }
    }

    var body: some View {
        GeometryReader { geo in
            let side = max(40, size * 1.4)
            let width = max(100, min(geo.size.width - side * 2, 1600))
            let tops = rowTops()
            let currentMid = tops[focus] + height(focus) / 2
            let scroll = geo.size.height * settings.stageLinePosition.fraction - currentMid
            ZStack(alignment: .topLeading) {
                ForEach(lines.indices, id: \.self) { i in
                    row(i)
                        .frame(width: width, alignment: Alignment(horizontal: settings.stageAlignment.horizontal, vertical: .top))
                        .onGeometryChange(for: CGFloat.self) { $0.size.height } action: { heights[i] = $0 }
                        .offset(x: (geo.size.width - width) / 2, y: scroll + tops[i])
                        .animation(.spring(response: 0.62, dampingFraction: 0.86).delay(scrollDelay(i)), value: focus)
                        .modifier(reveal(i))
                        .animation(revealAnimation(i), value: revealed)
                }
            }
            .frame(width: geo.size.width, height: geo.size.height, alignment: .topLeading)
        }
        .clipped()
        // Lines fade out towards the edges (and under the song title in the corner).
        .mask(LinearGradient(stops: [.init(color: .clear, location: 0), .init(color: .black, location: 0.16),
                                     .init(color: .black, location: 0.86), .init(color: .clear, location: 1)],
                             startPoint: .top, endPoint: .bottom))
        .onAppear {
            // Next runloop turn: the rows are measured first, then they animate in from there.
            if settings.stageIntro == .none { revealed = true } else { DispatchQueue.main.async { revealed = true } }
        }
    }

    private func height(_ i: Int) -> CGFloat { heights[i] ?? size * 1.25 }

    private func rowTops() -> [CGFloat] {
        var tops: [CGFloat] = []
        tops.reserveCapacity(lines.count)
        var y: CGFloat = 0
        for i in lines.indices {
            tops.append(y)
            y += height(i) + spacing
        }
        return tops
    }

    /// Lines from the current one down start moving a little later each: a wave, not a block.
    private func scrollDelay(_ i: Int) -> Double { Double(min(max(i - focus + 1, 0), 8)) * 0.035 }

    @ViewBuilder private func row(_ i: Int) -> some View {
        let line = lines[i]
        let isCurrent = i == current
        let distance = abs(i - focus)
        let upcoming = current == nil && i == focus             // the first line, about to be sung
        let weight: Font.Weight = settings.stageBold ? .bold : .semibold
        let design = settings.stageFontDesign.design
        VStack(alignment: settings.stageAlignment.horizontal, spacing: size * 0.06) {
            if settings.stageShowPronunciation, let p = line.pronunciation {
                Text(line.text).font(.system(size: size * 0.5, weight: .medium, design: design)).opacity(0.75)
                Text(p).font(.system(size: size, weight: weight, design: design))
            } else {
                Text(line.text.isEmpty ? "♪" : line.text).font(.system(size: size, weight: weight, design: design))
            }
        }
        .multilineTextAlignment(settings.stageAlignment.text)
        .fixedSize(horizontal: false, vertical: true)
        .scaleEffect(isCurrent ? 1 : 0.96, anchor: anchor)
        .opacity(isCurrent ? 1 : upcoming ? min(1, settings.stageInactiveOpacity * 1.8) : settings.stageInactiveOpacity * (i < focus ? 0.8 : 1))
        .blur(radius: settings.stageBlurInactive && !isCurrent && !upcoming ? min(CGFloat(distance), 4) * max(0.8, size / 40) : 0)
        .animation(.easeOut(duration: 0.35), value: isCurrent)
    }

    // MARK: Reveal

    /// Rows from just above the current line downwards follow one another in.
    private func revealDelay(_ i: Int) -> Double { Double(min(max(i - focus + 1, 0), 10)) * 0.07 }

    private func reveal(_ i: Int) -> RevealModifier {
        if revealed { return RevealModifier(opacity: 1, offset: 0, scale: 1, blur: 0) }
        switch settings.stageIntro {
        case .rise: return RevealModifier(opacity: 0, offset: size * 2.2, scale: 1, blur: 0)
        case .fade: return RevealModifier(opacity: 0, offset: 0, scale: 1, blur: 0)
        case .zoom: return RevealModifier(opacity: 0, offset: 0, scale: 0.82, blur: 14)
        case .none: return RevealModifier(opacity: 1, offset: 0, scale: 1, blur: 0)
        }
    }

    private func revealAnimation(_ i: Int) -> Animation? {
        switch settings.stageIntro {
        case .rise: .spring(response: 0.85, dampingFraction: 0.84).delay(0.15 + revealDelay(i))
        case .fade: .easeInOut(duration: 0.9).delay(0.1 + revealDelay(i) * 0.7)
        case .zoom: .spring(response: 0.75, dampingFraction: 0.86).delay(0.1 + revealDelay(i))
        case .none: nil
        }
    }
}

struct RevealModifier: ViewModifier {
    var opacity: Double
    var offset: CGFloat
    var scale: CGFloat
    var blur: CGFloat
    func body(content: Content) -> some View {
        content.scaleEffect(scale).blur(radius: blur).offset(y: offset).opacity(opacity)
    }
}

/// Blurred cover art, a gradient or a plain colour, darkened so the text stays readable.
struct StageBackgroundView: View {
    @ObservedObject var model: StageModel
    @ObservedObject var settings: AppSettings

    var body: some View {
        ZStack {
            Color.black
            switch settings.stageBackground {
            case .artwork:
                gradient
                if let art = model.shownArtwork {
                    Color.clear.overlay(
                        Image(nsImage: art).resizable().interpolation(.medium).aspectRatio(contentMode: .fill)
                            .scaleEffect(1.35)
                            .blur(radius: 70, opaque: true)
                            .saturation(1.4)
                    )
                    .id(ObjectIdentifier(art))
                    .transition(.opacity)
                }
            case .gradient: gradient
            case .solid: settings.stageBackgroundColor
            }
            Color.black.opacity(settings.stageBackgroundDim)
        }
        .clipped()
        .contentShape(Rectangle())
    }

    private var gradient: some View {
        let c = settings.stageBackgroundColor
        return ZStack {
            LinearGradient(colors: [c, c.opacity(0.35)], startPoint: .topLeading, endPoint: .bottomTrailing)
            RadialGradient(colors: [c.opacity(0.9), .clear], center: .init(x: 0.85, y: 0.15), startRadius: 0, endRadius: 700)
                .blendMode(.screen)
        }
    }
}

// MARK: - Appearance (Settings tab and the popover in the window)

struct StageAppearanceForm: View {
    @ObservedObject var settings: AppSettings
    /// Plays the title-card → first line animation again (only in the window's popover).
    var replayIntro: (() -> Void)?

    var body: some View {
        Form {
            Section("Text") {
                LabeledContent("Size") {
                    HStack {
                        Slider(value: $settings.stageFontSize, in: 20...120, step: 1)
                        Text("\(Int(settings.stageFontSize)) pt").monospacedDigit().frame(width: 48, alignment: .trailing)
                    }
                }
                Picker("Font", selection: $settings.stageFontDesign) {
                    ForEach(AppSettings.PanelFontDesign.allCases) { Text($0.label).tag($0) }
                }
                .pickerStyle(.segmented)
                Toggle("Bold", isOn: $settings.stageBold)
                Picker("Alignment", selection: $settings.stageAlignment) {
                    ForEach(AppSettings.PanelAlignment.allCases) { Text($0.label).tag($0) }
                }
                .pickerStyle(.segmented)
                LabeledContent("Line spacing") {
                    Slider(value: $settings.stageLineSpacing, in: 0.15...1.5)
                }
                ColorPicker("Text colour", selection: $settings.stageTextColor, supportsOpacity: false)
                Toggle("Pronunciation for Japanese / Korean / Chinese", isOn: $settings.stageShowPronunciation)
            }
            Section("Lines") {
                Picker("Current line", selection: $settings.stageLinePosition) {
                    ForEach(AppSettings.StageLinePosition.allCases) { Text($0.label).tag($0) }
                }
                .pickerStyle(.segmented)
                LabeledContent("Other lines") {
                    HStack {
                        Slider(value: $settings.stageInactiveOpacity, in: 0.1...0.8)
                        Text("\(Int(settings.stageInactiveOpacity * 100))%").monospacedDigit().frame(width: 40, alignment: .trailing)
                    }
                }
                Toggle("Blur the other lines", isOn: $settings.stageBlurInactive)
                Toggle("Song title and artwork in the corner", isOn: $settings.stageShowHeader)
            }
            Section("Background") {
                Picker("Style", selection: $settings.stageBackground) {
                    ForEach(AppSettings.StageBackground.allCases) { Text($0.label).tag($0) }
                }
                .pickerStyle(.segmented)
                ColorPicker(settings.stageBackground == .artwork ? "Colour (without artwork)" : "Colour",
                            selection: $settings.stageBackgroundColor, supportsOpacity: false)
                LabeledContent("Darken") {
                    HStack {
                        Slider(value: $settings.stageBackgroundDim, in: 0...0.9)
                        Text("\(Int(settings.stageBackgroundDim * 100))%").monospacedDigit().frame(width: 40, alignment: .trailing)
                    }
                }
            }
            Section {
                Picker("Intro", selection: $settings.stageIntro) {
                    ForEach(AppSettings.StageIntro.allCases) { Text($0.label).tag($0) }
                }
                .pickerStyle(.segmented)
                if let replayIntro {
                    Button("Replay", action: replayIntro).disabled(settings.stageIntro == .none)
                }
            } header: {
                Text("Animation")
            } footer: {
                Text("How the song title turns into the first line of the lyrics. A new choice plays at once in the open lyrics window; with no song playing, sample lyrics show it.")
                    .font(.caption).foregroundStyle(.secondary)
            }
            Section {
                Button("Reset Appearance") { settings.resetStageAppearance() }
            }
        }
        .formStyle(.grouped)
    }
}
