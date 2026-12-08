using Sika.Core.Lyrics;
using Sika.Core.Playback;
using Sika.Core.Recognition;
using Role = Sika.Core.Playback.PanelLine.LineRole;

namespace Sika.Core.Tests;

public class MenuBarTextTests
{
    private static readonly DateTime T0 = DateTime.UnixEpoch.AddSeconds(50_000);

    private static NowPlaying State(int? line, PlaybackStatus status = PlaybackStatus.Tracking, bool instrumental = false) => new()
    {
        Status = status,
        Track = new RecognizedTrack("v", "Viva La Vida", "Coldplay", null, null, null, 0),
        Lyrics = new Lyrics.Lyrics("t", LrcParser.Parse("[00:13]I used to rule the world\n[00:29]\n[00:40]Roll the dice"), null),
        LineIndex = line,
        IsInstrumental = instrumental,
    };

    [Fact]
    public void ActiveLyricWinsOverTitleEvenRightAfterIdentification()
    {
        var np = State(0);
        Assert.Equal("I used to rule the world", MenuBarText.Text(np, T0, T0));
        Assert.Equal("I used to rule the world", MenuBarText.Text(np, T0, T0.AddSeconds(1)));
    }

    [Fact]
    public void TitleStaysUntilFirstLyric() =>
        Assert.Equal("♪ Viva La Vida — Coldplay", MenuBarText.Text(State(null), T0, T0.AddSeconds(30)));

    [Fact]
    public void IdentifiedDuringInstrumentalBreakShowsTitleBriefly()
    {
        var gap = State(1);                                       // empty line = instrumental break
        Assert.Equal("♪ Viva La Vida — Coldplay", MenuBarText.Text(gap, T0, T0.AddSeconds(2)));
        Assert.Equal("♪", MenuBarText.Text(gap, T0, T0.AddSeconds(5.1)));
    }

    [Fact]
    public void InstrumentalBreakAndInstrumentalSong()
    {
        Assert.Equal("♪", MenuBarText.Text(State(1), T0, T0.AddSeconds(9)));
        Assert.Equal("♪ Viva La Vida — Coldplay", MenuBarText.Text(State(1, instrumental: true), T0, T0.AddSeconds(9)));
    }

    [Fact]
    public void EmptyWhenNotTracking()
    {
        Assert.Equal("", MenuBarText.Text(State(0, PlaybackStatus.Paused), T0, T0));
        Assert.Equal("", MenuBarText.Text(State(0, PlaybackStatus.Searching), T0, T0));
        Assert.Equal("", MenuBarText.Text(new NowPlaying(), null, T0));
    }

    [Fact]
    public void Truncates()
    {
        var s = MenuBarText.Text(State(null), T0, T0, maxChars: 10);
        Assert.Equal("♪ Viva La…", s);
        Assert.Equal(10, s.Length);
    }
}

public class PanelContentTests
{
    private static readonly DateTime T0 = DateTime.UnixEpoch.AddSeconds(70_000);

    private static NowPlaying Np(int? line, PlaybackStatus status = PlaybackStatus.Tracking, string? lrc = null) => new()
    {
        Status = status,
        Track = new RecognizedTrack("y", "夜に駆ける", "YOASOBI", null, null, null, 0),
        Lyrics = new Lyrics.Lyrics("t", LrcParser.Parse(lrc ?? "[00:01]沈むように溶けてゆくように\n[00:06]\n[00:09]二人だけの空が広がる夜に"), null).WithPronunciation(),
        LineIndex = line,
    };

    [Fact]
    public void LyricWithPronunciationAndNextLineSkippingBreaks()
    {
        var c = PanelContent.Make(Np(0), songShownAt: T0, now: T0)!;
        Assert.Equal(PanelContent.ContentStyle.Lyric, c.Style);
        Assert.Equal("沈むように溶けてゆくように", c.Primary);
        Assert.Equal("shizumu you ni toke te yuku you ni", c.Secondary);
        Assert.Equal("二人だけの空が広がる夜に", c.Next);           // the empty break line is skipped
        Assert.False(c.Dimmed);
    }

    [Fact]
    public void OptionsHidePronunciationAndNext()
    {
        var c = PanelContent.Make(Np(0), new PanelContent.Options { ShowNextLine = false, ShowPronunciation = false }, T0, T0)!;
        Assert.Null(c.Secondary);
        Assert.Null(c.Next);
    }

    [Fact]
    public void TitleCardInIntroWithRomanisedTitle()
    {
        var c = PanelContent.Make(Np(null), songShownAt: T0, now: T0.AddSeconds(30))!;
        Assert.Equal(PanelContent.ContentStyle.Title, c.Style);
        Assert.Equal("夜に駆ける", c.Primary);
        Assert.Equal("yoru ni kakeru · YOASOBI", c.Secondary);
        Assert.Equal("沈むように溶けてゆくように", c.Next);
    }

    [Fact]
    public void InstrumentalBreakShowsNoteAfterTitleWindow()
    {
        Assert.Equal(PanelContent.ContentStyle.Title, PanelContent.Make(Np(1), songShownAt: T0, now: T0.AddSeconds(2))?.Style);
        var c = PanelContent.Make(Np(1), songShownAt: T0, now: T0.AddSeconds(9))!;
        Assert.Equal("♪", c.Primary);
        Assert.Equal("二人だけの空が広がる夜に", c.Next);
    }

    [Fact]
    public void Statuses()
    {
        var s = new NowPlaying();
        Assert.Null(PanelContent.Make(s));                                     // idle
        s = s with { Status = PlaybackStatus.Searching };
        Assert.Null(PanelContent.Make(s));                                     // quiet searching
        s = s with { IsIdentifying = true };
        Assert.Equal("Identifying song…", PanelContent.Make(s)?.Primary);
        s = s with { AudioLooksBlocked = true };
        Assert.True(PanelContent.Make(s)?.NeedsAction);
    }

    [Fact]
    public void PausedAndUncertainAreDimmed()
    {
        Assert.True(PanelContent.Make(Np(0, PlaybackStatus.Paused), songShownAt: T0, now: T0)?.Dimmed);
        Assert.True(PanelContent.Make(Np(0, PlaybackStatus.Uncertain), songShownAt: T0, now: T0)?.Dimmed);
    }

    [Fact]
    public void ScrollLinesKeepIdentityAcrossLineChange()
    {
        const string lrc = "[00:01]one\n[00:05]two\n[00:09]\n[00:12]three";
        var a = PanelContent.Make(Np(0, lrc: lrc), songShownAt: T0, now: T0)!;
        Assert.Equal([0, 1], a.Lines.Select(l => l.Id));
        Assert.Equal([Role.Current, Role.Next], a.Lines.Select(l => l.Role));
        var b = PanelContent.Make(Np(1, lrc: lrc), songShownAt: T0, now: T0)!;
        // "two" keeps id 1 and moves next → current; "one" stays as previous so it can slide away.
        Assert.Equal([0, 1, 3], b.Lines.Select(l => l.Id));                   // the empty break (2) is skipped as "next"
        Assert.Equal([Role.Previous, Role.Current, Role.Next], b.Lines.Select(l => l.Role));
        Assert.Equal(a.AnimationKey, b.AnimationKey);                         // same view: lines scroll, no cross-fade
        var brk = PanelContent.Make(Np(2, lrc: lrc), songShownAt: T0, now: T0.AddSeconds(9))!;
        Assert.Equal("♪", brk.Lines.First(l => l.Role == Role.Current).Text);
    }

    [Fact]
    public void TitleAndStatusCrossFade()
    {
        var title = PanelContent.Make(Np(null), songShownAt: T0, now: T0)!;
        var lyric = PanelContent.Make(Np(0), songShownAt: T0, now: T0.AddSeconds(9))!;
        Assert.NotEqual(title.AnimationKey, lyric.AnimationKey);
    }

    [Fact]
    public void LatinSongHasNoPronunciation() =>
        Assert.Null(PanelContent.Make(Np(0, lrc: "[00:01]I used to rule the world"), songShownAt: T0, now: T0)!.Secondary);

    [Fact]
    public void ContentEqualityComparesLines()
    {
        Assert.Equal(PanelContent.Make(Np(0), songShownAt: T0, now: T0), PanelContent.Make(Np(0), songShownAt: T0, now: T0));
        Assert.NotEqual(PanelContent.Make(Np(0), songShownAt: T0, now: T0), PanelContent.Make(Np(2), songShownAt: T0, now: T0));
    }
}

// MARK: - Lyrics window lead-in

public class LyricsLeadInTests
{
    private static readonly DateTime T0 = DateTime.UnixEpoch.AddSeconds(70_000);

    /// <summary>An empty marker at 0 s, the first words at 20 s (a long instrumental intro).</summary>
    private static NowPlaying Np(int? line, double at, double offset = 0, string lrc = "[00:00]\n[00:20]First words\n[00:25]Second") => new()
    {
        Status = PlaybackStatus.Tracking,
        Track = new RecognizedTrack("lead", "Song lead", "Artist", null, null, null, 0),
        Lyrics = new Lyrics.Lyrics("t", LrcParser.Parse(lrc), null),
        LineIndex = line,
        Position = at,
        LyricsOffset = offset,
    };

    [Fact]
    public void TitleUntilOneSecondBeforeTheFirstWords()
    {
        var shown = T0.AddSeconds(-60);                                  // the song has been on screen a while
        Assert.True(LyricsLeadIn.ShowsTitle(Np(0, 5), null, shown, T0));
        Assert.True(LyricsLeadIn.ShowsTitle(Np(0, 18.9), null, shown, T0));
        Assert.False(LyricsLeadIn.ShowsTitle(Np(0, 19.1), null, shown, T0));
        Assert.Null(LyricsLeadIn.LitLine(Np(0, 19.5)));                  // first line on screen, not lit yet
        Assert.Equal(1, LyricsLeadIn.LitLine(Np(1, 20.1)));
        // The live position wins over the snapshot's; the offset moves the moment too.
        Assert.False(LyricsLeadIn.ShowsTitle(Np(0, 5), 19.5, shown, T0));
        Assert.False(LyricsLeadIn.ShowsTitle(Np(0, 17.5, offset: 2), null, shown, T0));
    }

    [Fact]
    public void SongThatSingsAtOnceShowsItsLinesAtOnce()
    {
        var s = Np(null, 0.2, lrc: "[00:00.50]Straight in\n[00:03]Next");
        Assert.False(LyricsLeadIn.ShowsTitle(s, null, T0, T0));
        Assert.Null(LyricsLeadIn.LitLine(s));
    }

    [Fact]
    public void RecognisedInABreakKeepsTheTitleBriefly()
    {
        const string lrc = "[00:10]One\n[00:40]\n[01:00]Two";
        Assert.True(LyricsLeadIn.ShowsTitle(Np(1, 45, lrc: lrc), null, T0, T0.AddSeconds(2)));
        Assert.False(LyricsLeadIn.ShowsTitle(Np(1, 50, lrc: lrc), null, T0, T0.AddSeconds(9)));
        Assert.False(LyricsLeadIn.ShowsTitle(Np(0, 12, lrc: lrc), null, T0, T0));   // mid-line: lines at once
    }
}
