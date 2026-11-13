import Foundation

struct LyricLine {
    let time: Double
    let text: String
}

struct Lyrics {
    let source: String
    let lines: [LyricLine]       // sorted, synced
    let plain: String?

    var isSynced: Bool { !lines.isEmpty }

    func lineIndex(at t: Double) -> Int? {
        guard let first = lines.first, t >= first.time else { return nil }
        var lo = 0, hi = lines.count - 1
        while lo < hi {
            let mid = (lo + hi + 1) / 2
            if lines[mid].time <= t { lo = mid } else { hi = mid - 1 }
        }
        return lo
    }

    /// Parses `[mm:ss.xx]text` (several time tags per line allowed). Metadata tags are skipped.
    static func parseLRC(_ lrc: String) -> [LyricLine] {
        let tag = try! NSRegularExpression(pattern: #"\[(\d+):(\d+(?:\.\d+)?)\]"#)
        var out: [LyricLine] = []
        for raw in lrc.split(whereSeparator: \.isNewline) {
            let line = String(raw)
            let ns = line as NSString
            let matches = tag.matches(in: line, range: NSRange(location: 0, length: ns.length))
            guard let last = matches.last else { continue }
            let text = ns.substring(from: last.range.location + last.range.length).trimmingCharacters(in: .whitespaces)
            for m in matches {
                let mm = Double(ns.substring(with: m.range(at: 1))) ?? 0
                let ss = Double(ns.substring(with: m.range(at: 2))) ?? 0
                out.append(LyricLine(time: mm * 60 + ss, text: text))
            }
        }
        return out.sorted { $0.time < $1.time }
    }
}

/// LRCLIB (https://lrclib.net): free, open lyrics database. No key needed.
struct LRCLIB {
    struct Entry: Decodable {
        let id: Int
        let trackName: String?
        let artistName: String?
        let albumName: String?
        let duration: Double?
        let instrumental: Bool?
        let plainLyrics: String?
        let syncedLyrics: String?
    }

    func lyrics(title: String, artist: String) async throws -> Lyrics? {
        var c = URLComponents(string: "https://lrclib.net/api/search")!
        c.queryItems = [.init(name: "track_name", value: Self.cleanTitle(title)),
                        .init(name: "artist_name", value: Self.primaryArtist(artist))]
        var req = URLRequest(url: c.url!)
        req.setValue("sika-proto/0.1", forHTTPHeaderField: "User-Agent")
        req.timeoutInterval = 15
        let (data, _) = try await URLSession.shared.data(for: req)
        var entries = try JSONDecoder().decode([Entry].self, from: data)
        if entries.isEmpty {
            // Fall back to a free-text query.
            c.queryItems = [.init(name: "q", value: "\(Self.cleanTitle(title)) \(Self.primaryArtist(artist))")]
            req.url = c.url!
            let (d2, _) = try await URLSession.shared.data(for: req)
            entries = try JSONDecoder().decode([Entry].self, from: d2)
        }
        guard let best = entries.max(by: { score($0, title, artist) < score($1, title, artist) }) else { return nil }
        let lines = best.syncedLyrics.map(Lyrics.parseLRC) ?? []
        return Lyrics(source: "LRCLIB #\(best.id) (\(best.artistName ?? "?") — \(best.trackName ?? "?"))",
                      lines: lines, plain: best.plainLyrics)
    }

    private func score(_ e: Entry, _ title: String, _ artist: String) -> Double {
        var s = 0.0
        if e.syncedLyrics?.isEmpty == false { s += 10 }
        if Self.norm(e.trackName ?? "") == Self.norm(Self.cleanTitle(title)) { s += 5 }
        if Self.norm(e.artistName ?? "").contains(Self.norm(Self.primaryArtist(artist))) { s += 3 }
        return s
    }

    static func norm(_ s: String) -> String {
        s.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil)
            .filter { $0.isLetter || $0.isNumber }
    }

    /// "Song (feat. X) [Remastered]" → "Song"
    static func cleanTitle(_ t: String) -> String {
        t.replacingOccurrences(of: #"\s*[\(\[].*?[\)\]]"#, with: "", options: .regularExpression)
            .trimmingCharacters(in: .whitespaces)
    }

    /// "A & B feat. C" → "A"
    static func primaryArtist(_ a: String) -> String {
        let seps = [" feat. ", " ft. ", " & ", ", ", " x ", " X "]
        var r = a
        for s in seps { if let rg = r.range(of: s) { r = String(r[..<rg.lowerBound]) } }
        return r.trimmingCharacters(in: .whitespaces)
    }
}
