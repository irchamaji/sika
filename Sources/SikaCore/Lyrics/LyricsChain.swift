import Foundation

/// Tries providers in order; the first non-nil result wins. Errors from one provider don't stop the chain.
public struct ChainLyricsProvider: LyricsProvider {
    public let providers: [LyricsProvider]
    public init(_ providers: [LyricsProvider]) { self.providers = providers }

    public func lyrics(for track: RecognizedTrack) async throws -> Lyrics? {
        var lastError: Error?
        for p in providers {
            do {
                if let l = try await p.lyrics(for: track) { return l }
            } catch {
                lastError = error
            }
        }
        if let lastError { throw lastError }
        return nil
    }
}

/// Caches another provider's answers per track (including "not found"). Errors are not cached.
public struct CachedLyricsProvider: LyricsProvider {
    public let upstream: LyricsProvider
    public let cache: LyricsCache
    public init(_ upstream: LyricsProvider, cache: LyricsCache) { self.upstream = upstream; self.cache = cache }

    public func lyrics(for track: RecognizedTrack) async throws -> Lyrics? {
        if let chosen = cache.choice(for: track) { return chosen }      // the user's pick wins, under any id
        if let cached = cache.get(track.id) { return cached }
        let fresh = try await upstream.lyrics(for: track)
        cache.put(track.id, fresh)
        return fresh
    }
}

/// Your own .lrc files. A file matches when its name (without extension) equals
/// "Artist - Title" or "Title" (case, accents and punctuation ignored).
public struct LocalLyricsProvider: LyricsProvider {
    public let directory: URL
    public init(directory: URL) { self.directory = directory }

    public func lyrics(for track: RecognizedTrack) async throws -> Lyrics? {
        guard let url = file(for: track), let text = try? String(contentsOf: url, encoding: .utf8) else { return nil }
        let lines = LRCParser.parse(text)
        return Lyrics(source: "Local: \(url.lastPathComponent)", lines: lines,
                      plain: lines.isEmpty ? text : nil)
    }

    func file(for track: RecognizedTrack) -> URL? {
        let files = (try? FileManager.default.contentsOfDirectory(at: directory, includingPropertiesForKeys: nil)) ?? []
        let norm = LRCLIBProvider.norm
        let title = norm(LRCLIBProvider.cleanTitle(track.title))
        let wanted = [norm(track.artist) + title, norm(LRCLIBProvider.primaryArtist(track.artist)) + title,
                      norm(track.title), title]
        let candidates = files.filter { ["lrc", "txt"].contains($0.pathExtension.lowercased()) }
        for w in wanted {
            if let hit = candidates.first(where: { norm($0.deletingPathExtension().lastPathComponent) == w }) {
                return hit
            }
        }
        return nil
    }
}
