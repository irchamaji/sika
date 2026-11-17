import AppKit
import SikaCore
import SwiftUI

/// "Find Another Version": the LRCLIB lyrics that could belong to this song, best match first.
/// One click uses a version right away and the list stays open, so the next one is a click away.
/// The pick is remembered for the song (under any id) until Reload Lyrics.
struct LyricsVersionsView: View {
    let track: RecognizedTrack
    /// Source of the lyrics in use now ("LRCLIB #123 …"), to mark the current version.
    let current: String?
    let use: (Lyrics) -> Void
    var done: (() -> Void)?

    @State private var query = ""
    @State private var results: [LRCLIBProvider.Entry] = []
    @State private var loading = false
    @State private var error: String?
    @State private var hovered: Int?
    /// Only versions with synced (timed) lyrics.
    @State private var syncedOnly = true

    private var shown: [LRCLIBProvider.Entry] {
        syncedOnly ? results.filter { $0.syncedLyrics?.isEmpty == false || $0.instrumental == true } : results
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            VStack(alignment: .leading, spacing: 2) {
                Text("Lyrics versions").font(.headline)
                Text("“\(track.title)” · \(track.artist)" + (track.duration.map { " · song \(LyricsTiming.clock($0))" } ?? ""))
                    .font(.caption).foregroundStyle(.secondary).lineLimit(1)
            }
            HStack {
                TextField("Title and artist", text: $query)
                    .textFieldStyle(.roundedBorder)
                    .onSubmit { search() }
                Button("Search") { search() }
                Toggle("Synced only", isOn: $syncedOnly).toggleStyle(.checkbox)
            }
            Group {
                if loading {
                    ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity)
                } else if let error {
                    Text(error).foregroundStyle(.red).frame(maxWidth: .infinity, maxHeight: .infinity)
                } else if shown.isEmpty {
                    Text(results.isEmpty ? "No results. Try a shorter title, or the title in its original language."
                                         : "Only versions without timing. Untick “Synced only” to see them.")
                        .multilineTextAlignment(.center)
                        .foregroundStyle(.secondary).frame(maxWidth: .infinity, maxHeight: .infinity)
                } else {
                    ScrollView {
                        LazyVStack(spacing: 4) {
                            ForEach(shown, id: \.id) { row($0) }
                        }
                        .padding(.vertical, 2)
                    }
                }
            }
            .frame(maxHeight: .infinity)
            HStack {
                Text("Click a version to use it. Sika remembers it for this song.")
                    .font(.caption).foregroundStyle(.secondary)
                Spacer()
                if let done { Button("Done", action: done).keyboardShortcut(.cancelAction) }
            }
        }
        .padding(16)
        .frame(minWidth: 460, minHeight: 360)
        .task(id: track.id) {
            query = "\(LRCLIBProvider.cleanTitle(track.title)) \(LRCLIBProvider.primaryArtist(track.artist))"
            search(useTrack: true)
        }
    }

    private func isCurrent(_ e: LRCLIBProvider.Entry) -> Bool { current?.hasPrefix("LRCLIB #\(e.id) ") == true }

    private func row(_ e: LRCLIBProvider.Entry) -> some View {
        let synced = e.syncedLyrics?.isEmpty == false
        let selected = isCurrent(e)
        let firstLines = (synced ? LRCParser.parse(e.syncedLyrics!).map(\.text) : (e.plainLyrics ?? "").components(separatedBy: "\n"))
            .filter { !$0.isEmpty }.prefix(2).joined(separator: " / ")
        return Button {
            if !selected { use(LRCLIBProvider.lyrics(from: e)) }
        } label: {
            HStack(alignment: .top, spacing: 10) {
                Image(systemName: selected ? "checkmark.circle.fill" : "circle")
                    .foregroundStyle(selected ? Color.accentColor : Color.secondary.opacity(0.5))
                    .font(.system(size: 15))
                    .padding(.top, 1)
                VStack(alignment: .leading, spacing: 3) {
                    HStack(spacing: 6) {
                        Text(e.trackName ?? "?").bold().lineLimit(1)
                        badge(e.instrumental == true ? "Instrumental" : synced ? "Synced" : "Plain",
                              e.instrumental == true ? .gray : synced ? .green : .orange)
                    }
                    Text([e.artistName, e.albumName].compactMap { $0 }.joined(separator: " · "))
                        .font(.caption).foregroundStyle(.secondary).lineLimit(1)
                    if !firstLines.isEmpty {
                        Text(firstLines).font(.caption).foregroundStyle(.tertiary).lineLimit(1)
                    }
                }
                Spacer(minLength: 8)
                duration(e)
            }
            .padding(.horizontal, 10)
            .padding(.vertical, 8)
            .background(RoundedRectangle(cornerRadius: 8)
                .fill(selected ? Color.accentColor.opacity(0.16) : hovered == e.id ? Color.primary.opacity(0.06) : .clear))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { hovered = $0 ? e.id : (hovered == e.id ? nil : hovered) }
        .help(selected ? "In use now" : "Use this version")
    }

    /// The version's length, and how far it is from the song's (when the player says how long the song is).
    @ViewBuilder private func duration(_ e: LRCLIBProvider.Entry) -> some View {
        if let d = e.duration {
            VStack(alignment: .trailing, spacing: 2) {
                Text(LyricsTiming.clock(d)).font(.callout.monospacedDigit())
                if let want = track.duration {
                    let diff = d - want
                    Text(abs(diff) < 1 ? "same length" : String(format: "%+.0f s", diff))
                        .font(.caption2.monospacedDigit())
                        .foregroundStyle(abs(diff) <= 3 ? .green : abs(diff) <= 10 ? .orange : .red)
                }
            }
        }
    }

    private func badge(_ text: String, _ color: Color) -> some View {
        Text(text).font(.caption2.bold())
            .padding(.horizontal, 6).padding(.vertical, 2)
            .background(Capsule().fill(color.opacity(0.2)))
            .foregroundStyle(color)
    }

    private func search(useTrack: Bool = false) {
        loading = true
        error = nil
        let q = useTrack ? nil : query
        let t = track
        Task {
            do {
                let r = try await LRCLIBProvider().candidates(for: t, query: q)
                await MainActor.run { guard t.id == track.id else { return }; results = r; loading = false }
            } catch {
                await MainActor.run { self.error = error.localizedDescription; loading = false }
            }
        }
    }
}

// MARK: - Window (menu bar → Find Another Version…, and the panel's button)

final class LyricsVersionsModel: ObservableObject {
    @Published var state = NowPlaying()
}

final class LyricsVersionsWindowController {
    private let model = LyricsVersionsModel()
    private var window: NSWindow?
    private let use: (Lyrics) -> Void

    init(use: @escaping (Lyrics) -> Void) { self.use = use }

    func show() {
        if window == nil {
            let w = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 600, height: 560),
                             styleMask: [.titled, .closable, .resizable], backing: .buffered, defer: false)
            w.title = "Lyrics Versions"
            w.isReleasedWhenClosed = false
            w.contentView = NSHostingView(rootView: LyricsVersionsWindowView(
                model: model, use: use, close: { [weak w] in w?.performClose(nil) }))
            w.setFrameAutosaveName("sikaLyricsVersions")
            if !w.setFrameUsingName("sikaLyricsVersions") { w.center() }
            window = w
        }
        NSApp.activate(ignoringOtherApps: true)
        window?.makeKeyAndOrderFront(nil)
    }

    func update(_ np: NowPlaying) {
        // Only the song and its lyrics matter here; position ticks would just redraw the list.
        guard np.track != model.state.track || np.lyrics?.source != model.state.lyrics?.source else { return }
        model.state = np
    }
}

private struct LyricsVersionsWindowView: View {
    @ObservedObject var model: LyricsVersionsModel
    let use: (Lyrics) -> Void
    let close: () -> Void

    var body: some View {
        if let track = model.state.track {
            LyricsVersionsView(track: track, current: model.state.lyrics?.source, use: use, done: close)
        } else {
            VStack(spacing: 6) {
                Text("Nothing playing").font(.title3.bold())
                Text("Play a song; its lyrics versions show here.").foregroundStyle(.secondary)
            }
            .frame(minWidth: 460, maxWidth: .infinity, minHeight: 360, maxHeight: .infinity)
        }
    }
}
