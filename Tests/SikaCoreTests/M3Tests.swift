import Foundation
import Testing
@testable import SikaCore

@Suite struct LyricsTimingTests {
    @Test func rounding() {
        #expect(LyricsTiming.rounded(0.26) == 0.25)
        #expect(LyricsTiming.rounded(-1.234) == -1.25)
        #expect(LyricsTiming.rounded(2.0) == 2.0)
    }

    @Test func offsetToShowALine() {
        // Song is at 40 s, user clicks the line at 44.6 s → offset +4.7 (with 0.1 s lead)
        #expect(LyricsTiming.offset(toShow: 44.6, at: 40) == 4.7)
        // and with that offset, the clicked line is current
        let l = Lyrics(source: "t", lines: LRCParser.parse("[00:40.72]a\n[00:44.6]b\n[00:47.8]c"), plain: nil)
        #expect(l.lineIndex(at: 40 + LyricsTiming.offset(toShow: 44.6, at: 40)) == 1)
    }

    @Test func clockFormat() {
        #expect(LyricsTiming.clock(0) == "0:00")
        #expect(LyricsTiming.clock(83.9) == "1:23")
        #expect(LyricsTiming.clock(-5) == "0:00")
    }
}

@Suite struct CandidateRankingTests {
    func entry(_ id: Int, _ track: String, synced: Bool) -> LRCLIBProvider.Entry {
        let json = """
        {"id":\(id),"trackName":"\(track)","artistName":"Coldplay","albumName":null,"duration":242,
         "instrumental":false,"plainLyrics":"x","syncedLyrics":\(synced ? "\"[00:01]x\"" : "null")}
        """
        return try! JSONDecoder().decode(LRCLIBProvider.Entry.self, from: Data(json.utf8))
    }

    @Test func rankedBestFirstKeepingApiOrderOnTies() {
        let r = LRCLIBProvider.ranked([entry(1, "Viva la Vida (Live)", synced: true),
                                       entry(2, "Viva la Vida", synced: false),
                                       entry(3, "Viva la Vida", synced: true),
                                       entry(4, "Viva la Vida", synced: true)],
                                      title: "Viva La Vida", artist: "Coldplay")
        #expect(r.map(\.id) == [3, 4, 1, 2])
    }

    @Test func entryToLyrics() {
        let l = LRCLIBProvider.lyrics(from: entry(9, "Viva la Vida", synced: true))
        #expect(l.source.hasPrefix("LRCLIB #9"))
        #expect(l.isSynced && l.duration == 242)
    }
}

@Suite(.serialized) struct EngineM3Tests {
    func fast() -> NowPlayingEngine.Options {
        var o = NowPlayingEngine.Options()
        o.tickInterval = 0.02
        o.scheduler.minClipSeconds = 0.2
        o.scheduler.searchInterval = 0.1
        o.scheduler.earlyInterval = 5
        o.scheduler.trackingInterval = 5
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

    @Test func syncToLineAndSetOffset() async throws {
        let paths = tempPaths()
        let src = FakeSource()
        let engine = NowPlayingEngine(source: src, recognizer: ScriptedRecognizer([.match(track("A"))]),
                                      lyrics: StaticLyrics(), prefs: TrackPrefsStore(paths: paths), options: fast())
        try engine.start()
        src.push(melody(seconds: 5))                                  // position ≈ 15 → "first" (12 s)
        #expect(await waitUntil(3) { engine.snapshot.currentLine?.text == "first" })
        engine.syncToLine(2)                                          // "second" (30 s) is being sung now
        #expect(await waitUntil(1) { engine.snapshot.currentLine?.text == "second" })
        #expect(abs(engine.snapshot.lyricsOffset - 15) < 0.5)
        #expect(abs(TrackPrefsStore(paths: paths)["A"].lyricsOffset - engine.snapshot.lyricsOffset) < 0.001)
        engine.setOffset(0)
        #expect(await waitUntil(1) { engine.snapshot.currentLine?.text == "first" })
        engine.stop()
    }

    @Test func useLyricsReplacesAndIsCached() async throws {
        let paths = tempPaths()
        let cache = LyricsCache(paths: paths)
        let src = FakeSource()
        let engine = NowPlayingEngine(source: src, recognizer: ScriptedRecognizer([.match(track("A"))]),
                                      lyrics: StaticLyrics(), lyricsCache: cache, options: fast())
        try engine.start()
        src.push(melody(seconds: 5))
        #expect(await waitUntil(3) { engine.snapshot.lyrics != nil })
        let chosen = Lyrics(source: "LRCLIB #77", lines: LRCParser.parse("[00:10]東京"), plain: nil)
        engine.useLyrics(chosen)
        #expect(await waitUntil(1) { engine.snapshot.lyrics?.source == "LRCLIB #77" })
        #expect(engine.snapshot.lyrics?.lines.first?.pronunciation == "dōng jīng")   // pronunciation added
        #expect(cache.get("A")??.source == "LRCLIB #77")
        engine.stop()
    }
}

@Suite struct LogTests {
    /// Fake songs from the engine tests must not end up in ~/Library/Logs/sika/sika.log.
    @Test func testsDoNotWriteToTheRealLog() {
        #expect(Log.enabled == false)
    }
}
