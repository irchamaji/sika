import Foundation

/// When the lyrics window shows the song's title card instead of the lines. Pure (unit-tested).
///
/// - Before the first line with words: the title, until `leadIn` seconds before that line, so the
///   reader sees the first line coming. A song that starts singing at once shows its lines at once.
/// - A song recognised during an instrumental break keeps its title for `MenuBarText.titleSeconds`.
public enum LyricsLeadIn {
    /// Seconds the first line is on screen (not yet lit) before it is sung.
    public static let leadIn: Double = 1

    /// Index of the first line with words (nil = no synced words at all).
    public static func firstWords(in lyrics: Lyrics?) -> Int? {
        lyrics?.lines.firstIndex { !$0.text.isEmpty }
    }

    /// `position` = song position now (the snapshot's own when nil).
    public static func showsTitle(_ np: NowPlaying, position: Double? = nil, songShownAt: Date?,
                                  now: Date = Date()) -> Bool {
        guard np.track != nil, let lyrics = np.lyrics, lyrics.isSynced, !np.isInstrumental,
              let first = firstWords(in: lyrics) else { return true }
        if (np.lineIndex ?? -1) < first {
            let untilFirst = lyrics.lines[first].time - ((position ?? np.position) + np.lyricsOffset)
            return untilFirst > leadIn
        }
        let inTitleWindow = songShownAt.map { now.timeIntervalSince($0) < MenuBarText.titleSeconds } ?? false
        return np.currentLine?.text.isEmpty == true && inTitleWindow
    }

    /// The line that is lit: nil while the first line with words is still coming (lead-in).
    public static func litLine(_ np: NowPlaying) -> Int? {
        guard let i = np.lineIndex, let first = firstWords(in: np.lyrics), i >= first else { return nil }
        return i
    }
}
