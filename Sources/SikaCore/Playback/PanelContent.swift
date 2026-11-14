import Foundation

/// One line in the scrolling lyrics view. `id` is the line's index in the song, so the same line keeps
/// its identity while its role changes (next → current → previous) and can be animated between slots.
public struct PanelLine: Sendable, Equatable, Identifiable {
    public enum Role: Sendable, Equatable { case previous, current, next }
    public let id: Int
    public let text: String
    public let pronunciation: String?
    public let role: Role
}

/// What the floating lyrics panel shows. Pure (unit-tested); the app only draws it.
public struct PanelContent: Sendable, Equatable {
    public enum Style: Sendable, Equatable {
        case lyric      // a lyric line (primary = line, secondary = pronunciation)
        case title      // song title (primary = title, secondary = artist)
        case status     // e.g. "Identifying song…" or a permission hint
    }

    public var style: Style
    public var primary: String
    /// Pronunciation for a lyric, artist for a title, detail for a status.
    public var secondary: String?
    /// Upcoming line, shown dimmed (lyric style only).
    public var next: String?
    /// Panel should look inactive (paused / unsure).
    public var dimmed = false
    /// The status has an action ("Open Settings" for the permission hint).
    public var needsPermission = false
    /// Lyric style: previous / current / next lines with stable ids, for the scrolling animation.
    public var lines: [PanelLine] = []
    /// Song these lines belong to.
    public var trackID: String?

    /// Identity of the view: lyric lines of one song share a key (lines scroll inside it);
    /// titles and statuses change key with their text (they cross-fade).
    public var animationKey: String {
        style == .lyric ? "lyric|\(trackID ?? "")" : "\(style)|\(primary)"
    }

    public struct Options: Sendable {
        public var showNextLine = true
        public var showPronunciation = true
        public init() {}
    }

    /// nil = hide the panel content.
    public static func make(for np: NowPlaying, options: Options = Options(),
                            songShownAt: Date? = nil, now: Date = Date()) -> PanelContent? {
        if np.audioLooksBlocked {
            return np.input == .microphone
                ? PanelContent(style: .status, primary: "Sika can’t hear the microphone",
                               secondary: "Allow Microphone access for Sika", needsPermission: true)
                : PanelContent(style: .status, primary: "Sika can’t hear your Mac",
                               secondary: "Allow System Audio Recording for Sika", needsPermission: true)
        }
        switch np.status {
        case .idle:
            return nil
        case .searching:
            return np.isIdentifying ? PanelContent(style: .status, primary: "Identifying song…") : nil
        case .tracking, .uncertain, .paused:
            break
        }
        guard let track = np.track else { return nil }
        let dimmed = np.status != .tracking
        let hint = np.lyrics?.romanizationHint ?? .none
        func say(_ s: String) -> String? { options.showPronunciation ? Romanizer.romanize(s, hint: hint) : nil }

        let titleCard = PanelContent(style: .title, primary: track.title,
                                     secondary: [say(track.title), track.artist].compactMap { $0 }.joined(separator: " · "),
                                     next: nil, dimmed: dimmed)
        if np.isInstrumental { return titleCard }

        let inTitleWindow = songShownAt.map { now.timeIntervalSince($0) < MenuBarText.titleSeconds } ?? false
        let upcoming = options.showNextLine ? nextLyric(after: np.lineIndex, in: np.lyrics) : nil

        if let index = np.lineIndex, let line = np.currentLine, !line.text.isEmpty || !inTitleWindow {
            var c = PanelContent(style: .lyric, primary: line.text.isEmpty ? "♪" : line.text,
                                 secondary: options.showPronunciation ? line.pronunciation : nil,
                                 next: upcoming, dimmed: dimmed)
            c.trackID = track.id
            c.lines = scrollLines(current: index, in: np.lyrics!, options: options)
            return c
        }
        var card = titleCard                                 // intro / loading / no synced lyrics
        if np.lyrics?.isSynced == true || np.lyrics == nil { card.next = upcoming }
        return card
    }

    /// previous (the line that just finished, so it can slide away), current, and next (with words).
    static func scrollLines(current index: Int, in lyrics: Lyrics, options: Options) -> [PanelLine] {
        func make(_ i: Int, _ role: PanelLine.Role) -> PanelLine {
            let l = lyrics.lines[i]
            return PanelLine(id: i, text: l.text.isEmpty ? "♪" : l.text,
                             pronunciation: options.showPronunciation ? l.pronunciation : nil, role: role)
        }
        var out: [PanelLine] = []
        if index > 0 { out.append(make(index - 1, .previous)) }
        out.append(make(index, .current))
        if options.showNextLine, let n = nextLyricIndex(after: index, in: lyrics) { out.append(make(n, .next)) }
        return out
    }

    static func nextLyricIndex(after index: Int?, in lyrics: Lyrics) -> Int? {
        var i = (index ?? -1) + 1
        while i < lyrics.lines.count {
            if !lyrics.lines[i].text.isEmpty { return i }
            i += 1
        }
        return nil
    }

    /// The next line that has words (skips instrumental markers).
    static func nextLyric(after index: Int?, in lyrics: Lyrics?) -> String? {
        guard let lyrics, lyrics.isSynced else { return nil }
        var i = (index ?? -1) + 1
        while i < lyrics.lines.count {
            if !lyrics.lines[i].text.isEmpty { return lyrics.lines[i].text }
            i += 1
        }
        return nil
    }
}
