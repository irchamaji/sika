using Sika.Core.Lyrics;
using Sika.Core.Playback;
using Sika.Core.Recognition;

namespace Sika.Core.Tests;

/// <summary>
/// Same cases as the Mac's RomanizerTests.swift. Japanese word splits come from <see cref="FakeJapaneseReader"/> here
/// (Apple's splits); the real Windows analyzer is checked in Sika.Windows.Tests. Chinese and Cyrillic use ICU,
/// which is on both platforms.
/// </summary>
public class RomanizerTests
{
    [Fact]
    public void IcuIsAvailable() => Assert.True(Icu.IsAvailable, "ICU not found");

    [Theory]
    [InlineData("今日は良い天気ですね", "kyou wa yoi tenki desu ne")]
    [InlineData("君の名は。", "kimi no na wa.")]
    [InlineData("東京タワーへ行こう", "toukyou tawā e ikou")]
    [InlineData("夜に駆ける", "yoru ni kakeru")]
    [InlineData("愛してる I love you", "aishi teru I love you")]
    [InlineData("「さよなら」だけだった", "\"sayonara\" dake datta")]   // small っ doubles the consonant
    [InlineData("二人だけの空が広がる夜に", "futari dake no sora ga hirogaru yoru ni")]
    public void Japanese(string input, string expected) => Assert.Equal(expected, Romanizer.Romanize(input));

    [Theory]
    [InlineData("月亮代表我的心", "yuè liàng dài biǎo wǒ de xīn")]
    [InlineData("我爱你 baby", "wǒ ài nǐ baby")]
    public void Chinese(string input, string expected) => Assert.Equal(expected, Romanizer.Romanize(input));

    [Theory]
    [InlineData("사랑해", "saranghae")]
    [InlineData("안녕하세요", "annyeonghaseyo")]
    [InlineData("봄날 Spring Day", "bomnal Spring Day")]
    [InlineData("좋아", "joa")]                 // ㅎ silent before a vowel
    [InlineData("감사합니다", "gamsahamnida")]  // ㅂ+ㄴ → m
    [InlineData("빨리 와", "ppalli wa")]        // ㄹ+ㄹ → ll
    [InlineData("설날", "seollal")]             // ㄹ+ㄴ → ll
    [InlineData("먹어요", "meogeoyo")]          // final moves onto the next vowel
    [InlineData("싫어", "sireo")]
    [InlineData("이렇게", "ireoke")]            // ㅎ+ㄱ → k
    [InlineData("좋다", "jota")]                // ㅎ+ㄷ → t
    [InlineData("야속한", "yasokan")]           // ㄱ+ㅎ → k
    [InlineData("축하해", "chukahae")]
    [InlineData("보고 싶다, 이렇게 말하니까", "bogo sipda, ireoke malhanikka")]
    public void Korean(string input, string expected) => Assert.Equal(expected, Romanizer.Romanize(input));

    [Fact]
    public void OtherScriptsAndLatin()
    {
        Assert.Equal("Privet mir", Romanizer.Romanize("Привет мир"));
        Assert.Null(Romanizer.Romanize("Hello world"));
        Assert.Null(Romanizer.Romanize("Café déjà vu"));
        Assert.Null(Romanizer.Romanize(""));
    }

    [Fact]
    public void KanjiOnlyLinesFollowTheSongsLanguage()
    {
        Assert.Equal("dōng jīng", Romanizer.Romanize("東京"));                          // alone: Chinese reading
        Assert.Equal("toukyou", Romanizer.Romanize("東京", Romanizer.Hint.Japanese));   // song has kana: Japanese
        Assert.Equal(Romanizer.Hint.Japanese, Romanizer.HintFor(["東京", "夜に駆ける"]));
        Assert.Equal(Romanizer.Hint.Chinese, Romanizer.HintFor(["月亮代表我的心"]));
        Assert.Equal(Romanizer.Hint.None, Romanizer.HintFor(["hello"]));
    }

    [Fact]
    public void LyricsGetPronunciationOnlyWhereNeeded()
    {
        var l = new Lyrics.Lyrics("t", LrcParser.Parse("[00:01]東京\n[00:02]夜に駆ける\n[00:03]Hello\n[00:04]"), null).WithPronunciation();
        Assert.Equal(["toukyou", "yoru ni kakeru", null, null], l.Lines.Select(x => x.Pronunciation));
        var latin = new Lyrics.Lyrics("t", LrcParser.Parse("[00:01]Hello"), null);
        Assert.Equal(latin, latin.WithPronunciation());
    }

    [Fact]
    public void SmallTsuRules()
    {
        Assert.Equal("datta", Romanizer.FixSmallTsu("da~tsu ta"));
        Assert.Equal("matchi", Romanizer.FixSmallTsu("ma~tsu chi"));
        Assert.Equal("a", Romanizer.FixSmallTsu("a~tsu"));
    }

    [Fact]
    public void MenuBarUsesPronunciationWhenEnabled()
    {
        var np = new NowPlaying
        {
            Status = PlaybackStatus.Tracking,
            Track = new RecognizedTrack("y", "夜に駆ける", "YOASOBI", null, null, null, 0),
            Lyrics = new Lyrics.Lyrics("t", LrcParser.Parse("[00:01]沈むように溶けてゆくように"), null).WithPronunciation(),
        };
        var t0 = DateTime.UnixEpoch;
        Assert.Equal("♪ yoru ni kakeru — YOASOBI", MenuBarText.Text(np, t0, t0, pronunciation: true));   // intro → romanised title
        np = np with { LineIndex = 0 };
        var line = MenuBarText.Text(np, t0, t0.AddSeconds(9), pronunciation: true);
        Assert.False(Romanizer.NeedsRomanization(line));
        Assert.Equal("沈むように溶けてゆくように", MenuBarText.Text(np, t0, t0.AddSeconds(9), pronunciation: false));
    }
}
