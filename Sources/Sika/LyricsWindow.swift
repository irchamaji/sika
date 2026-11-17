import AppKit
import SikaCore
import SwiftUI

/// What the lyrics window can ask the engine to do (wired by AppDelegate).
struct LyricsWindowActions {
    var syncToLine: (Int) -> Void
    var setOffset: (Double) -> Void
    var useLyrics: (Lyrics) -> Void
    var reload: () -> Void
    var setInstrumental: (Bool) -> Void
    var reidentify: () -> Void
}

final class LyricsWindowModel: ObservableObject {
    @Published var state = NowPlaying()
    /// Song position, refreshed a few times a second while the window is open.
    @Published var position: Double = 0
}

/// The full-lyrics window: every line, auto-scroll, click-to-sync, timing editor, choose other lyrics.
final class LyricsWindowController: NSObject, NSWindowDelegate {
    let model = LyricsWindowModel()
    private var window: NSWindow?
    private let actions: LyricsWindowActions
    private let settings: AppSettings
    private let positionSource: () -> Double
    private var timer: Timer?

    init(actions: LyricsWindowActions, settings: AppSettings, position: @escaping () -> Double) {
        self.actions = actions
        self.settings = settings
        self.positionSource = position
    }

    var isVisible: Bool { window?.isVisible ?? false }

    func show() {
        if window == nil {
            let w = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 520, height: 640),
                             styleMask: [.titled, .closable, .resizable, .miniaturizable], backing: .buffered, defer: false)
            w.title = "Lyrics"
            w.contentViewController = NSHostingController(
                rootView: LyricsWindowView(model: model, settings: settings, actions: actions))
            w.isReleasedWhenClosed = false
            w.setFrameAutosaveName("sikaLyricsWindow")
            if w.frame.origin == .zero { w.center() }
            w.delegate = self
            window = w
        }
        NSApp.activate(ignoringOtherApps: true)
        window?.makeKeyAndOrderFront(nil)
        startTimer()
    }

    func update(_ np: NowPlaying) { model.state = np }

    private func startTimer() {
        timer?.invalidate()
        timer = Timer.scheduledTimer(withTimeInterval: 0.25, repeats: true) { [weak self] _ in
            guard let self else { return }
            self.model.position = self.positionSource()
        }
    }

    func windowWillClose(_ notification: Notification) {
        timer?.invalidate()
        timer = nil
    }
}

struct LyricsWindowView: View {
    @ObservedObject var model: LyricsWindowModel
    @ObservedObject var settings: AppSettings
    let actions: LyricsWindowActions
    @State private var follow = true
    @State private var choosing = false
    @State private var flashedLine: Int?

    private var np: NowPlaying { model.state }

    var body: some View {
        VStack(spacing: 0) {
            header
            Divider()
            if np.track != nil {
                timingBar
                Divider()
                lyricsBody
            } else {
                placeholder(np.isIdentifying ? "Identifying song…" : "Nothing playing",
                            "Play music on your Mac. Sika recognises it with Shazam.")
            }
        }
        .frame(minWidth: 420, minHeight: 420)
        .sheet(isPresented: $choosing) {
            if let track = np.track {
                LyricsVersionsView(track: track, current: np.lyrics?.source, use: actions.useLyrics,
                                   done: { choosing = false })
                    .frame(width: 600, height: 560)
            }
        }
    }

    // MARK: Header

    private var header: some View {
        HStack(alignment: .center, spacing: 12) {
            VStack(alignment: .leading, spacing: 3) {
                if let t = np.track {
                    Text(t.title).font(.title2.bold()).lineLimit(1)
                    let hint = np.lyrics?.romanizationHint ?? .none
                    if let r = Romanizer.romanize(t.title, hint: hint) {
                        Text(r).font(.callout).foregroundStyle(.secondary).lineLimit(1)
                    }
                    Text(t.artist + (t.album.map { " · \($0)" } ?? "")).foregroundStyle(.secondary).lineLimit(1)
                } else {
                    Text("Sika").font(.title2.bold())
                }
            }
            Spacer()
            if np.track != nil {
                Text(LyricsTiming.clock(model.position)).monospacedDigit().foregroundStyle(.secondary)
            }
            Button { actions.reidentify() } label: { Image(systemName: "arrow.clockwise") }
                .help("Re-identify song")
        }
        .padding(16)
    }

    // MARK: Timing

    private var timingBar: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 10) {
                Text("Timing").font(.headline)
                Button { actions.setOffset(np.lyricsOffset - 0.25) } label: { Image(systemName: "minus") }
                    .help("Lyrics later (−0.25 s)")
                Slider(value: Binding(get: { np.lyricsOffset }, set: { actions.setOffset($0) }), in: -10...10)
                Button { actions.setOffset(np.lyricsOffset + 0.25) } label: { Image(systemName: "plus") }
                    .help("Lyrics earlier (+0.25 s)")
                Text(String(format: "%+.2f s", np.lyricsOffset)).monospacedDigit().frame(width: 64, alignment: .trailing)
                Button("Reset") { actions.setOffset(0) }.disabled(np.lyricsOffset == 0)
            }
            HStack(spacing: 10) {
                Text(np.lyrics.map { $0.source } ?? "No lyrics").font(.caption).foregroundStyle(.secondary).lineLimit(1)
                Spacer()
                Toggle("Instrumental", isOn: Binding(get: { np.isInstrumental }, set: { actions.setInstrumental($0) }))
                    .toggleStyle(.checkbox)
                Button("Reload") { actions.reload() }
                Button("Find Another Version…") { choosing = true }
            }
            Text("Tip: click the line that's being sung right now to sync the lyrics to it.")
                .font(.caption).foregroundStyle(.secondary)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 10)
    }

    // MARK: Lyrics

    @ViewBuilder private var lyricsBody: some View {
        if np.isInstrumental {
            placeholder("♪ Instrumental", "Marked as having no lyrics. Untick “Instrumental” to show lyrics again.")
        } else if let lyrics = np.lyrics, lyrics.isSynced {
            ScrollViewReader { proxy in
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 2) {
                        ForEach(Array(lyrics.lines.enumerated()), id: \.offset) { i, line in
                            row(i, line, current: i == np.lineIndex)
                                .id(i)
                                .onTapGesture {
                                    actions.syncToLine(i)
                                    flashedLine = i
                                    DispatchQueue.main.asyncAfter(deadline: .now() + 1.2) { if flashedLine == i { flashedLine = nil } }
                                }
                        }
                    }
                    .padding(.vertical, 120)                  // lets the first/last lines reach the middle
                    .padding(.horizontal, 12)
                }
                .overlay(alignment: .bottomTrailing) {
                    Toggle(isOn: $follow) { Label("Follow", systemImage: "scope") }
                        .toggleStyle(.button)
                        .padding(10)
                        .help("Keep the current line in view")
                }
                .onChange(of: np.lineIndex) { _, idx in
                    guard follow, let idx else { return }
                    withAnimation(.easeInOut(duration: 0.35)) { proxy.scrollTo(idx, anchor: .center) }
                }
                .onAppear { if let idx = np.lineIndex { proxy.scrollTo(idx, anchor: .center) } }
            }
        } else if let plain = np.lyrics?.plain, !plain.isEmpty {
            ScrollView {
                VStack(alignment: .leading, spacing: 10) {
                    Label("These lyrics aren't synced. Try “Find Another Version…”.", systemImage: "info.circle")
                        .font(.callout).foregroundStyle(.secondary)
                    Text(plain).textSelection(.enabled)
                }
                .padding(16)
                .frame(maxWidth: .infinity, alignment: .leading)
            }
        } else {
            placeholder("No lyrics found", "Try “Find Another Version…” to search LRCLIB, or add your own .lrc file.")
        }
    }

    private func row(_ i: Int, _ line: LyricLine, current: Bool) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 10) {
            Text(LyricsTiming.clock(line.time))
                .font(.caption.monospacedDigit())
                .foregroundStyle(.tertiary)
                .frame(width: 38, alignment: .trailing)
            VStack(alignment: .leading, spacing: 2) {
                Text(line.text.isEmpty ? "♪" : line.text)
                    .font(current ? .title3.bold() : .body)
                    .foregroundStyle(current ? Color.primary : Color.secondary)
                if settings.panelShowPronunciation, let p = line.pronunciation {
                    Text(p).font(.callout).foregroundStyle(current ? Color.secondary : Color.secondary.opacity(0.7))
                }
            }
            Spacer(minLength: 0)
            if flashedLine == i {
                Label("Synced", systemImage: "checkmark").font(.caption).foregroundStyle(.green)
            }
        }
        .padding(.vertical, 6)
        .padding(.horizontal, 8)
        .background(RoundedRectangle(cornerRadius: 8).fill(current ? Color.accentColor.opacity(0.15) : .clear))
        .contentShape(Rectangle())
        .help("Click to sync: “this line is being sung now”")
        .animation(.easeOut(duration: 0.2), value: current)
    }

    private func placeholder(_ title: String, _ detail: String) -> some View {
        VStack(spacing: 8) {
            Text(title).font(.title3.bold())
            Text(detail).foregroundStyle(.secondary).multilineTextAlignment(.center)
        }
        .padding(30)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}
