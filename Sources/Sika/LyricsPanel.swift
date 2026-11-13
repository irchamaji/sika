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
}

final class PanelModel: ObservableObject {
    @Published var content: PanelContent?
    @Published var hovering = false
}

/// Floating, non-activating panel: on all Spaces and over full-screen apps, never takes focus.
final class LyricsPanel: NSPanel {
    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }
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
        panel.minSize = NSSize(width: 320, height: 70)
        panel.isReleasedWhenClosed = false

        let container = PanelContainerView(model: model)
        let lyrics = DraggableHostingView(rootView: LyricsPanelView(model: model, settings: settings, actions: actions))
        let controls = NSHostingView(rootView: PanelControlsView(model: model, actions: actions))
        container.install(lyrics: lyrics, controls: controls)
        panel.contentView = container

        // Remember where the user put it; default: bottom centre of the main screen.
        if !panel.setFrameUsingName("sikaLyricsPanel"), let screen = NSScreen.main {
            let f = screen.visibleFrame
            panel.setFrame(NSRect(x: f.midX - 380, y: f.minY + 80, width: 760, height: 150), display: false)
        }
        panel.setFrameAutosaveName("sikaLyricsPanel")
        applySettings()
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

/// Lets you drag the panel by its lyrics.
final class DraggableHostingView<Content: View>: NSHostingView<Content> {
    override var mouseDownCanMoveWindow: Bool { true }
}

/// Hosts the lyrics (fills the panel) and the hover controls (top-right, on top).
/// Tracks hover itself (.activeAlways) because the panel never becomes key.
final class PanelContainerView: NSView {
    private let model: PanelModel
    private var tracking: NSTrackingArea?

    init(model: PanelModel) {
        self.model = model
        super.init(frame: .zero)
    }
    required init?(coder: NSCoder) { fatalError() }

    func install(lyrics: NSView, controls: NSView) {
        for v in [lyrics, controls] { v.translatesAutoresizingMaskIntoConstraints = false; addSubview(v) }
        NSLayoutConstraint.activate([
            lyrics.leadingAnchor.constraint(equalTo: leadingAnchor),
            lyrics.trailingAnchor.constraint(equalTo: trailingAnchor),
            lyrics.topAnchor.constraint(equalTo: topAnchor),
            lyrics.bottomAnchor.constraint(equalTo: bottomAnchor),
            controls.topAnchor.constraint(equalTo: topAnchor, constant: 6),
            controls.trailingAnchor.constraint(equalTo: trailingAnchor, constant: -8),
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
            background
            if let c = model.content {
                content(c)
                    .id(c.animationKey)
                    .transition(.asymmetric(insertion: .opacity.combined(with: .offset(y: 8)),
                                            removal: .opacity.combined(with: .offset(y: -8))))
            }
        }
        .clipShape(RoundedRectangle(cornerRadius: 18, style: .continuous))
        .opacity(model.content?.dimmed == true ? 0.55 : 1)
    }

    @ViewBuilder private var background: some View {
        switch settings.panelBackground {
        case .blur: VisualEffectBackground()
        case .solid: Color.black.opacity(0.7)
        case .none: Color.clear
        }
    }

    private var size: CGFloat { CGFloat(settings.panelFontSize) }
    /// Without a background, a shadow keeps text readable on any wallpaper.
    private var shadow: Color { settings.panelBackground == .none ? .black.opacity(0.8) : .clear }

    @ViewBuilder private func content(_ c: PanelContent) -> some View {
        VStack(alignment: settings.panelAlignment.horizontal, spacing: size * 0.18) {
            switch c.style {
            case .lyric:
                ScrollingLyricsView(lines: c.lines, settings: settings)
            case .title:
                Text(c.primary)
                    .font(.system(size: c.style == .title ? size * 0.85 : size,
                                  weight: settings.panelBold ? .bold : .medium, design: .rounded))
                    .foregroundStyle(settings.panelTextColor)
                    .lineLimit(2)
                if let s = c.secondary, !s.isEmpty {
                    Text(s)
                        .font(.system(size: size * 0.55, weight: .medium, design: .rounded))
                        .foregroundStyle(settings.panelTextColor.opacity(0.8))
                        .lineLimit(2)
                }
                if let n = c.next {
                    Text(n)
                        .font(.system(size: size * 0.55, weight: .regular, design: .rounded))
                        .foregroundStyle(settings.panelTextColor.opacity(0.45))
                        .lineLimit(1)
                }
            case .status:
                Label(c.primary, systemImage: c.needsPermission ? "speaker.slash" : "waveform")
                    .font(.system(size: size * 0.6, weight: .semibold, design: .rounded))
                    .foregroundStyle(settings.panelTextColor.opacity(0.85))
                if let s = c.secondary {
                    if c.needsPermission {
                        Button(s, action: actions.openPrivacySettings).controlSize(.large)
                    } else {
                        Text(s).font(.system(size: size * 0.45)).foregroundStyle(settings.panelTextColor.opacity(0.6))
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

/// Karaoke-style scrolling: each line keeps its identity (its index in the song) while its role
/// changes, so on a line change the next line slides up and grows into the current slot, the old
/// line slides up and fades out, and a new next line fades in from below.
struct ScrollingLyricsView: View {
    let lines: [PanelLine]
    @ObservedObject var settings: AppSettings

    private var size: CGFloat { CGFloat(settings.panelFontSize) }
    /// Next/previous lines are drawn at full size and scaled down, so the size change animates smoothly.
    private let smallScale: CGFloat = 0.6
    private var hasPronunciation: Bool { lines.first { $0.role == .current }?.pronunciation != nil }
    // Vertical layout (all relative to the current line's centre):
    private var currentHalf: CGFloat { size * 0.62 }                      // half a full-size line
    private var pronunciationBlock: CGFloat { hasPronunciation ? size * 0.85 : 0 }
    private var gap: CGFloat { size * 0.28 }
    private var nextHalf: CGFloat { size * 0.62 * smallScale }
    private var nextOffset: CGFloat { currentHalf + pronunciationBlock + gap + nextHalf }
    private var previousOffset: CGFloat { -(currentHalf + gap + nextHalf) }
    private var step: CGFloat { nextOffset }
    private var anchor: UnitPoint {
        switch settings.panelAlignment { case .leading: .leading; case .center: .center; case .trailing: .trailing }
    }

    var body: some View {
        ZStack {
            ForEach(lines) { line in
                lineView(line)
                    .scaleEffect(line.role == .current ? 1 : smallScale, anchor: anchor)
                    .opacity(opacity(line.role))
                    .offset(y: offset(line.role))
                    .transition(.asymmetric(
                        insertion: .opacity.combined(with: .offset(y: step * 0.6)),   // new next line rises in
                        removal: .opacity.combined(with: .offset(y: -step * 0.6))))   // old line drifts away
            }
        }
        // Centre the visible block (current line [+ pronunciation] [+ next line]) in the panel.
        .offset(y: -centreShift)
        .frame(maxWidth: .infinity)
    }

    /// Half the distance between the top of the current line and the bottom of the lowest visible thing.
    private var centreShift: CGFloat {
        let bottom = lines.contains { $0.role == .next } ? nextOffset + nextHalf : currentHalf + pronunciationBlock
        return (bottom - currentHalf) / 2
    }

    private func offset(_ role: PanelLine.Role) -> CGFloat {
        switch role {
        case .previous: return previousOffset
        case .current: return 0
        case .next: return nextOffset
        }
    }

    private func opacity(_ role: PanelLine.Role) -> Double {
        switch role {
        case .previous: return 0
        case .current: return 1
        case .next: return 0.5
        }
    }

    private func lineView(_ line: PanelLine) -> some View {
        Text(line.text)
            .font(.system(size: size, weight: settings.panelBold ? .bold : .medium, design: .rounded))
            .foregroundStyle(settings.panelTextColor)
            .lineLimit(1)
            .minimumScaleFactor(0.45)
            .frame(maxWidth: .infinity, alignment: Alignment(horizontal: settings.panelAlignment.horizontal, vertical: .center))
            // Pronunciation hangs under the line without affecting its layout, and only shows when current.
            .overlay(alignment: Alignment(horizontal: settings.panelAlignment.horizontal, vertical: .bottom)) {
                if let p = line.pronunciation {
                    Text(p)
                        .font(.system(size: size * 0.55, weight: .medium, design: .rounded))
                        .foregroundStyle(settings.panelTextColor.opacity(0.8))
                        .lineLimit(1)
                        .minimumScaleFactor(0.5)
                        .offset(y: size * 0.78)
                        .opacity(line.role == .current ? 1 : 0)
                }
            }
    }
}

/// Small buttons that appear while the pointer is over the panel.
struct PanelControlsView: View {
    @ObservedObject var model: PanelModel
    let actions: PanelActions

    var body: some View {
        HStack(spacing: 6) {
            button("arrow.clockwise", "Re-identify song", actions.reidentify)
            button("minus", "Lyrics later (−0.25 s)", actions.later)
            button("plus", "Lyrics earlier (+0.25 s)", actions.earlier)
            button("xmark", "Hide panel", actions.hide)
        }
        .opacity(model.hovering ? 1 : 0)
        .allowsHitTesting(model.hovering)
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
