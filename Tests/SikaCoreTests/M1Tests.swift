import Foundation
import Testing
@testable import SikaCore

func track(_ id: String, offset: Double = 10) -> RecognizedTrack {
    RecognizedTrack(id: id, title: "Song \(id)", artist: "Artist", album: nil, isrc: nil, artworkURL: nil, offset: offset)
}

func tempPaths() -> AppPaths {
    AppPaths(root: FileManager.default.temporaryDirectory
        .appendingPathComponent("sika-tests-\(UUID().uuidString)", isDirectory: true))
}

// MARK: - Scheduler

@Suite struct SchedulerTests {
    let t0 = Date(timeIntervalSince1970: 10_000)

    func ready(_ s: RecognitionScheduler, at: Date, phase: RecognitionScheduler.Phase = .searching,
               forced: Bool = false) -> Bool {
        s.shouldAttempt(now: at, phase: phase, silent: false, audibleSeconds: 10, forced: forced)
    }

    @Test func intervalsPerPhase() {
        let s = RecognitionScheduler()
        #expect(s.interval(for: .searching, now: t0) == 4)
        #expect(s.interval(for: .confirming, now: t0) == 3)
        #expect(s.interval(for: .tracking(since: t0), now: t0.addingTimeInterval(5)) == 5)     // early
        #expect(s.interval(for: .tracking(since: t0), now: t0.addingTimeInterval(25)) == 10)   // steady
    }

    @Test func respectsIntervalSilenceAndClipLength() {
        var s = RecognitionScheduler()
        #expect(ready(s, at: t0))
        s.didAttempt(at: t0)
        #expect(!ready(s, at: t0.addingTimeInterval(3.9)))
        #expect(ready(s, at: t0.addingTimeInterval(4)))
        #expect(!s.shouldAttempt(now: t0.addingTimeInterval(9), phase: .searching, silent: true, audibleSeconds: 10, forced: true))
        #expect(!s.shouldAttempt(now: t0.addingTimeInterval(9), phase: .searching, silent: false, audibleSeconds: 3.9, forced: true))
    }

    @Test func forcedSkipsIntervalButNotBackoff() {
        var s = RecognitionScheduler()
        s.didAttempt(at: t0)
        #expect(ready(s, at: t0.addingTimeInterval(1), forced: true))
        s.didFail(now: t0)
        #expect(!ready(s, at: t0.addingTimeInterval(1), forced: true))
    }

    @Test func exponentialBackoffCappedAndReset() {
        var s = RecognitionScheduler()
        #expect(s.didFail(now: t0) == 2)
        #expect(s.didFail(now: t0) == 4)
        #expect(s.didFail(now: t0) == 8)
        for _ in 0..<10 { s.didFail(now: t0) }
        #expect(s.didFail(now: t0) == 60)
        s.didSucceed(retryAfter: nil, now: t0)
        #expect(s.consecutiveErrors == 0)
        #expect(ready(s, at: t0))
    }

    @Test func honoursServiceRetryHintCapped() {
        var s = RecognitionScheduler()
        s.didSucceed(retryAfter: 12, now: t0)
        #expect(!ready(s, at: t0.addingTimeInterval(11.9)))
        #expect(ready(s, at: t0.addingTimeInterval(12)))
        s.didSucceed(retryAfter: 600, now: t0)
        #expect(ready(s, at: t0.addingTimeInterval(60)))
    }

    @Test func soundResumedAllowsImmediateAttempt() {
        var s = RecognitionScheduler()
        s.didAttempt(at: t0)
        #expect(!ready(s, at: t0.addingTimeInterval(1), phase: .tracking(since: t0)))
        s.soundResumed()
        #expect(ready(s, at: t0.addingTimeInterval(1), phase: .tracking(since: t0)))
    }
}

// MARK: - Track switching

@Suite struct TrackSwitcherTests {
    @Test func firstMatchSwitchesImmediately() {
        var s = TrackSwitcher()
        #expect(s.decide(track("A"), freshAfterSilence: false) == .switchTo(track("A")))
        #expect(s.decide(track("A"), freshAfterSilence: false) == .sameTrack)
    }

    @Test func differentSongNeedsTwoMatches() {
        var s = TrackSwitcher()
        _ = s.decide(track("A"), freshAfterSilence: false)
        #expect(s.decide(track("B"), freshAfterSilence: false) == .pending(track("B")))
        #expect(s.isConfirming)
        #expect(s.decide(track("B"), freshAfterSilence: false) == .switchTo(track("B")))
        #expect(s.currentID == "B")
        #expect(!s.isConfirming)
    }

    @Test func oneOffMismatchIsIgnored() {
        var s = TrackSwitcher()
        _ = s.decide(track("A"), freshAfterSilence: false)
        _ = s.decide(track("X"), freshAfterSilence: false)
        #expect(s.decide(track("A"), freshAfterSilence: false) == .sameTrack)
        #expect(!s.isConfirming)
        #expect(s.decide(track("Y"), freshAfterSilence: false) == .pending(track("Y")))
        #expect(s.decide(track("Z"), freshAfterSilence: false) == .pending(track("Z")))   // replaces candidate
    }

    @Test func afterSilenceOneMatchIsEnough() {
        var s = TrackSwitcher()
        _ = s.decide(track("A"), freshAfterSilence: false)
        #expect(s.decide(track("B"), freshAfterSilence: true) == .switchTo(track("B")))
    }

    @Test func noMatchDropsCandidate() {
        var s = TrackSwitcher()
        _ = s.decide(track("A"), freshAfterSilence: false)
        _ = s.decide(track("B"), freshAfterSilence: false)
        s.noMatch()
        #expect(s.decide(track("B"), freshAfterSilence: false) == .pending(track("B")))
    }
}

// MARK: - Stores

@Suite struct StoreTests {
    @Test func trackPrefsPersistAndDefaultsAreNotStored() {
        let paths = tempPaths()
        let a = TrackPrefsStore(paths: paths)
        a.update("k1") { $0.lyricsOffset = 0.5 }
        a.update("k2") { $0.instrumental = true }
        let b = TrackPrefsStore(paths: paths)
        #expect(b["k1"].lyricsOffset == 0.5)
        #expect(b["k2"].instrumental)
        #expect(b["nope"] == TrackPrefs())
        b.update("k1") { $0.lyricsOffset = 0 }
        let json = try! String(contentsOf: paths.trackPrefs, encoding: .utf8)
        #expect(!json.contains("k1"))
    }

    @Test func trackPrefsCarryOverToTheSameSongUnderAnotherID() {
        let paths = tempPaths()
        func song(_ id: String, _ title: String, _ artist: String) -> RecognizedTrack {
            RecognizedTrack(id: id, title: title, artist: artist, album: nil, isrc: nil, artworkURL: nil, offset: 0)
        }
        let video = song("yt:abc", "Viva La Vida", "Coldplay")
        let a = TrackPrefsStore(paths: paths)
        a.update(video) { $0.lyricsOffset = -1.5 }
        // Another video, or a Shazam match, of the same song: same offset, saved forever.
        let b = TrackPrefsStore(paths: paths)
        #expect(b.prefs(for: song("12345", "Viva la Vida (Remastered)", "Coldplay")).lyricsOffset == -1.5)
        #expect(b.prefs(for: song("yt:xyz", "Viva La Vida", "Coldplay feat. Someone")).lyricsOffset == -1.5)
        #expect(b.prefs(for: song("9", "Yellow", "Coldplay")) == TrackPrefs())
        // A song tuned under its own id keeps its own value; adjusting starts from what is shown.
        let shazam = song("777", "Viva La Vida", "Coldplay")
        b.update(shazam) { $0.lyricsOffset += 0.25 }
        #expect(b.prefs(for: shazam).lyricsOffset == -1.25)
        #expect(b.prefs(for: video).lyricsOffset == -1.5)
    }

    @Test func chosenLyricsWinUnderAnyIDUntilReload() async throws {
        let cache = LyricsCache(paths: tempPaths())
        let upstream = CountingProvider(Lyrics(source: "auto", lines: [LyricLine(time: 1, text: "a")], plain: nil))
        let p = CachedLyricsProvider(upstream, cache: cache)
        let one = RecognizedTrack(id: "yt:1", title: "Song", artist: "Band", album: nil, isrc: nil, artworkURL: nil, offset: 0)
        let two = RecognizedTrack(id: "555", title: "Song", artist: "Band", album: nil, isrc: nil, artworkURL: nil, offset: 0)
        #expect(try await p.lyrics(for: one)?.source == "auto")
        cache.putChoice(Lyrics(source: "LRCLIB #9 picked", lines: [LyricLine(time: 2, text: "b")], plain: nil), for: one)
        #expect(try await p.lyrics(for: one)?.source == "LRCLIB #9 picked")
        #expect(try await p.lyrics(for: two)?.source == "LRCLIB #9 picked")
        cache.removeChoice(for: two)
        #expect(try await p.lyrics(for: one)?.source == "auto")
    }

    @Test func historyDedupesCapsAndPersists() {
        let paths = tempPaths()
        let h = HistoryStore(paths: paths)
        h.record(track("A")); h.record(track("A")); h.record(track("B"))
        #expect(h.all.map(\.track.id) == ["B", "A"])
        for i in 0..<250 { h.record(track("t\(i)")) }
        #expect(h.all.count == HistoryStore.limit)
        #expect(h.all.first?.track.id == "t249")
        #expect(HistoryStore(paths: paths).all.count == HistoryStore.limit)
    }

    @Test func lyricsCacheHitsMissesAndExpiry() {
        let cache = LyricsCache(paths: tempPaths())
        let t0 = Date(timeIntervalSince1970: 1_000_000)
        let l = Lyrics(source: "s", lines: [LyricLine(time: 1, text: "x")], plain: nil, duration: 200)
        #expect(cache.get("a", now: t0) == nil)
        cache.put("a", l, now: t0)
        #expect(cache.get("a", now: t0) == .some(l))
        cache.put("b", nil, now: t0)
        #expect(cache.get("b", now: t0.addingTimeInterval(3600)) == .some(nil))          // known miss
        #expect(cache.get("b", now: t0.addingTimeInterval(LyricsCache.missRetry + 1)) == nil)  // retry later
        cache.remove("a")
        #expect(cache.get("a", now: t0) == nil)
    }
}

// MARK: - Lyrics chain

final class CountingProvider: LyricsProvider, @unchecked Sendable {
    let result: Lyrics?
    private let lock = NSLock()
    private var _calls = 0
    var calls: Int { lock.withLock { _calls } }
    init(_ result: Lyrics?) { self.result = result }
    func lyrics(for track: RecognizedTrack) async throws -> Lyrics? {
        lock.withLock { _calls += 1 }
        return result
    }
}

@Suite struct LyricsChainTests {
    @Test func localFileMatchesArtistTitleOrTitle() async throws {
        let paths = tempPaths()
        try FileManager.default.createDirectory(at: paths.localLyrics, withIntermediateDirectories: true)
        try "[00:01.00]mine".write(to: paths.localLyrics.appendingPathComponent("Coldplay - Viva la Vida.lrc"),
                                   atomically: true, encoding: .utf8)
        try "[00:02.00]other".write(to: paths.localLyrics.appendingPathComponent("Négoro Angin.lrc"),
                                    atomically: true, encoding: .utf8)
        let local = LocalLyricsProvider(directory: paths.localLyrics)
        let viva = RecognizedTrack(id: "1", title: "Viva La Vida", artist: "Coldplay", album: nil, isrc: nil, artworkURL: nil, offset: 0)
        let negoro = RecognizedTrack(id: "2", title: "Negoro Angin", artist: "Muslih Fvnky", album: nil, isrc: nil, artworkURL: nil, offset: 0)
        #expect(try await local.lyrics(for: viva)?.lines.first?.text == "mine")
        #expect(try await local.lyrics(for: negoro)?.lines.first?.text == "other")
        #expect(try await local.lyrics(for: track("zzz")) == nil)
    }

    @Test func chainUsesFirstHit() async throws {
        let a = CountingProvider(nil), b = CountingProvider(Lyrics(source: "b", lines: [], plain: "p")), c = CountingProvider(nil)
        let l = try await ChainLyricsProvider([a, b, c]).lyrics(for: track("x"))
        #expect(l?.source == "b")
        #expect(a.calls == 1 && b.calls == 1 && c.calls == 0)
    }

    @Test func cachedProviderCallsUpstreamOnceIncludingMisses() async throws {
        let cache = LyricsCache(paths: tempPaths())
        let hit = CountingProvider(Lyrics(source: "u", lines: [], plain: "p"))
        let p = CachedLyricsProvider(hit, cache: cache)
        _ = try await p.lyrics(for: track("x")); _ = try await p.lyrics(for: track("x"))
        #expect(hit.calls == 1)
        let miss = CountingProvider(nil)
        let q = CachedLyricsProvider(miss, cache: cache)
        _ = try await q.lyrics(for: track("y")); _ = try await q.lyrics(for: track("y"))
        #expect(miss.calls == 1)
    }
}

// MARK: - Engine (M1 behaviour)

final class ScriptedRecognizer: Recognizer, @unchecked Sendable {
    enum Step { case match(RecognizedTrack), noMatch, fail }
    private let lock = NSLock()
    private var steps: [Step]
    private var _calls = 0
    var calls: Int { lock.withLock { _calls } }
    init(_ steps: [Step]) { self.steps = steps }

    func recognize(samples16k: [Int16]) async throws -> RecognitionResult {
        let step: Step = lock.withLock {
            _calls += 1
            return steps.count > 1 ? steps.removeFirst() : steps[0]      // last step repeats
        }
        switch step {
        case .match(let t): return .match(t)
        case .noMatch: return .noMatch(retryAfter: nil)
        case .fail: throw URLError(.notConnectedToInternet)
        }
    }
}

struct StaticLyrics: LyricsProvider {
    var duration: Double? = nil
    func lyrics(for track: RecognizedTrack) async throws -> Lyrics? {
        Lyrics(source: "static", lines: LRCParser.parse("[00:00]intro\n[00:12]first\n[00:30]second"),
               plain: nil, duration: duration)
    }
}

@Suite(.serialized) struct EngineM1Tests {
    func fastOptions() -> NowPlayingEngine.Options {
        var o = NowPlayingEngine.Options()
        o.tickInterval = 0.02
        o.scheduler.minClipSeconds = 0.2
        o.scheduler.searchInterval = 0.1
        o.scheduler.confirmInterval = 0.1
        o.scheduler.earlyInterval = 0.1
        o.scheduler.trackingInterval = 0.1
        o.scheduler.backoffBase = 0.5
        return o
    }

    func waitUntil(_ timeout: TimeInterval, _ cond: () -> Bool) async -> Bool {
        let end = Date().addingTimeInterval(timeout)
        while Date() < end {
            if cond() { return true }
            try? await Task.sleep(nanoseconds: 20_000_000)
        }
        return cond()
    }

    /// True if `cond` holds for the whole of `duration`.
    func stays(_ duration: TimeInterval, _ cond: () -> Bool) async -> Bool {
        let end = Date().addingTimeInterval(duration)
        while Date() < end {
            if !cond() { return false }
            try? await Task.sleep(nanoseconds: 20_000_000)
        }
        return cond()
    }

    func makeEngine(_ rec: Recognizer, lyrics: LyricsProvider = StaticLyrics(), paths: AppPaths = tempPaths(),
                    options: NowPlayingEngine.Options? = nil) -> (NowPlayingEngine, FakeSource) {
        let src = FakeSource()
        let e = NowPlayingEngine(source: src, recognizer: rec, lyrics: lyrics,
                                 prefs: TrackPrefsStore(paths: paths), history: HistoryStore(paths: paths),
                                 options: options ?? fastOptions())
        return (e, src)
    }

    @Test func switchesOnlyAfterTwoMatches() async throws {
        let rec = ScriptedRecognizer([.match(track("A")), .match(track("A")), .match(track("B")), .match(track("A")),
                                      .match(track("B")), .match(track("B"))])
        let (engine, src) = makeEngine(rec)
        try engine.start()
        src.push(melody(seconds: 5))
        #expect(await waitUntil(3) { engine.snapshot.track?.id == "A" })
        // A, A, B (pending), A (cancels), B (pending), B (switch)
        #expect(await waitUntil(3) { engine.snapshot.track?.id == "B" })
        #expect(rec.calls >= 6)
        #expect(engine.history?.all.map(\.track.id) == ["B", "A"])
        engine.stop()
    }

    @Test func oneOffMatchAtAnotherPartOfTheSongDoesNotMoveTheLyrics() async throws {
        // Shazam places one clip 30 s later (a repeated chorus), then agrees with the clock again.
        let rec = ScriptedRecognizer([.match(track("A", offset: 10)), .match(track("A", offset: 40)),
                                      .match(track("A", offset: 10))])
        let (engine, src) = makeEngine(rec)
        try engine.start()
        src.push(melody(seconds: 5))                     // position ≈ 15
        #expect(await waitUntil(3) { engine.snapshot.track?.id == "A" })
        #expect(await stays(1.0) { engine.snapshot.position < 20 })
        #expect(rec.calls >= 3)
        engine.stop()
    }

    @Test func jumpHeardTwiceInARowMovesTheLyrics() async throws {
        // A real seek: every match after the first puts the song 30 s later.
        let rec = ScriptedRecognizer([.match(track("A", offset: 10)), .match(track("A", offset: 40))])
        let (engine, src) = makeEngine(rec)
        try engine.start()
        src.push(melody(seconds: 5))
        #expect(await waitUntil(3) { engine.snapshot.position > 40 })
        #expect(abs(engine.snapshot.position - 45) < 1.5)
        engine.stop()
    }

    @Test func offsetShiftsLineAndPersists() async throws {
        let paths = tempPaths()
        let (engine, src) = makeEngine(ScriptedRecognizer([.match(track("A"))]), paths: paths)
        try engine.start()
        src.push(melody(seconds: 5))                     // position ≈ 15 → "first"
        #expect(await waitUntil(3) { engine.snapshot.currentLine?.text == "first" })
        engine.adjustOffset(by: 20)                      // 35 → "second"
        #expect(await waitUntil(1) { engine.snapshot.currentLine?.text == "second" })
        #expect(TrackPrefsStore(paths: paths)["A"].lyricsOffset == 20)
        engine.stop()
    }

    @Test func forgetsSongPastLyricsDuration() async throws {
        var opts = fastOptions()
        opts.trackEndGrace = 1
        let (engine, src) = makeEngine(ScriptedRecognizer([.match(track("A", offset: 40)), .noMatch]),
                                       lyrics: StaticLyrics(duration: 34), options: opts)
        try engine.start()
        src.push(melody(seconds: 5))                     // position ≈ 45 > 34 + 1
        #expect(await waitUntil(3) { engine.snapshot.track?.id == "A" })
        #expect(await waitUntil(3) { engine.snapshot.track == nil && engine.snapshot.status == .searching })
        engine.stop()
    }

    /// LRCLIB said 3 s for a 3½-minute song: the song "ended" at once and recognitions looped (Shazam 429).
    @Test func ignoresBogusLyricsDuration() async throws {
        var opts = fastOptions()
        opts.trackEndGrace = 1
        opts.dropAfterMisses = 1000
        let (engine, src) = makeEngine(ScriptedRecognizer([.match(track("A", offset: 20)), .noMatch]),
                                       lyrics: StaticLyrics(duration: 3), options: opts)
        try engine.start()
        src.push(melody(seconds: 5))
        #expect(await waitUntil(3) { engine.snapshot.track?.id == "A" })
        try await Task.sleep(nanoseconds: 1_000_000_000)
        #expect(engine.snapshot.track?.id == "A")        // still the same song, not forgotten
        engine.stop()
    }

    @Test func trustedDuration() {
        let lines = LRCParser.parse("[00:10]a\n[03:34]b")
        #expect(Lyrics(source: "", lines: lines, plain: nil, duration: 3).trustedDuration == nil)
        #expect(Lyrics(source: "", lines: lines, plain: nil, duration: 200).trustedDuration == nil)   // before the last line
        #expect(Lyrics(source: "", lines: lines, plain: nil, duration: 220).trustedDuration == 220)
        #expect(Lyrics(source: "", lines: [], plain: "x", duration: 12).trustedDuration == nil)
        #expect(Lyrics(source: "", lines: [], plain: "x", duration: 180).trustedDuration == 180)
        #expect(Lyrics(source: "", lines: lines, plain: nil).trustedDuration == nil)
    }

    @Test func backsOffAfterErrors() async throws {
        let rec = ScriptedRecognizer([.fail])
        let (engine, src) = makeEngine(rec)
        try engine.start()
        src.push(melody(seconds: 5))
        try await Task.sleep(nanoseconds: 1_300_000_000)
        // Without backoff ≈ 12 attempts in 1.3 s; with 0.5, 1, 2 s backoff: at most 3.
        #expect(rec.calls >= 1 && rec.calls <= 3)
        engine.stop()
    }

    @Test func becomesUncertainAfterMisses() async throws {
        var opts = fastOptions()
        opts.uncertainAfterMisses = 2
        let (engine, src) = makeEngine(ScriptedRecognizer([.match(track("A")), .noMatch]), options: opts)
        try engine.start()
        src.push(melody(seconds: 5))
        #expect(await waitUntil(3) { engine.snapshot.status == .uncertain })
        #expect(engine.snapshot.track?.id == "A")         // keeps the song and lyrics meanwhile
        engine.stop()
    }
}
