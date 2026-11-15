import Foundation
import Testing
@testable import SikaCore

// MARK: - Tick lock

@Suite struct TickLockTests {
    let t0 = Date(timeIntervalSince1970: 5000)
    /// How late each whole-second tick arrived from Pear Desktop (ms), measured on 2026-11-14.
    let measuredLag = [125, 190, 250, 48, 112, 172, 242, 40, 98, 164, 215, 43, 114, 172, 235, 40,
                       94, 161, 213, 15, 78, 139, 203, 0, 63, 126, 189, 249, 46, 112, 170, 235]

    /// Song at 0 s at `t0`; tick n arrives n seconds later plus its lag.
    func feed(_ lock: inout TickLock, from: Int = 1, count: Int) {
        for i in 0..<count {
            let n = from + i
            lock.report(Double(n), at: t0.addingTimeInterval(Double(n) + Double(measuredLag[i % measuredLag.count]) / 1000))
        }
    }

    @Test func locksOntoTheEarliestTickWithinAFewTicks() throws {
        var lock = TickLock()
        lock.newSong(playing: true)
        #expect(lock.position(at: t0) == nil)                       // nothing known before the first tick
        feed(&lock, count: 20)
        let now = t0.addingTimeInterval(20.5)
        let est = try #require(lock.position(at: now))
        #expect(est <= 20.5 && est > 20.5 - 0.07)                   // never ahead, under 70 ms behind
    }

    @Test func firstTickAloneIsAtMostOneStepBehind() throws {
        var lock = TickLock()
        lock.newSong(playing: true)
        feed(&lock, count: 1)                                       // tick 1, 125 ms late
        let est = try #require(lock.position(at: t0.addingTimeInterval(1.5)))
        #expect(abs(est - (1.5 - 0.125)) < 0.001)
    }

    @Test func aSeekStartsOver() throws {
        var lock = TickLock()
        lock.newSong(playing: true)
        feed(&lock, count: 10)
        lock.report(100.3, at: t0.addingTimeInterval(11))           // fractional seek report
        let est = try #require(lock.position(at: t0.addingTimeInterval(12)))
        #expect(abs(est - 101.3) < 0.001)
    }

    @Test func pauseFreezesAndPlayContinuesFromTheFineEstimate() throws {
        var lock = TickLock()
        lock.newSong(playing: true)
        feed(&lock, count: 10)
        let pauseAt = t0.addingTimeInterval(10.6)
        lock.setPlaying(false, position: 10, at: pauseAt)          // the player rounds down
        let frozen = try #require(lock.position(at: pauseAt.addingTimeInterval(30)))
        #expect(frozen > 10.5 && frozen <= 10.6)
        let playAt = pauseAt.addingTimeInterval(30)
        lock.setPlaying(true, position: 10, at: playAt)
        let est = try #require(lock.position(at: playAt.addingTimeInterval(2)))
        #expect(abs(est - (frozen + 2)) < 0.001)
    }

    @Test func playAfterASeekWhilePausedUsesThePlayersPosition() throws {
        var lock = TickLock()
        lock.newSong(playing: true)
        feed(&lock, count: 5)
        lock.setPlaying(false, position: 5, at: t0.addingTimeInterval(5.5))
        lock.setPlaying(true, position: 80, at: t0.addingTimeInterval(9))
        #expect(lock.position(at: t0.addingTimeInterval(10)) == 81)
    }
}

// MARK: - Pear Desktop messages

@Suite struct PearDesktopTests {
    let t0 = Date(timeIntervalSince1970: 9000)

    func data(_ s: String) -> Data { Data(s.utf8) }

    @Test func parsesTheMessagesSikaUses() throws {
        // Shapes as captured from Pear Desktop 3.12 (extra fields trimmed).
        let info = PearEvent.parse(data("""
            {"type":"PLAYER_INFO","song":{"title":"I Love You Baby","artist":"Paul Anka","songDuration":226,
             "videoId":"RFLyozPOeVQ","elapsedSeconds":14,"isPaused":false,"views":1,"mediaType":"AUDIO"},
             "isPlaying":true,"muted":false,"position":14,"volume":49,"repeat":"NONE","shuffle":false}
            """))
        guard case .info(let song?, true, 14) = info else { Issue.record("got \(String(describing: info))"); return }
        #expect(song.playerSong.id == "yt:RFLyozPOeVQ" && song.playerSong.duration == 226)
        #expect(PearEvent.parse(data(#"{"type":"POSITION_CHANGED","position":15}"#)) == .position(15))
        #expect(PearEvent.parse(data(#"{"type":"PLAYER_STATE_CHANGED","isPlaying":false,"position":40}"#))
                == .state(isPlaying: false, position: 40))
        #expect(PearEvent.parse(data(#"{"type":"VOLUME_CHANGED","volume":50,"muted":false}"#)) == nil)
        #expect(PearEvent.parse(data("not json")) == nil)
        let changed = PearEvent.parse(data("""
            {"type":"VIDEO_CHANGED","song":{"title":"T","artist":"A","songDuration":0,"videoId":"v1"},"position":0}
            """))
        guard case .videoChanged(let s) = changed else { Issue.record("no videoChanged"); return }
        #expect(s.playerSong.duration == nil)                      // 0 = unknown
    }

    @Test func modelFollowsTicksAndSongChanges() throws {
        var m = PearDesktopModel()
        let song = PearSong(title: "T", artist: "A", songDuration: 200, videoId: "v1", isPaused: false)
        m.apply(.videoChanged(song), at: t0)
        var snap = m.snapshot(status: .connected, at: t0.addingTimeInterval(0.5))
        #expect(snap.canLead && snap.isPlaying && snap.position == nil)
        m.apply(.position(1), at: t0.addingTimeInterval(1.1))
        snap = m.snapshot(status: .connected, at: t0.addingTimeInterval(2.1))
        #expect(abs(try #require(snap.position) - 2) < 0.001)
        m.apply(.state(isPlaying: false, position: 2), at: t0.addingTimeInterval(3))
        snap = m.snapshot(status: .connected, at: t0.addingTimeInterval(60))
        #expect(!snap.isPlaying && snap.status == .connected)       // paused: no positions expected
    }

    /// Seek and play/pause reports use the video element's time, which ran on from the song before.
    @Test func videoTimeReportsDoNotMoveTheLyrics() throws {
        var m = PearDesktopModel()
        m.apply(.videoChanged(PearSong(title: "Golden", artist: "A", songDuration: 195, videoId: "g")), at: t0)
        for n in 1...5 { m.apply(.position(Double(n)), at: t0.addingTimeInterval(Double(n) + 0.05)) }
        m.apply(.position(266.6), at: t0.addingTimeInterval(5.5))                    // seek, video time
        var pos = try #require(m.snapshot(status: .connected, at: t0.addingTimeInterval(5.6)).position)
        #expect(abs(pos - 5.55) < 0.001)
        m.apply(.position(131), at: t0.addingTimeInterval(6.1))                      // next tick: song time
        pos = try #require(m.snapshot(status: .connected, at: t0.addingTimeInterval(6.6)).position)
        #expect(abs(pos - 131.5) < 0.001)
        m.apply(.state(isPlaying: false, position: 266), at: t0.addingTimeInterval(7))
        pos = try #require(m.snapshot(status: .connected, at: t0.addingTimeInterval(30)).position)
        #expect(abs(pos - 131.9) < 0.001)                                            // frozen at the estimate
        m.apply(.state(isPlaying: true, position: 266), at: t0.addingTimeInterval(30))
        pos = try #require(m.snapshot(status: .connected, at: t0.addingTimeInterval(31)).position)
        #expect(abs(pos - 132.9) < 0.001)
    }

    @Test func noPositionsWhilePlayingMeansPearNeedsARestart() {
        var m = PearDesktopModel()
        m.apply(.info(song: PearSong(title: "T", artist: "A", videoId: "v1"), isPlaying: true, position: 326), at: t0)
        #expect(m.snapshot(status: .connected, at: t0.addingTimeInterval(3)).status == .connected)
        let late = m.snapshot(status: .connected, at: t0.addingTimeInterval(5))
        #expect(late.status == .needsRestart && !late.canLead)
    }

    /// Seen live on Windows: after a song change, PLAYER_INFO said 822.1 s for a 245 s song (video-element time).
    @Test func infoPositionIsNotTrusted() throws {
        var m = PearDesktopModel()
        m.apply(.info(song: PearSong(title: "Escape", artist: "Muse", songDuration: 211, videoId: "e"),
                      isPlaying: true, position: 40), at: t0)
        for n in 41...43 { m.apply(.position(Double(n)), at: t0.addingTimeInterval(Double(n - 40) + 0.1)) }
        m.apply(.info(song: PearSong(title: "Minor Days", artist: "Soundlanding", songDuration: 245, videoId: "m"),
                      isPlaying: true, position: 822.1), at: t0.addingTimeInterval(4))
        let snap = m.snapshot(status: .connected, at: t0.addingTimeInterval(4.5))
        #expect(snap.canLead && snap.isPlaying && snap.position == nil)            // no position until a tick
        m.apply(.position(83), at: t0.addingTimeInterval(5))
        var pos = try #require(m.snapshot(status: .connected, at: t0.addingTimeInterval(5.5)).position)
        #expect(abs(pos - 83.5) < 0.001)
        m.apply(.info(song: m.song, isPlaying: false, position: 900), at: t0.addingTimeInterval(6))   // same song, paused
        pos = try #require(m.snapshot(status: .connected, at: t0.addingTimeInterval(30)).position)
        #expect(abs(pos - 84) < 0.001)                                             // frozen at the estimate
    }

    @Test func emptyInfoMeansNothingPlays() {
        var m = PearDesktopModel()
        m.apply(.info(song: nil, isPlaying: false, position: 0), at: t0)
        #expect(m.snapshot(status: .connected, at: t0).song == nil)
    }
}

// MARK: - LRCLIB by song length

@Suite struct LRCLIBDurationTests {
    func entry(_ id: Int, synced: Bool, duration: Double) -> LRCLIBProvider.Entry {
        let json = """
        {"id":\(id),"trackName":"Song","artistName":"A","albumName":null,"duration":\(duration),
         "instrumental":false,"plainLyrics":"x","syncedLyrics":\(synced ? "\"[00:01]x\"" : "null")}
        """
        return try! JSONDecoder().decode(LRCLIBProvider.Entry.self, from: Data(json.utf8))
    }

    @Test func closestLengthWins() {
        let entries = [entry(1, synced: true, duration: 250), entry(2, synced: true, duration: 226),
                       entry(3, synced: true, duration: 229)]
        #expect(LRCLIBProvider.best(entries, title: "Song", artist: "A", duration: 226)?.id == 2)
        #expect(LRCLIBProvider.best(entries, title: "Song", artist: "A")?.id == 1)      // unknown: API order
    }

    @Test func anotherVersionLosesToPlainLyricsOfThisOne() {
        let entries = [entry(1, synced: true, duration: 300), entry(2, synced: false, duration: 226)]
        #expect(LRCLIBProvider.best(entries, title: "Song", artist: "A", duration: 226)?.id == 2)
    }

    @Test func bogusShortLengthsAreIgnored() {
        let entries = [entry(1, synced: true, duration: 4), entry(2, synced: true, duration: 240)]
        #expect(LRCLIBProvider.best(entries, title: "Song", artist: "A", duration: 226)?.id == 1)
    }
}

// MARK: - Engine following a player

final class FakePlayer: PlayerLink, @unchecked Sendable {
    let label = "Fake player"
    private let lock = NSLock()
    private var snap = PlayerSnapshot(status: .connecting)
    func set(_ s: PlayerSnapshot) { lock.withLock { snap = s } }
    func start() {}
    func stop() {}
    func snapshot(at now: Date) -> PlayerSnapshot { lock.withLock { snap } }
}

@Suite(.serialized) struct EnginePlayerTests {
    func waitUntil(_ timeout: TimeInterval, _ cond: () -> Bool) async -> Bool {
        let end = Date().addingTimeInterval(timeout)
        while Date() < end {
            if cond() { return true }
            try? await Task.sleep(nanoseconds: 20_000_000)
        }
        return cond()
    }

    func makeEngine(_ rec: Recognizer, player: FakePlayer) -> (NowPlayingEngine, FakeSource) {
        var o = NowPlayingEngine.Options()
        o.tickInterval = 0.02
        o.scheduler.minClipSeconds = 0.2
        o.scheduler.searchInterval = 0.1
        o.scheduler.confirmInterval = 0.1
        o.scheduler.earlyInterval = 0.1
        o.scheduler.trackingInterval = 0.1
        o.permissionCheck = { .granted }
        let paths = tempPaths()
        let src = FakeSource()
        let e = NowPlayingEngine(source: src, player: player, recognizer: rec, lyrics: StaticLyrics(),
                                 prefs: TrackPrefsStore(paths: paths), history: HistoryStore(paths: paths), options: o)
        return (e, src)
    }

    let song = PlayerSong(id: "yt:abc", title: "Song", artist: "Artist", duration: 226)

    @Test func followsThePlayerWithoutShazam() async throws {
        let rec = ScriptedRecognizer([.match(track("A"))])
        let player = FakePlayer()
        let (engine, src) = makeEngine(rec, player: player)
        player.set(PlayerSnapshot(status: .connected, song: song, isPlaying: true, position: 13))
        try engine.start()
        src.push(melody(seconds: 5))                                 // the Mac is playing it, too
        #expect(await waitUntil(2) { engine.snapshot.currentLine?.text == "first" })
        let s = engine.snapshot
        #expect(s.followingPlayer && s.status == .tracking && s.track?.id == "yt:abc" && s.track?.duration == 226)
        player.set(PlayerSnapshot(status: .connected, song: song, isPlaying: true, position: 31))   // seek
        #expect(await waitUntil(1) { engine.snapshot.currentLine?.text == "second" })
        player.set(PlayerSnapshot(status: .connected, song: song, isPlaying: false, position: 31))
        #expect(await waitUntil(1) { engine.snapshot.status == .paused })
        #expect(rec.calls == 0)
        engine.stop()
    }

    @Test func goesBackToShazamWhenThePlayerIsGone() async throws {
        let rec = ScriptedRecognizer([.match(track("A"))])
        let player = FakePlayer()
        let (engine, src) = makeEngine(rec, player: player)
        player.set(PlayerSnapshot(status: .connected, song: song, isPlaying: true, position: 5))
        try engine.start()
        #expect(await waitUntil(2) { engine.snapshot.track?.id == "yt:abc" })
        player.set(PlayerSnapshot(status: .notRunning))
        #expect(await waitUntil(1) { !engine.snapshot.followingPlayer && engine.snapshot.player == .notRunning })
        src.push(melody(seconds: 5))
        #expect(await waitUntil(3) { engine.snapshot.track?.id == "A" })
        #expect(rec.calls >= 1)
        engine.stop()
    }

    @Test func aPausedPlayerDoesNotTakeOverFromShazam() async throws {
        let rec = ScriptedRecognizer([.match(track("A"))])
        let player = FakePlayer()
        let (engine, src) = makeEngine(rec, player: player)
        player.set(PlayerSnapshot(status: .connected, song: song, isPlaying: false, position: 40))
        try engine.start()
        src.push(melody(seconds: 5))
        #expect(await waitUntil(3) { engine.snapshot.track?.id == "A" })
        #expect(!engine.snapshot.followingPlayer)
        engine.stop()
    }
}
