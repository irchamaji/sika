import Foundation
import Testing
@testable import SikaCore

@Suite struct PanelContentTests {
    let t0 = Date(timeIntervalSince1970: 70_000)

    func np(line: Int?, status: NowPlaying.Status = .tracking, lrc: String? = nil) -> NowPlaying {
        var s = NowPlaying()
        s.status = status
        s.track = RecognizedTrack(id: "y", title: "夜に駆ける", artist: "YOASOBI", album: nil, isrc: nil,
                                  artworkURL: nil, offset: 0)
        let text = lrc ?? "[00:01]沈むように溶けてゆくように\n[00:06]\n[00:09]二人だけの空が広がる夜に"
        s.lyrics = Lyrics(source: "t", lines: LRCParser.parse(text), plain: nil).withPronunciation()
        s.lineIndex = line
        return s
    }

    @Test func lyricWithPronunciationAndNextLineSkippingBreaks() {
        let c = PanelContent.make(for: np(line: 0), songShownAt: t0, now: t0)!
        #expect(c.style == .lyric)
        #expect(c.primary == "沈むように溶けてゆくように")
        #expect(c.secondary == "shizumu you ni toke te yuku you ni")
        #expect(c.next == "二人だけの空が広がる夜に")          // the empty break line is skipped
        #expect(!c.dimmed)
    }

    @Test func optionsHidePronunciationAndNext() {
        var o = PanelContent.Options()
        o.showNextLine = false
        o.showPronunciation = false
        let c = PanelContent.make(for: np(line: 0), options: o, songShownAt: t0, now: t0)!
        #expect(c.secondary == nil && c.next == nil)
    }

    @Test func titleCardInIntroWithRomanisedTitle() {
        let c = PanelContent.make(for: np(line: nil), songShownAt: t0, now: t0.addingTimeInterval(30))!
        #expect(c.style == .title)
        #expect(c.primary == "夜に駆ける")
        #expect(c.secondary == "yoru ni kakeru · YOASOBI")
        #expect(c.next == "沈むように溶けてゆくように")
    }

    @Test func instrumentalBreakShowsNoteAfterTitleWindow() {
        #expect(PanelContent.make(for: np(line: 1), songShownAt: t0, now: t0.addingTimeInterval(2))?.style == .title)
        let c = PanelContent.make(for: np(line: 1), songShownAt: t0, now: t0.addingTimeInterval(9))!
        #expect(c.primary == "♪")
        #expect(c.next == "二人だけの空が広がる夜に")
    }

    @Test func statuses() {
        var s = NowPlaying()
        #expect(PanelContent.make(for: s) == nil)                       // idle
        s.status = .searching
        #expect(PanelContent.make(for: s) == nil)                       // quiet searching
        s.isIdentifying = true
        #expect(PanelContent.make(for: s)?.primary == "Identifying song…")
        s.audioLooksBlocked = true
        #expect(PanelContent.make(for: s)?.needsPermission == true)
    }

    @Test func pausedAndUncertainAreDimmed() {
        #expect(PanelContent.make(for: np(line: 0, status: .paused), songShownAt: t0, now: t0)?.dimmed == true)
        #expect(PanelContent.make(for: np(line: 0, status: .uncertain), songShownAt: t0, now: t0)?.dimmed == true)
    }

    @Test func scrollLinesKeepIdentityAcrossLineChange() {
        let lrc = "[00:01]one\n[00:05]two\n[00:09]\n[00:12]three"
        let a = PanelContent.make(for: np(line: 0, lrc: lrc), songShownAt: t0, now: t0)!
        #expect(a.lines.map(\.id) == [0, 1])
        #expect(a.lines.map(\.role) == [.current, .next])
        let b = PanelContent.make(for: np(line: 1, lrc: lrc), songShownAt: t0, now: t0)!
        // "two" keeps id 1 and moves next → current; "one" stays as previous so it can slide away.
        #expect(b.lines.map(\.id) == [0, 1, 3])                // the empty break (2) is skipped as "next"
        #expect(b.lines.map(\.role) == [.previous, .current, .next])
        #expect(a.animationKey == b.animationKey)              // same view: lines scroll, no cross-fade
        let brk = PanelContent.make(for: np(line: 2, lrc: lrc), songShownAt: t0, now: t0.addingTimeInterval(9))!
        #expect(brk.lines.first { $0.role == .current }?.text == "♪")
    }

    @Test func titleAndStatusCrossFade() {
        let title = PanelContent.make(for: np(line: nil), songShownAt: t0, now: t0)!
        let lyric = PanelContent.make(for: np(line: 0), songShownAt: t0, now: t0.addingTimeInterval(9))!
        #expect(title.animationKey != lyric.animationKey)
    }

    @Test func latinSongHasNoPronunciation() {
        let c = PanelContent.make(for: np(line: 0, lrc: "[00:01]I used to rule the world"), songShownAt: t0, now: t0)!
        #expect(c.secondary == nil)
    }
}

// MARK: - Lyrics window lead-in

@Suite struct LyricsLeadInTests {
    let t0 = Date(timeIntervalSince1970: 70_000)

    /// An empty marker at 0 s, the first words at 20 s (a long instrumental intro).
    func np(line: Int?, at position: Double, offset: Double = 0, lrc: String = "[00:00]\n[00:20]First words\n[00:25]Second") -> NowPlaying {
        var s = NowPlaying()
        s.status = .tracking
        s.track = track("lead")
        s.lyrics = Lyrics(source: "t", lines: LRCParser.parse(lrc), plain: nil)
        s.lineIndex = line
        s.position = position
        s.lyricsOffset = offset
        return s
    }

    @Test func titleUntilOneSecondBeforeTheFirstWords() {
        let shown = t0.addingTimeInterval(-60)                       // the song has been on screen a while
        #expect(LyricsLeadIn.showsTitle(np(line: 0, at: 5), songShownAt: shown, now: t0))
        #expect(LyricsLeadIn.showsTitle(np(line: 0, at: 18.9), songShownAt: shown, now: t0))
        #expect(!LyricsLeadIn.showsTitle(np(line: 0, at: 19.1), songShownAt: shown, now: t0))
        #expect(LyricsLeadIn.litLine(np(line: 0, at: 19.5)) == nil)  // first line on screen, not lit yet
        #expect(LyricsLeadIn.litLine(np(line: 1, at: 20.1)) == 1)
        // The live position wins over the snapshot's; the offset moves the moment too.
        #expect(!LyricsLeadIn.showsTitle(np(line: 0, at: 5), position: 19.5, songShownAt: shown, now: t0))
        #expect(!LyricsLeadIn.showsTitle(np(line: 0, at: 17.5, offset: 2), songShownAt: shown, now: t0))
    }

    @Test func songThatSingsAtOnceShowsItsLinesAtOnce() {
        let s = np(line: nil, at: 0.2, lrc: "[00:00.50]Straight in\n[00:03]Next")
        #expect(!LyricsLeadIn.showsTitle(s, songShownAt: t0, now: t0))
        #expect(LyricsLeadIn.litLine(s) == nil)
    }

    @Test func recognisedInABreakKeepsTheTitleBriefly() {
        let lrc = "[00:10]One\n[00:40]\n[01:00]Two"
        #expect(LyricsLeadIn.showsTitle(np(line: 1, at: 45, lrc: lrc), songShownAt: t0, now: t0.addingTimeInterval(2)))
        #expect(!LyricsLeadIn.showsTitle(np(line: 1, at: 50, lrc: lrc), songShownAt: t0, now: t0.addingTimeInterval(9)))
        #expect(!LyricsLeadIn.showsTitle(np(line: 0, at: 12, lrc: lrc), songShownAt: t0, now: t0))   // mid-line: lines at once
    }
}
