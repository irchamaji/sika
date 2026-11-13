import Foundation
import Testing
@testable import SikaCore

@Suite struct MenuBarTextTests {
    let t0 = Date(timeIntervalSince1970: 50_000)

    func state(line: Int?, status: NowPlaying.Status = .tracking, instrumental: Bool = false) -> NowPlaying {
        var np = NowPlaying()
        np.status = status
        np.track = RecognizedTrack(id: "v", title: "Viva La Vida", artist: "Coldplay", album: nil, isrc: nil,
                                   artworkURL: nil, offset: 0)
        np.lyrics = Lyrics(source: "t", lines: LRCParser.parse("[00:13]I used to rule the world\n[00:29]\n[00:40]Roll the dice"),
                           plain: nil)
        np.lineIndex = line
        np.isInstrumental = instrumental
        return np
    }

    @Test func activeLyricWinsOverTitleEvenRightAfterIdentification() {
        let np = state(line: 0)
        #expect(MenuBarText.text(for: np, songShownAt: t0, now: t0) == "I used to rule the world")
        #expect(MenuBarText.text(for: np, songShownAt: t0, now: t0.addingTimeInterval(1)) == "I used to rule the world")
    }

    @Test func titleStaysUntilFirstLyric() {
        let intro = state(line: nil)
        #expect(MenuBarText.text(for: intro, songShownAt: t0, now: t0.addingTimeInterval(30)) == "♪ Viva La Vida — Coldplay")
    }

    @Test func identifiedDuringInstrumentalBreakShowsTitleBriefly() {
        let gap = state(line: 1)                                   // empty line = instrumental break
        #expect(MenuBarText.text(for: gap, songShownAt: t0, now: t0.addingTimeInterval(2)) == "♪ Viva La Vida — Coldplay")
        #expect(MenuBarText.text(for: gap, songShownAt: t0, now: t0.addingTimeInterval(5.1)) == "♪")
    }

    @Test func instrumentalBreakAndInstrumentalSong() {
        #expect(MenuBarText.text(for: state(line: 1), songShownAt: t0, now: t0.addingTimeInterval(9)) == "♪")
        #expect(MenuBarText.text(for: state(line: 1, instrumental: true), songShownAt: t0,
                                 now: t0.addingTimeInterval(9)) == "♪ Viva La Vida — Coldplay")
    }

    @Test func emptyWhenNotTracking() {
        #expect(MenuBarText.text(for: state(line: 0, status: .paused), songShownAt: t0, now: t0) == "")
        #expect(MenuBarText.text(for: state(line: 0, status: .searching), songShownAt: t0, now: t0) == "")
        #expect(MenuBarText.text(for: NowPlaying(), songShownAt: nil, now: t0) == "")
    }

    @Test func truncates() {
        let s = MenuBarText.text(for: state(line: nil), songShownAt: t0, now: t0, maxChars: 10)
        #expect(s == "♪ Viva La…")
        #expect(s.count == 10)
    }
}

@Suite(.serialized) struct IdentifyingStateTests {
    func fast() -> NowPlayingEngine.Options {
        var o = NowPlayingEngine.Options()
        o.tickInterval = 0.02
        o.scheduler.minClipSeconds = 0.2
        o.scheduler.searchInterval = 0.1
        o.scheduler.earlyInterval = 0.1
        o.scheduler.trackingInterval = 0.1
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

    @Test func identifyingWhileSearchingNotWhileTracking() async throws {
        let src = FakeSource()
        // ~1 s of failed searching (10 × 0.1 s) so the identifying state is easy to observe.
        let rec = ScriptedRecognizer(Array(repeating: .noMatch, count: 10) + [.match(track("A"))])
        let engine = NowPlayingEngine(source: src, recognizer: rec, lyrics: StaticLyrics(), options: fast())
        try engine.start()
        #expect(!engine.snapshot.isIdentifying)                 // no audio yet
        src.push(melody(seconds: 5))
        #expect(await waitUntil(2) { engine.snapshot.isIdentifying })
        #expect(await waitUntil(3) { engine.snapshot.track?.id == "A" })
        #expect(await waitUntil(1) { !engine.snapshot.isIdentifying })
        // Routine re-checks of the known song keep it off.
        try await Task.sleep(nanoseconds: 400_000_000)
        #expect(!engine.snapshot.isIdentifying)
        engine.stop()
    }

    @Test func identifyingWhileConfirmingANewSong() async throws {
        let src = FakeSource()
        // A, then B over and over: B pending → confirmed. Slow confirm to observe the state.
        var o = fast()
        o.scheduler.confirmInterval = 0.6
        let rec = ScriptedRecognizer([.match(track("A")), .match(track("B"))])
        let engine = NowPlayingEngine(source: src, recognizer: rec, lyrics: StaticLyrics(), options: o)
        try engine.start()
        src.push(melody(seconds: 5))
        #expect(await waitUntil(3) { engine.snapshot.track?.id == "A" })
        #expect(await waitUntil(2) { engine.snapshot.isIdentifying && engine.snapshot.track?.id == "A" })
        #expect(await waitUntil(3) { engine.snapshot.track?.id == "B" })
        #expect(await waitUntil(1) { !engine.snapshot.isIdentifying })
        engine.stop()
    }
}
