import AppKit
import SikaCore
import SwiftUI

/// What the panel's buttons do (wired by AppDelegate).
struct PanelActions {
    var reidentify: () -> Void
    var earlier: () -> Void
    var later: () -> Void
    var hide: () -> Void
    var openPrivacySettings: () -> Void
    var openSettings: () -> Void = {}
    var openLyricsWindow: () -> Void = {}
    var findVersions: () -> Void = {}
}

final class PanelModel: ObservableObject {
    @Published var content: PanelContent?
    @Published var hovering = false
}

/// Floating, non-activating panel: on all Spaces and over full-screen apps, never takes focus.
final class LyricsPanel: NSPanel {
    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }

    /// Stay exactly where the user put it. AppKit would push the panel above the Dock / menu bar
    /// when restoring it, and the autosave would then overwrite the user's spot with that.
    override func constrainFrameRect(_ frameRect: NSRect, to screen: NSScreen?) -> NSRect { frameRect }
}

/// Owns the panel window and decides when it's on screen.
final class LyricsPanelController {
    let model = PanelModel()
    private let settings: AppSettings
    private let panel: LyricsPanel
    private var shown = false

    init(settings: AppSettings, actions: PanelActions) {
        self.settings = settings
        panel = LyricsPanel(contentRect: NSRect(x: 0, y: 0, width: 760, height: 150),
                            styleMask: [.borderless, .nonactivatingPanel, .resizable],
                            backing: .buffered, defer: false)
        panel.level = .floating
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = false
        panel.hidesOnDeactivate = false
        panel.isMovableByWindowBackground = true
        panel.acceptsMouseMovedEvents = true
        panel.minSize = NSSize(width: 280, height: 64)
        panel.isReleasedWhenClosed = false

        let container = PanelContainerView(model: model)
        let lyrics = FirstClickHostingView(rootView: LyricsPanelView(model: model, settings: settings, actions: actions))
        let controls = FirstClickHostingView(rootView: PanelControlsView(model: model, settings: settings, actions: actions))
        let mouse = PanelMouseView()
        // Clicks go through to the buttons (when shown) and to the permission button; everywhere else drags.
        mouse.passThrough = { [weak model, weak controls, weak settings] point in
            guard let model else { return false }
            if model.content?.needsPermission == true { return true }
            guard let controls, settings?.panelShowControls == true, model.hovering else { return false }
            return controls.frame.insetBy(dx: -4, dy: -4).contains(point)
        }
        container.install(lyrics: lyrics, controls: controls, mouse: mouse)
        panel.contentView = container

        // Remember where the user put it and how big; default: bottom centre of the main screen.
        // A saved frame that's no longer visible on any screen (display unplugged) falls back to the default.
        if let saved = Self.savedFrame(), NSScreen.screens.contains(where: {
            let visible = $0.frame.intersection(saved)
            return visible.width >= 80 && visible.height >= 40
        }) {
            panel.setFrame(saved, display: false)
        } else if let screen = NSScreen.main {
            let f = screen.visibleFrame
            panel.setFrame(NSRect(x: f.midX - 380, y: f.minY + 80, width: 760, height: 150), display: false)
        }
        for name in [NSWindow.didMoveNotification, NSWindow.didResizeNotification] {
            NotificationCenter.default.addObserver(forName: name, object: panel, queue: .main) { [weak panel] _ in
                guard let panel else { return }
                UserDefaults.standard.set(NSStringFromRect(panel.frame), forKey: Self.frameKey)
            }
        }
        applySettings()
    }

    /// Saved by hand instead of with a frame autosave name: AppKit's restore nudges the panel
    /// above the Dock, and the autosave then overwrites the user's spot with the nudged one.
    private static let frameKey = "lyricsPanelFrame"

    private static func savedFrame() -> NSRect? {
        let d = UserDefaults.standard
        if let s = d.string(forKey: frameKey) {
            let r = NSRectFromString(s)
            return r.width > 0 && r.height > 0 ? r : nil
        }
        // Builds up to 0.9.9 used the autosave "x y w h screenX screenY screenW screenH".
        let old = (d.string(forKey: "NSWindow Frame sikaLyricsPanel") ?? "").split(separator: " ").compactMap { Double($0) }
        guard old.count >= 4, old[2] > 0, old[3] > 0 else { return nil }
        return NSRect(x: old[0], y: old[1], width: old[2], height: old[3])
    }

    func applySettings() {
        panel.ignoresMouseEvents = settings.panelClickThrough
        refreshVisibility()
    }

    func update(_ content: PanelContent?) {
        guard content != model.content else { return }
        if content?.animationKey != model.content?.animationKey {
            withAnimation(.easeOut(duration: 0.25)) { model.content = content }        // title ↔ lyrics ↔ status
        } else {
            withAnimation(.spring(response: 0.5, dampingFraction: 0.86)) { model.content = content }  // line scroll
        }
        refreshVisibility()
    }

    private func refreshVisibility() {
        let c = model.content
        let hiddenForPause = settings.panelHideWhenPaused && c?.dimmed == true && c?.style != .status
        setShown(settings.panelVisible && c != nil && !hiddenForPause)
    }

    private func setShown(_ on: Bool) {
        guard on != shown else { return }
        shown = on
        if on {
            panel.alphaValue = 0
            panel.orderFrontRegardless()
            NSAnimationContext.runAnimationGroup { $0.duration = 0.25; panel.animator().alphaValue = 1 }
        } else {
            NSAnimationContext.runAnimationGroup({ $0.duration = 0.4; panel.animator().alphaValue = 0 }) { [weak self] in
                guard let self, !self.shown else { return }
                self.panel.orderOut(nil)
            }
        }
    }
}

// MARK: - AppKit plumbing

/// The panel never becomes key, so every click is a "first click"; accept it instead of ignoring it.
final class FirstClickHostingView<Content: View>: NSHostingView<Content> {
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
}

/// Hosts the lyrics (fills the panel), the hover controls (top-right) and the resize edges (on top).
/// Tracks hover itself (.activeAlways) because the panel never becomes key.
final class PanelContainerView: NSView {
    private let model: PanelModel
    private var tracking: NSTrackingArea?

    init(model: PanelModel) {
        self.model = model
        super.init(frame: .zero)
    }
    required init?(coder: NSCoder) { fatalError() }

    func install(lyrics: NSView, controls: NSView, mouse resizer: NSView) {
        for v in [lyrics, controls, resizer] { v.translatesAutoresizingMaskIntoConstraints = false; addSubview(v) }
        NSLayoutConstraint.activate([
            lyrics.leadingAnchor.constraint(equalTo: leadingAnchor),
            lyrics.trailingAnchor.constraint(equalTo: trailingAnchor),
            lyrics.topAnchor.constraint(equalTo: topAnchor),
            lyrics.bottomAnchor.constraint(equalTo: bottomAnchor),
            controls.topAnchor.constraint(equalTo: topAnchor, constant: 8),
            controls.trailingAnchor.constraint(equalTo: trailingAnchor, constant: -10),
            resizer.leadingAnchor.constraint(equalTo: leadingAnchor),
            resizer.trailingAnchor.constraint(equalTo: trailingAnchor),
            resizer.topAnchor.constraint(equalTo: topAnchor),
            resizer.bottomAnchor.constraint(equalTo: bottomAnchor),
        ])
    }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        if let tracking { removeTrackingArea(tracking) }
        let t = NSTrackingArea(rect: .zero, options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect],
                               owner: self, userInfo: nil)
        addTrackingArea(t)
        tracking = t
    }

    override func mouseEntered(with event: NSEvent) { withAnimation(.easeOut(duration: 0.15)) { model.hovering = true } }
    override func mouseExited(with event: NSEvent) { withAnimation(.easeOut(duration: 0.3)) { model.hovering = false } }
}

/// All mouse handling for the borderless panel, on top of everything:
/// - edges and the bottom-right grip → resize (macOS gives borderless windows no resize edges);
/// - anywhere else → move the panel (native `performDrag`);
/// - except where `passThrough` says a button should get the click.
final class PanelMouseView: NSView {
    var passThrough: (NSPoint) -> Bool = { _ in false }

    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
    override var mouseDownCanMoveWindow: Bool { false }      // we move it ourselves
    private struct Edges: OptionSet {
        let rawValue: Int
        static let left = Edges(rawValue: 1), right = Edges(rawValue: 2)
        static let top = Edges(rawValue: 4), bottom = Edges(rawValue: 8)
    }

    private let band: CGFloat = 7
    private let corner: CGFloat = 22           // bigger target at the bottom-right grip
    private var dragEdges: Edges = []
    private var startFrame = NSRect.zero
    private var startMouse = NSPoint.zero
    private var tracking: NSTrackingArea?

    private func edges(at p: NSPoint) -> Edges {
        var e: Edges = []
        if p.x <= band { e.insert(.left) }
        if p.x >= bounds.width - band { e.insert(.right) }
        if p.y <= band { e.insert(.bottom) }                 // AppKit: y grows upwards
        if p.y >= bounds.height - band { e.insert(.top) }
        if p.x >= bounds.width - corner && p.y <= corner { e = [.right, .bottom] }
        return e
    }

    override func hitTest(_ point: NSPoint) -> NSView? {
        guard let sv = superview else { return nil }
        let p = convert(point, from: sv)
        guard bounds.contains(p) else { return nil }
        if !edges(at: p).isEmpty { return self }              // resize wins, even over buttons
        return passThrough(point) ? nil : self               // `point` is in the container's coordinates
    }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        if let tracking { removeTrackingArea(tracking) }
        let t = NSTrackingArea(rect: .zero, options: [.mouseMoved, .mouseEnteredAndExited, .activeAlways, .inVisibleRect],
                               owner: self, userInfo: nil)
        addTrackingArea(t)
        tracking = t
    }

    override func mouseMoved(with event: NSEvent) { cursor(for: edges(at: convert(event.locationInWindow, from: nil))).set() }
    override func mouseExited(with event: NSEvent) { if dragEdges.isEmpty { NSCursor.arrow.set() } }

    private func cursor(for e: Edges) -> NSCursor {
        if #available(macOS 15.0, *) {
            let pos: NSCursor.FrameResizePosition? = switch e {
                case [.left]: .left
                case [.right]: .right
                case [.top]: .top
                case [.bottom]: .bottom
                case [.left, .top]: .topLeft
                case [.right, .top]: .topRight
                case [.left, .bottom]: .bottomLeft
                case [.right, .bottom]: .bottomRight
                default: nil
            }
            if let pos { return NSCursor.frameResize(position: pos, directions: .all) }
            return .arrow
        }
        if e.contains(.left) || e.contains(.right) { return .resizeLeftRight }
        if e.contains(.top) || e.contains(.bottom) { return .resizeUpDown }
        return .arrow
    }

    override func mouseDown(with event: NSEvent) {
        guard let window else { return }
        dragEdges = edges(at: convert(event.locationInWindow, from: nil))
        if dragEdges.isEmpty {
            // Move: AppKit runs the drag (snapping, screen edges) until the mouse goes up.
            window.performDrag(with: event)
            return
        }
        startFrame = window.frame
        startMouse = NSEvent.mouseLocation
    }

    override func mouseDragged(with event: NSEvent) {
        guard let window, !dragEdges.isEmpty else { return }
        let now = NSEvent.mouseLocation
        let dx = now.x - startMouse.x, dy = now.y - startMouse.y
        let minW = window.minSize.width, minH = window.minSize.height
        var f = startFrame
        if dragEdges.contains(.right) { f.size.width = max(minW, startFrame.width + dx) }
        if dragEdges.contains(.left) {
            f.size.width = max(minW, startFrame.width - dx)
            f.origin.x = startFrame.maxX - f.width
        }
        if dragEdges.contains(.top) { f.size.height = max(minH, startFrame.height + dy) }
        if dragEdges.contains(.bottom) {
            f.size.height = max(minH, startFrame.height - dy)
            f.origin.y = startFrame.maxY - f.height
        }
        window.setFrame(f, display: true)
    }

    override func mouseUp(with event: NSEvent) {
        dragEdges = []
    }
}

struct VisualEffectBackground: NSViewRepresentable {
    func makeNSView(context: Context) -> NSVisualEffectView {
        let v = NSVisualEffectView()
        v.material = .hudWindow
        v.blendingMode = .behindWindow
        v.state = .active
        return v
    }
    func updateNSView(_ nsView: NSVisualEffectView, context: Context) {}
}

// MARK: - SwiftUI

struct LyricsPanelView: View {
    @ObservedObject var model: PanelModel
    @ObservedObject var settings: AppSettings
    let actions: PanelActions

    var body: some View {
        ZStack {
            PanelBackgroundView(settings: settings)
            if let c = model.content {
                content(c)
                    .id(c.animationKey)
                    .transition(.asymmetric(insertion: .opacity.combined(with: .offset(y: 8)),
                                            removal: .opacity.combined(with: .offset(y: -8))))
            }
            // Resize grip hint (the actual resizing is PanelMouseView, on top).
            if settings.panelShowControls {
                Image(systemName: "arrow.up.left.and.arrow.down.right")
                    .font(.system(size: 10, weight: .bold))
                    .foregroundStyle(.white.opacity(0.7))
                    .padding(7)
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottomTrailing)
                    .opacity(model.hovering ? 1 : 0)
                    .allowsHitTesting(false)
            }
        }
        .clipShape(RoundedRectangle(cornerRadius: 18, style: .continuous))
        .opacity(model.content?.dimmed == true ? 0.55 : 1)
    }

    private var size: CGFloat { CGFloat(settings.panelFontSize) }
    private var design: Font.Design { settings.panelFontDesign.design }
    /// With little or no background, a shadow keeps text readable on any wallpaper.
    private var shadow: Color {
        settings.panelBackground == .none || settings.panelBackgroundOpacity < 0.25 ? .black.opacity(0.8) : .clear
    }

    @ViewBuilder private func content(_ c: PanelContent) -> some View {
        VStack(alignment: settings.panelAlignment.horizontal, spacing: size * 0.18) {
            switch c.style {
            case .lyric:
                ScrollingLyricsView(lines: c.lines, settings: settings)
            case .title:
                Text(c.primary)
                    .font(.system(size: size * 0.85, weight: settings.panelBold ? .bold : .medium, design: design))
                    .foregroundStyle(settings.panelTextColor)
                    .lineLimit(2)
                if let s = c.secondary, !s.isEmpty {
                    Text(s)
                        .font(.system(size: size * 0.55, weight: .medium, design: design))
                        .foregroundStyle(settings.panelSecondaryColor)
                        .lineLimit(2)
                }
                if let n = c.next {
                    Text(n)
                        .font(.system(size: size * 0.55, weight: .regular, design: design))
                        .foregroundStyle(settings.panelSecondaryColor.opacity(0.6))
                        .lineLimit(1)
                }
            case .status:
                Label(c.primary, systemImage: c.needsPermission ? "speaker.slash" : "waveform")
                    .font(.system(size: size * 0.6, weight: .semibold, design: design))
                    .foregroundStyle(settings.panelTextColor.opacity(0.9))
                if let s = c.secondary {
                    if c.needsPermission {
                        Button(s, action: actions.openPrivacySettings).controlSize(.large)
                    } else {
                        Text(s).font(.system(size: size * 0.45)).foregroundStyle(settings.panelSecondaryColor)
                    }
                }
            }
        }
        .multilineTextAlignment(settings.panelAlignment.text)
        .minimumScaleFactor(0.5)
        .shadow(color: shadow, radius: 3, x: 0, y: 1)
        .padding(.horizontal, 24)
        .padding(.vertical, 12)
        .frame(maxWidth: .infinity, maxHeight: .infinity,
               alignment: Alignment(horizontal: settings.panelAlignment.horizontal, vertical: .center))
    }
}

/// Blur / solid / none, tinted with the chosen colour at the chosen transparency.
struct PanelBackgroundView: View {
    @ObservedObject var settings: AppSettings
    var body: some View {
        let o = settings.panelBackgroundOpacity
        switch settings.panelBackground {
        case .blur:
            ZStack {
                VisualEffectBackground().opacity(min(1, o * 1.6))
                settings.panelBackgroundColor.opacity(o * 0.45)
            }
        case .solid:
            settings.panelBackgroundColor.opacity(o)
        case .none:
            Color.clear
        }
    }
}

/// Karaoke-style scrolling: each line keeps its identity (its index in the song) while its role
/// changes, so on a line change the next line slides up and grows into the current slot, the old
/// line slides up and fades out, and a new next line fades in from below.
///
/// A line with a pronunciation (romanised Japanese / Korean / Chinese) reads as the pronunciation,
/// large, with the original script small above it, on every line (current and next alike).
struct ScrollingLyricsView: View {
    let lines: [PanelLine]
    @ObservedObject var settings: AppSettings

    private var size: CGFloat { CGFloat(settings.panelFontSize) }
    /// Next/previous lines are drawn at full size and scaled down, so the size change animates smoothly.
    private let smallScale: CGFloat = 0.6
    // Vertical layout (all relative to the current line's centre), in full-size points:
    private var mainHeight: CGFloat { size * 1.24 }                      // one full-size line
    private var scriptScale: CGFloat { 0.6 }                             // original script above a pronunciation
    private var scriptHeight: CGFloat { size * scriptScale * 1.24 }
    private var scriptGap: CGFloat { size * 0.04 }
    private var gap: CGFloat { size * 0.28 }

    /// Half the full-size height of a line's block (script + pronunciation, or just the line).
    private func half(_ line: PanelLine) -> CGFloat {
        (line.pronunciation == nil ? mainHeight : scriptHeight + scriptGap + mainHeight) / 2
    }
    private var current: PanelLine? { lines.first { $0.role == .current } }
    private var next: PanelLine? { lines.first { $0.role == .next } }
    private var currentHalf: CGFloat { current.map(half) ?? mainHeight / 2 }
    private var nextOffset: CGFloat { currentHalf + gap + (next.map(half) ?? mainHeight / 2) * smallScale }
    private var anchor: UnitPoint {
        switch settings.panelAlignment { case .leading: .leading; case .center: .center; case .trailing: .trailing }
    }
    private var horizontal: Alignment {
        Alignment(horizontal: settings.panelAlignment.horizontal, vertical: .center)
    }

    var body: some View {
        ZStack {
            ForEach(lines) { line in
                lineView(line)
                    .scaleEffect(line.role == .current ? 1 : smallScale, anchor: anchor)
                    .opacity(opacity(line.role))
                    .offset(y: offset(line))
                    .transition(.asymmetric(
                        insertion: .opacity.combined(with: .offset(y: nextOffset * 0.6)),   // new next line rises in
                        removal: .opacity.combined(with: .offset(y: -nextOffset * 0.6))))   // old line drifts away
            }
        }
        // Centre the visible block (current line [+ next line]) in the panel.
        .offset(y: -centreShift)
        .frame(maxWidth: .infinity)
    }

    /// Midpoint between the top of the current line and the bottom of the lowest visible line.
    private var centreShift: CGFloat {
        let bottom = next.map { nextOffset + half($0) * smallScale } ?? currentHalf
        return (bottom - currentHalf) / 2
    }

    private func offset(_ line: PanelLine) -> CGFloat {
        switch line.role {
        case .previous: return -(currentHalf + gap + half(line) * smallScale)
        case .current: return 0
        case .next: return nextOffset
        }
    }

    private func opacity(_ role: PanelLine.Role) -> Double {
        switch role {
        case .previous: return 0
        case .current: return 1
        case .next: return 0.75
        }
    }

    @ViewBuilder private func lineView(_ line: PanelLine) -> some View {
        let design = settings.panelFontDesign.design
        let main = line.role == .current ? settings.panelTextColor : settings.panelSecondaryColor
        if let p = line.pronunciation {
            VStack(alignment: settings.panelAlignment.horizontal, spacing: scriptGap) {
                Text(line.text)
                    .font(.system(size: size * scriptScale, weight: .medium, design: design))
                    .foregroundStyle(settings.panelSecondaryColor)
                    .lineLimit(1)
                    .minimumScaleFactor(0.5)
                    .frame(maxWidth: .infinity, minHeight: scriptHeight, maxHeight: scriptHeight, alignment: horizontal)
                Text(p)
                    .font(.system(size: size, weight: settings.panelBold ? .bold : .medium, design: design))
                    .foregroundStyle(main)
                    .lineLimit(1)
                    .minimumScaleFactor(0.45)
                    .frame(maxWidth: .infinity, minHeight: mainHeight, maxHeight: mainHeight, alignment: horizontal)
            }
        } else {
            Text(line.text)
                .font(.system(size: size, weight: settings.panelBold ? .bold : .medium, design: design))
                .foregroundStyle(main)
                .lineLimit(1)
                .minimumScaleFactor(0.45)
                .frame(maxWidth: .infinity, minHeight: mainHeight, maxHeight: mainHeight, alignment: horizontal)
        }
    }
}

/// Small buttons that appear while the pointer is over the panel (can be turned off in Settings).
struct PanelControlsView: View {
    @ObservedObject var model: PanelModel
    @ObservedObject var settings: AppSettings
    let actions: PanelActions

    private var visible: Bool { model.hovering && settings.panelShowControls }

    var body: some View {
        HStack(spacing: 6) {
            button("arrow.clockwise", "Re-identify song", actions.reidentify)
            button("minus", "Lyrics later (−0.25 s)", actions.later)
            button("plus", "Lyrics earlier (+0.25 s)", actions.earlier)
            button("text.alignleft", "Show all lyrics", actions.openLyricsWindow)
            button("music.note.list", "Find another version of the lyrics", actions.findVersions)
            button("gearshape", "Panel appearance…", actions.openSettings)
            button("xmark", "Hide panel", actions.hide)
        }
        .opacity(visible ? 1 : 0)
        .allowsHitTesting(visible)
    }

    private func button(_ symbol: String, _ help: String, _ action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 11, weight: .bold))
                .frame(width: 24, height: 24)
                .background(Circle().fill(.black.opacity(0.45)))
                .foregroundStyle(.white)
        }
        .buttonStyle(.plain)
        .help(help)
    }
}
