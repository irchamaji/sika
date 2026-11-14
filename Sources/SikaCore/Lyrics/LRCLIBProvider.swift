import Foundation

/// LRCLIB (https://lrclib.net): free, open lyrics database. No key needed.
public struct LRCLIBProvider: LyricsProvider {
    public struct Entry: Decodable, Sendable {
        public let id: Int
        public let trackName: String?
        public let artistName: String?
        public let albumName: String?
        public let duration: Double?
        public let instrumental: Bool?
        public let plainLyrics: String?
        public let syncedLyrics: String?
    }

    private let session: URLSession
    private let userAgent: String

    public init(session: URLSession = .shared, userAgent: String = "sika/0.1") {
        self.session = session
        self.userAgent = userAgent
    }

    public func lyrics(for track: RecognizedTrack) async throws -> Lyrics? {
        let title = Self.cleanTitle(track.title), artist = Self.primaryArtist(track.artist)
        var entries = try await search([.init(name: "track_name", value: title),
                                        .init(name: "artist_name", value: artist)])
        if entries.isEmpty {
            entries = try await search([.init(name: "q", value: "\(title) \(artist)")])
        }
        guard let best = Self.best(entries, title: track.title, artist: track.artist, duration: track.duration) else { return nil }
        return Self.lyrics(from: best)
    }

    /// All candidates for a song, best first (for "choose other lyrics").
    /// `query` overrides title/artist with free text (e.g. a corrected title).
    public func candidates(for track: RecognizedTrack, query: String? = nil) async throws -> [Entry] {
        let title = Self.cleanTitle(track.title), artist = Self.primaryArtist(track.artist)
        var entries: [Entry]
        if let q = query?.trimmingCharacters(in: .whitespaces), !q.isEmpty {
            entries = try await search([.init(name: "q", value: q)])
        } else {
            entries = try await search([.init(name: "track_name", value: title), .init(name: "artist_name", value: artist)])
            if entries.isEmpty { entries = try await search([.init(name: "q", value: "\(title) \(artist)")]) }
        }
        return Self.ranked(entries, title: track.title, artist: track.artist, duration: track.duration)
    }

    /// One entry by id (GET /api/get/{id}).
    public func lyrics(id: Int) async throws -> Lyrics? {
        var req = URLRequest(url: URL(string: "https://lrclib.net/api/get/\(id)")!)
        req.setValue(userAgent, forHTTPHeaderField: "User-Agent")
        req.timeoutInterval = 15
        let (data, response) = try await session.data(for: req)
        guard (response as? HTTPURLResponse)?.statusCode == 200 else { return nil }
        return Self.lyrics(from: try JSONDecoder().decode(Entry.self, from: data))
    }

    public static func lyrics(from e: Entry) -> Lyrics {
        Lyrics(source: "LRCLIB #\(e.id) (\(e.artistName ?? "?") — \(e.trackName ?? "?"))",
               lines: e.syncedLyrics.map(LRCParser.parse) ?? [],
               plain: e.plainLyrics,
               instrumental: e.instrumental ?? false,
               duration: e.duration)
    }

    private func search(_ items: [URLQueryItem]) async throws -> [Entry] {
        var c = URLComponents(string: "https://lrclib.net/api/search")!
        c.queryItems = items
        var req = URLRequest(url: c.url!)
        req.setValue(userAgent, forHTTPHeaderField: "User-Agent")
        req.timeoutInterval = 15
        let (data, _) = try await session.data(for: req)
        return try JSONDecoder().decode([Entry].self, from: data)
    }

    // MARK: Ranking (pure, unit-tested)

    /// Best first; ties keep the API order.
    static func ranked(_ entries: [Entry], title: String, artist: String, duration: Double? = nil) -> [Entry] {
        entries.enumerated()
            .sorted { a, b in
                let sa = score(a.element, title, artist, duration), sb = score(b.element, title, artist, duration)
                return sa != sb ? sa > sb : a.offset < b.offset
            }
            .map(\.element)
    }

    static func best(_ entries: [Entry], title: String, artist: String, duration: Double? = nil) -> Entry? {
        entries.enumerated().max { a, b in
            let sa = score(a.element, title, artist, duration), sb = score(b.element, title, artist, duration)
            return sa != sb ? sa < sb : a.offset > b.offset    // tie → keep the earlier (API order)
        }?.element
    }

    /// `duration` = length of the song being played, when known (Pear Desktop knows it, Shazam doesn't).
    /// LRCLIB often has several versions of a song (radio edit, album, live) timed differently: the one
    /// whose length matches is timed for this recording. Over 15 s off means another version, and plain
    /// lyrics of the right one beat synced lyrics of the wrong one.
    static func score(_ e: Entry, _ title: String, _ artist: String, _ duration: Double? = nil) -> Double {
        var s = 0.0
        if e.syncedLyrics?.isEmpty == false { s += 10 }
        if norm(e.trackName ?? "") == norm(cleanTitle(title)) { s += 5 }
        if norm(e.artistName ?? "").contains(norm(primaryArtist(artist))) { s += 3 }
        if let want = duration, let have = e.duration, have >= Lyrics.minTrustedDuration {
            let diff = abs(have - want)
            s += diff <= 2 ? 4 : diff <= 5 ? 2 : diff <= 15 ? 0 : -12
            s -= min(diff, 15) / 100                      // closer wins a tie
        }
        return s
    }

    /// Lowercased, accents removed, letters and digits only.
    public static func norm(_ s: String) -> String {
        s.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil)
            .filter { $0.isLetter || $0.isNumber }
    }

    /// "Song (feat. X) [Remastered]" → "Song"
    public static func cleanTitle(_ t: String) -> String {
        t.replacingOccurrences(of: #"\s*[\(\[].*?[\)\]]"#, with: "", options: .regularExpression)
            .trimmingCharacters(in: .whitespaces)
    }

    /// "A & B feat. C" → "A"
    public static func primaryArtist(_ a: String) -> String {
        var r = a
        for sep in [" feat. ", " ft. ", " & ", ", ", " x ", " X "] {
            if let rg = r.range(of: sep) { r = String(r[..<rg.lowerBound]) }
        }
        return r.trimmingCharacters(in: .whitespaces)
    }
}
