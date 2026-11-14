import Foundation

public struct LyricLine: Sendable, Equatable, Codable {
    public let time: Double
    public let text: String
    /// How `text` sounds in Latin letters, for Japanese/Chinese/Korean/etc. (see `Romanizer`).
    public let pronunciation: String?

    public init(time: Double, text: String, pronunciation: String? = nil) {
        self.time = time; self.text = text; self.pronunciation = pronunciation
    }
}

public struct Lyrics: Sendable, Equatable, Codable {
    /// Human-readable source, e.g. "LRCLIB #4147944".
    public let source: String
    /// Synced lines, sorted by time. Empty when only plain lyrics exist.
    public let lines: [LyricLine]
    public let plain: String?
    public let instrumental: Bool
    /// Song length these lyrics were timed for, when the source knows it (LRCLIB does).
    public let duration: Double?

    public init(source: String, lines: [LyricLine], plain: String?, instrumental: Bool = false,
                duration: Double? = nil) {
        self.source = source; self.lines = lines; self.plain = plain
        self.instrumental = instrumental; self.duration = duration
    }

    public var isSynced: Bool { !lines.isEmpty }

    /// `duration` when it can be right: LRCLIB entries sometimes carry a bogus length (3 s, 4 s) that would make
    /// the song "end" at once and loop recognitions. Not shorter than the last timed line, and at least 30 s.
    public var trustedDuration: Double? {
        guard let d = duration, d >= Self.minTrustedDuration else { return nil }
        if let last = lines.last, d < last.time { return nil }
        return d
    }

    public static let minTrustedDuration: Double = 30

    /// Index of the line being sung at time `t` (nil before the first line).
    public func lineIndex(at t: Double) -> Int? {
        guard let first = lines.first, t >= first.time else { return nil }
        var lo = 0, hi = lines.count - 1
        while lo < hi {
            let mid = (lo + hi + 1) / 2
            if lines[mid].time <= t { lo = mid } else { hi = mid - 1 }
        }
        return lo
    }
}

public enum LRCParser {
    private static let timeTag = try! NSRegularExpression(pattern: #"\[(\d+):(\d+(?:\.\d+)?)\]"#)

    /// Parses `[mm:ss.xx]text`. Several time tags on one line are allowed;
    /// metadata tags like `[ar:Artist]` and untimed lines are skipped.
    public static func parse(_ lrc: String) -> [LyricLine] {
        var out: [LyricLine] = []
        for raw in lrc.split(omittingEmptySubsequences: true, whereSeparator: \.isNewline) {
            let line = String(raw)
            let ns = line as NSString
            let matches = timeTag.matches(in: line, range: NSRange(location: 0, length: ns.length))
            // Tags must be at the start of the line, back to back.
            var leading: [NSTextCheckingResult] = []
            var cursor = 0
            for m in matches where m.range.location == cursor {
                leading.append(m)
                cursor = m.range.location + m.range.length
            }
            guard !leading.isEmpty else { continue }
            let text = ns.substring(from: cursor).trimmingCharacters(in: .whitespaces)
            for m in leading {
                let mm = Double(ns.substring(with: m.range(at: 1))) ?? 0
                let ss = Double(ns.substring(with: m.range(at: 2))) ?? 0
                out.append(LyricLine(time: mm * 60 + ss, text: text))
            }
        }
        // Stable sort keeps the original order for equal timestamps.
        return out.enumerated().sorted { ($0.element.time, $0.offset) < ($1.element.time, $1.offset) }.map(\.element)
    }
}

/// Finds lyrics for a recognised track.
public protocol LyricsProvider: Sendable {
    func lyrics(for track: RecognizedTrack) async throws -> Lyrics?
}
