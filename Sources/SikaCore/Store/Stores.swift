import Foundation

/// Where sika keeps its data. Defaults to ~/Library/Application Support/sika; tests pass a temp dir.
public struct AppPaths: Sendable {
    public let root: URL
    public init(root: URL? = nil) {
        self.root = root ?? FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/Application Support/sika", isDirectory: true)
    }
    public var lyricsCache: URL { root.appendingPathComponent("lyrics-cache", isDirectory: true) }
    public var trackPrefs: URL { root.appendingPathComponent("track-prefs.json") }
    public var history: URL { root.appendingPathComponent("history.json") }
    /// Drop your own .lrc files here ("Artist - Title.lrc" or "Title.lrc"); they win over online lyrics.
    public var localLyrics: URL { root.appendingPathComponent("Lyrics", isDirectory: true) }
    /// Access token Pear Desktop gave Sika (readable only by the user).
    public var pearDesktopToken: URL { root.appendingPathComponent("pear-desktop-token") }
}

enum JSONFile {
    static let encoder: JSONEncoder = {
        let e = JSONEncoder()
        e.outputFormatting = [.prettyPrinted, .sortedKeys]
        e.dateEncodingStrategy = .iso8601
        return e
    }()
    static let decoder: JSONDecoder = {
        let d = JSONDecoder()
        d.dateDecodingStrategy = .iso8601
        return d
    }()

    static func load<T: Decodable>(_ type: T.Type, from url: URL) -> T? {
        guard let data = try? Data(contentsOf: url) else { return nil }
        return try? decoder.decode(T.self, from: data)
    }

    static func save<T: Encodable>(_ value: T, to url: URL) {
        do {
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try encoder.encode(value).write(to: url, options: .atomic)
        } catch {
            Log.info("store: failed to write \(url.lastPathComponent): \(error.localizedDescription)")
        }
    }
}

// MARK: - Per-song preferences

public struct TrackPrefs: Codable, Sendable, Equatable {
    /// Added to the song position when picking the lyric line. Positive = lyrics show earlier.
    public var lyricsOffset: Double = 0
    /// User says this song has no lyrics.
    public var instrumental = false
    public init() {}
}

public final class TrackPrefsStore: @unchecked Sendable {
    private let url: URL
    private let lock = NSLock()
    private var prefs: [String: TrackPrefs]

    public init(paths: AppPaths) {
        url = paths.trackPrefs
        prefs = JSONFile.load([String: TrackPrefs].self, from: url) ?? [:]
    }

    public subscript(trackID: String) -> TrackPrefs {
        lock.withLock { prefs[trackID] ?? TrackPrefs() }
    }

    /// The same song under any id: a Shazam match, another YouTube video, another upload.
    /// "song:<primary artist>|<title without (feat.) / - Remastered>", normalised.
    public static func songKey(for track: RecognizedTrack) -> String {
        "song:" + LRCLIBProvider.norm(LRCLIBProvider.primaryArtist(track.artist)) + "|"
            + LRCLIBProvider.norm(LRCLIBProvider.cleanTitle(track.title))
    }

    /// This exact track's prefs, else what was last set for the same song under another id.
    public func prefs(for track: RecognizedTrack) -> TrackPrefs {
        lock.withLock { prefs[track.id] ?? prefs[Self.songKey(for: track)] ?? TrackPrefs() }
    }

    /// Changes the prefs shown for `track` (see `prefs(for:)`) and saves them under its id and its song key.
    public func update(_ track: RecognizedTrack, _ change: (inout TrackPrefs) -> Void) {
        let key = Self.songKey(for: track)
        let snapshot: [String: TrackPrefs] = lock.withLock {
            var p = prefs[track.id] ?? prefs[key] ?? TrackPrefs()
            change(&p)
            let value: TrackPrefs? = p == TrackPrefs() ? nil : p      // don't store defaults
            prefs[track.id] = value
            prefs[key] = value
            return prefs
        }
        JSONFile.save(snapshot, to: url)
    }

    public func update(_ trackID: String, _ change: (inout TrackPrefs) -> Void) {
        let snapshot: [String: TrackPrefs] = lock.withLock {
            var p = prefs[trackID] ?? TrackPrefs()
            change(&p)
            prefs[trackID] = (p == TrackPrefs()) ? nil : p      // don't store defaults
            return prefs
        }
        JSONFile.save(snapshot, to: url)
    }
}

// MARK: - History

public struct HistoryEntry: Codable, Sendable, Equatable {
    public let track: RecognizedTrack
    public let date: Date
}

public final class HistoryStore: @unchecked Sendable {
    public static let limit = 200
    private let url: URL
    private let lock = NSLock()
    private var entries: [HistoryEntry]

    public init(paths: AppPaths) {
        url = paths.history
        entries = JSONFile.load([HistoryEntry].self, from: url) ?? []
    }

    /// Newest first.
    public var all: [HistoryEntry] { lock.withLock { entries } }

    public func record(_ track: RecognizedTrack, at date: Date = Date()) {
        let snapshot: [HistoryEntry]? = lock.withLock {
            if entries.first?.track.id == track.id { return nil }   // same song again (e.g. after a pause)
            entries.insert(HistoryEntry(track: track, date: date), at: 0)
            if entries.count > Self.limit { entries.removeLast(entries.count - Self.limit) }
            return entries
        }
        if let snapshot { JSONFile.save(snapshot, to: url) }
    }
}

// MARK: - Lyrics cache

public final class LyricsCache: @unchecked Sendable {
    public struct Entry: Codable, Sendable {
        /// nil = the provider found nothing (re-checked after `missRetry`).
        public let lyrics: Lyrics?
        public let fetchedAt: Date
    }

    public static let missRetry: TimeInterval = 3 * 24 * 3600
    private let dir: URL

    public init(paths: AppPaths) { dir = paths.lyricsCache }

    private func url(for trackID: String) -> URL {
        let safe = trackID.map { $0.isLetter || $0.isNumber || $0 == "-" ? String($0) : "_" }.joined()
        return dir.appendingPathComponent("\(safe).json")
    }

    /// `.some(nil)` = cached "not found"; `nil` = not cached (or the miss expired).
    public func get(_ trackID: String, now: Date = Date()) -> Lyrics?? {
        guard let e = JSONFile.load(Entry.self, from: url(for: trackID)) else { return nil }
        if e.lyrics == nil, now.timeIntervalSince(e.fetchedAt) > Self.missRetry { return nil }
        return .some(e.lyrics)
    }

    public func put(_ trackID: String, _ lyrics: Lyrics?, now: Date = Date()) {
        JSONFile.save(Entry(lyrics: lyrics, fetchedAt: now), to: url(for: trackID))
    }

    public func remove(_ trackID: String) {
        try? FileManager.default.removeItem(at: url(for: trackID))
    }

    // The lyrics the user picked for a song ("Find Another Version"). Kept per song (any id), never expire.

    public func putChoice(_ lyrics: Lyrics, for track: RecognizedTrack) {
        put(TrackPrefsStore.songKey(for: track), lyrics)
    }

    public func choice(for track: RecognizedTrack) -> Lyrics? {
        get(TrackPrefsStore.songKey(for: track)) ?? nil
    }

    public func removeChoice(for track: RecognizedTrack) {
        remove(TrackPrefsStore.songKey(for: track))
    }
}
