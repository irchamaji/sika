import Foundation
import Testing
@testable import SikaCore

@Suite struct RomanizerTests {
    @Test(arguments: [
        ("今日は良い天気ですね", "kyou wa yoi tenki desu ne"),
        ("君の名は。", "kimi no na wa."),
        ("東京タワーへ行こう", "toukyou tawā e ikou"),
        ("夜に駆ける", "yoru ni kakeru"),
        ("愛してる I love you", "aishi teru I love you"),
        ("「さよなら」だけだった", "\"sayonara\" dake datta"),   // small っ doubles the consonant
        ("二人だけの空が広がる夜に", "futari dake no sora ga hirogaru yoru ni"),
    ])
    func japanese(input: String, expected: String) {
        #expect(Romanizer.romanize(input) == expected)
    }

    @Test(arguments: [
        ("月亮代表我的心", "yuè liàng dài biǎo wǒ de xīn"),
        ("我爱你 baby", "wǒ ài nǐ baby"),
    ])
    func chinese(input: String, expected: String) {
        #expect(Romanizer.romanize(input) == expected)
    }

    @Test(arguments: [
        ("사랑해", "saranghae"),
        ("안녕하세요", "annyeonghaseyo"),
        ("봄날 Spring Day", "bomnal Spring Day"),
        ("좋아", "joa"),                 // ㅎ silent before a vowel
        ("감사합니다", "gamsahamnida"),  // ㅂ+ㄴ → m
        ("빨리 와", "ppalli wa"),        // ㄹ+ㄹ → ll
        ("설날", "seollal"),             // ㄹ+ㄴ → ll
        ("먹어요", "meogeoyo"),          // final moves onto the next vowel
        ("싫어", "sireo"),
        ("이렇게", "ireoke"),            // ㅎ+ㄱ → k
        ("좋다", "jota"),                // ㅎ+ㄷ → t
        ("야속한", "yasokan"),           // ㄱ+ㅎ → k
        ("축하해", "chukahae"),
        ("보고 싶다, 이렇게 말하니까", "bogo sipda, ireoke malhanikka"),
    ])
    func korean(input: String, expected: String) {
        #expect(Romanizer.romanize(input) == expected)
    }

    @Test func otherScriptsAndLatin() {
        #expect(Romanizer.romanize("Привет мир") == "Privet mir")
        #expect(Romanizer.romanize("Hello world") == nil)
        #expect(Romanizer.romanize("Café déjà vu") == nil)
        #expect(Romanizer.romanize("") == nil)
    }

    @Test func kanjiOnlyLinesFollowTheSongsLanguage() {
        #expect(Romanizer.romanize("東京") == "dōng jīng")                  // alone: Chinese reading
        #expect(Romanizer.romanize("東京", hint: .japanese) == "toukyou")  // song has kana: Japanese
        #expect(Romanizer.hint(for: ["東京", "夜に駆ける"]) == .japanese)
        #expect(Romanizer.hint(for: ["月亮代表我的心"]) == .chinese)
        #expect(Romanizer.hint(for: ["hello"]) == .none)
    }

    @Test func lyricsGetPronunciationOnlyWhereNeeded() {
        let l = Lyrics(source: "t", lines: LRCParser.parse("[00:01]東京\n[00:02]夜に駆ける\n[00:03]Hello\n[00:04]"),
                       plain: nil).withPronunciation()
        #expect(l.lines.map(\.pronunciation) == ["toukyou", "yoru ni kakeru", nil, nil])
        let latin = Lyrics(source: "t", lines: LRCParser.parse("[00:01]Hello"), plain: nil)
        #expect(latin.withPronunciation() == latin)
    }

    @Test func menuBarUsesPronunciationWhenEnabled() {
        var np = NowPlaying()
        np.status = .tracking
        np.track = RecognizedTrack(id: "y", title: "夜に駆ける", artist: "YOASOBI", album: nil, isrc: nil, artworkURL: nil, offset: 0)
        np.lyrics = Lyrics(source: "t", lines: LRCParser.parse("[00:01]沈むように溶けてゆくように"), plain: nil).withPronunciation()
        let t0 = Date(timeIntervalSince1970: 0)
        np.lineIndex = nil                                        // intro → romanised title
        #expect(MenuBarText.text(for: np, songShownAt: t0, now: t0, pronunciation: true) == "♪ yoru ni kakeru — YOASOBI")
        np.lineIndex = 0
        let line = MenuBarText.text(for: np, songShownAt: t0, now: t0.addingTimeInterval(9), pronunciation: true)
        #expect(!Romanizer.needsRomanization(line))
        #expect(MenuBarText.text(for: np, songShownAt: t0, now: t0.addingTimeInterval(9), pronunciation: false)
                == "沈むように溶けてゆくように")
    }
}
