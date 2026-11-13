import Foundation
import Testing
@testable import SikaCore

@Suite struct ShazamResponseTests {
    @Test func parsesMatch() throws {
        let json = """
        {"matches":[{"id":"1","offset":59.42,"timeskew":0.0001,"frequencyskew":0}],
         "track":{"key":"46076121","title":"Viva La Vida","subtitle":"Coldplay","isrc":"GBAYE1600217",
                  "images":{"coverart":"https://example.com/a.jpg","coverarthq":"https://example.com/hq.jpg"},
                  "sections":[{"type":"SONG","metadata":[{"title":"Album","text":"Viva La Vida or Death and All His Friends"},
                                                         {"title":"Released","text":"2008"}]}]}}
        """
        guard case .match(let t) = try ShazamRecognizer.parse(Data(json.utf8)) else { Issue.record("no match"); return }
        #expect(t.id == "46076121")
        #expect(t.title == "Viva La Vida")
        #expect(t.artist == "Coldplay")
        #expect(t.album == "Viva La Vida or Death and All His Friends")
        #expect(t.isrc == "GBAYE1600217")
        #expect(t.artworkURL?.absoluteString == "https://example.com/hq.jpg")
        #expect(t.offset == 59.42)
    }

    @Test func parsesNoMatchWithRetry() throws {
        let r = try ShazamRecognizer.parse(Data(#"{"matches":[],"retryms":12000}"#.utf8))
        #expect(r == .noMatch(retryAfter: 12))
    }

    @Test func parsesNoMatchWithoutRetry() throws {
        #expect(try ShazamRecognizer.parse(Data(#"{"matches":[]}"#.utf8)) == .noMatch(retryAfter: nil))
    }

    @Test func requestShape() throws {
        let sig = ShazamSignatureGenerator.signature(from: melody(seconds: 4))
        let req = try ShazamRecognizer.request(for: sig, now: Date(timeIntervalSince1970: 1_700_000_000))
        #expect(req.httpMethod == "POST")
        #expect(req.url?.host == "amp.shazam.com")
        let body = try JSONSerialization.jsonObject(with: req.httpBody!) as! [String: Any]
        let s = body["signature"] as! [String: Any]
        #expect(s["samplems"] as? Int == 4000)
        #expect((s["uri"] as? String)?.hasPrefix("data:audio/vnd.shazam.sig;base64,") == true)
        #expect(body["timestamp"] as? Int == 1_700_000_000_000)
    }
}

@Suite struct LRCTests {
    @Test func parsesBasicLines() {
        let lines = LRCParser.parse("[00:13.23] I used to rule the world\n[00:16.98]Seas would rise")
        #expect(lines == [LyricLine(time: 13.23, text: "I used to rule the world"),
                          LyricLine(time: 16.98, text: "Seas would rise")])
    }

    @Test func handlesMinutesAndPrecision() {
        let lines = LRCParser.parse("[01:02.5]a\n[10:00.123]b\n[00:07]c")
        #expect(lines.map(\.time) == [7, 62.5, 600.123])
    }

    @Test func multipleTagsOnOneLine() {
        let lines = LRCParser.parse("[00:10.00][00:30.00]chorus\n[00:20.00]verse")
        #expect(lines.map(\.text) == ["chorus", "verse", "chorus"])
        #expect(lines.map(\.time) == [10, 20, 30])
    }

    @Test func skipsMetadataAndUntimedLines() {
        let lines = LRCParser.parse("[ar:Coldplay]\n[ti:Viva]\nplain text\n[00:01.00]real")
        #expect(lines == [LyricLine(time: 1, text: "real")])
    }

    @Test func keepsEmptyLinesAsInstrumentalGaps() {
        let lines = LRCParser.parse("[00:29.12]\n[00:40.72]I used to roll the dice")
        #expect(lines.first == LyricLine(time: 29.12, text: ""))
    }

    @Test func tagInMiddleIsNotATimestamp() {
        let lines = LRCParser.parse("[00:05.00]see [00:09.00] here")
        #expect(lines == [LyricLine(time: 5, text: "see [00:09.00] here")])
    }

    @Test func lineIndexLookup() {
        let l = Lyrics(source: "t", lines: LRCParser.parse("[00:10]a\n[00:20]b\n[00:30]c"), plain: nil)
        #expect(l.lineIndex(at: 5) == nil)
        #expect(l.lineIndex(at: 10) == 0)
        #expect(l.lineIndex(at: 19.99) == 0)
        #expect(l.lineIndex(at: 20) == 1)
        #expect(l.lineIndex(at: 999) == 2)
    }
}

@Suite struct LRCLIBRankingTests {
    func entry(_ id: Int, _ track: String, _ artist: String, synced: Bool) -> LRCLIBProvider.Entry {
        let json = """
        {"id":\(id),"trackName":"\(track)","artistName":"\(artist)","albumName":null,"duration":200,
         "instrumental":false,"plainLyrics":"x","syncedLyrics":\(synced ? "\"[00:01]x\"" : "null")}
        """
        return try! JSONDecoder().decode(LRCLIBProvider.Entry.self, from: Data(json.utf8))
    }

    @Test func prefersSyncedAndExactTitle() {
        let entries = [entry(1, "Viva la Vida (Live)", "Coldplay", synced: true),
                       entry(2, "Viva la Vida", "Coldplay", synced: false),
                       entry(3, "Viva la Vida", "Coldplay", synced: true)]
        #expect(LRCLIBProvider.best(entries, title: "Viva La Vida", artist: "Coldplay")?.id == 3)
    }

    @Test func tieKeepsAPIOrder() {
        let entries = [entry(7, "Song", "A", synced: true), entry(8, "Song", "A", synced: true)]
        #expect(LRCLIBProvider.best(entries, title: "Song", artist: "A")?.id == 7)
    }

    @Test func titleAndArtistCleanup() {
        #expect(LRCLIBProvider.cleanTitle("Song (feat. X) [Remastered 2011]") == "Song")
        #expect(LRCLIBProvider.primaryArtist("Muslih Fvnky & Friend feat. Z") == "Muslih Fvnky")
        #expect(LRCLIBProvider.norm("Café Del Mar!") == "cafedelmar")
    }
}
