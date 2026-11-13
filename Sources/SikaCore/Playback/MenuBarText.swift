import Foundation

/// What the menu bar should say. Pure (unit-tested); the app only adds timers and drawing.
///
/// Rules (a lyric being sung always wins over the title):
/// - A lyric line is active → show it, even right after the song was identified.
/// - No line yet (intro before the first lyric, lyrics still loading, no synced lyrics)
///   → "♪ Title — Artist" until the first line starts.
/// - Identified during an instrumental break → the title for up to `titleSeconds`, then "♪".
/// - Instrumental songs keep the title.
/// - Nothing while searching, paused, or idle (the icon says enough).
public enum MenuBarText {
    public static let titleSeconds: TimeInterval = 5

    /// - `pronunciation`: show non-Latin lines (and titles) as Latin-letter pronunciation.
    public static func text(for np: NowPlaying, songShownAt: Date?, now: Date = Date(), maxChars: Int = 48,
                            pronunciation: Bool = false) -> String {
        guard let track = np.track, np.status == .tracking || np.status == .uncertain else { return "" }
        let hint = np.lyrics?.romanizationHint ?? .none
        func say(_ s: String) -> String { pronunciation ? (Romanizer.romanize(s, hint: hint) ?? s) : s }
        let title = "♪ \(say(track.title)) — \(say(track.artist))"
        let inTitleWindow = songShownAt.map { now.timeIntervalSince($0) < titleSeconds } ?? false

        let text: String
        if np.isInstrumental {
            text = title
        } else if let line = np.currentLine, !line.text.isEmpty {
            text = pronunciation ? (line.pronunciation ?? line.text) : line.text
        } else if np.currentLine != nil {
            text = inTitleWindow ? title : "♪"          // instrumental break
        } else {
            text = title                                // before the first lyric
        }
        return truncate(text, maxChars)
    }

    static func truncate(_ s: String, _ maxChars: Int) -> String {
        s.count > maxChars ? String(s.prefix(maxChars - 1)) + "…" : s
    }
}
