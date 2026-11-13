using System.Text;
using System.Text.Json;
using Sika.Core.Lyrics;
using Sika.Core.Recognition;
using static Sika.Core.Tests.Signals;

namespace Sika.Core.Tests;

public class ShazamResponseTests
{
    [Fact]
    public void ParsesMatch()
    {
        const string json = """
        {"matches":[{"id":"1","offset":59.42,"timeskew":0.0001,"frequencyskew":0}],
         "track":{"key":"46076121","title":"Viva La Vida","subtitle":"Coldplay","isrc":"GBAYE1600217",
                  "images":{"coverart":"https://example.com/a.jpg","coverarthq":"https://example.com/hq.jpg"},
                  "sections":[{"type":"SONG","metadata":[{"title":"Album","text":"Viva La Vida or Death and All His Friends"},
                                                         {"title":"Released","text":"2008"}]}]}}
        """;
        var r = Assert.IsType<RecognitionResult.Match>(ShazamRecognizer.Parse(Encoding.UTF8.GetBytes(json)));
        var t = r.Track;
        Assert.Equal("46076121", t.Id);
        Assert.Equal("Viva La Vida", t.Title);
        Assert.Equal("Coldplay", t.Artist);
        Assert.Equal("Viva La Vida or Death and All His Friends", t.Album);
        Assert.Equal("GBAYE1600217", t.Isrc);
        Assert.Equal("https://example.com/hq.jpg", t.ArtworkUrl);
        Assert.Equal(59.42, t.Offset);
    }

    [Fact]
    public void ParsesNoMatchWithRetry() =>
        Assert.Equal(new RecognitionResult.NoMatch(12), ShazamRecognizer.Parse("""{"matches":[],"retryms":12000}"""u8));

    [Fact]
    public void ParsesNoMatchWithoutRetry() =>
        Assert.Equal(new RecognitionResult.NoMatch(null), ShazamRecognizer.Parse("""{"matches":[]}"""u8));

    [Fact]
    public async Task RequestShape()
    {
        var sig = ShazamSignatureGenerator.SignatureFrom(Melody(4));
        using var req = ShazamRecognizer.Request(sig, DateTimeOffset.FromUnixTimeSeconds(1_700_000_000));
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.Equal("amp.shazam.com", req.RequestUri!.Host);
        var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync()).RootElement;
        var s = body.GetProperty("signature");
        Assert.Equal(4000, s.GetProperty("samplems").GetInt32());
        Assert.StartsWith("data:audio/vnd.shazam.sig;base64,", s.GetProperty("uri").GetString());
        Assert.Equal(1_700_000_000_000, body.GetProperty("timestamp").GetInt64());
    }
}

public class LrcTests
{
    [Fact]
    public void ParsesBasicLines() =>
        Assert.Equal([new LyricLine(13.23, "I used to rule the world"), new LyricLine(16.98, "Seas would rise")],
                     LrcParser.Parse("[00:13.23] I used to rule the world\n[00:16.98]Seas would rise"));

    [Fact]
    public void HandlesMinutesAndPrecision() =>
        Assert.Equal([7, 62.5, 600.123], LrcParser.Parse("[01:02.5]a\n[10:00.123]b\n[00:07]c").Select(l => l.Time));

    [Fact]
    public void MultipleTagsOnOneLine()
    {
        var lines = LrcParser.Parse("[00:10.00][00:30.00]chorus\n[00:20.00]verse");
        Assert.Equal(["chorus", "verse", "chorus"], lines.Select(l => l.Text));
        Assert.Equal([10.0, 20, 30], lines.Select(l => l.Time));
    }

    [Fact]
    public void SkipsMetadataAndUntimedLines() =>
        Assert.Equal([new LyricLine(1, "real")], LrcParser.Parse("[ar:Coldplay]\n[ti:Viva]\nplain text\n[00:01.00]real"));

    [Fact]
    public void KeepsEmptyLinesAsInstrumentalGaps() =>
        Assert.Equal(new LyricLine(29.12, ""), LrcParser.Parse("[00:29.12]\n[00:40.72]I used to roll the dice")[0]);

    [Fact]
    public void TagInMiddleIsNotATimestamp() =>
        Assert.Equal([new LyricLine(5, "see [00:09.00] here")], LrcParser.Parse("[00:05.00]see [00:09.00] here"));

    [Fact]
    public void WindowsLineEndings() =>
        Assert.Equal(["a", "b"], LrcParser.Parse("[00:01]a\r\n[00:02]b\r\n").Select(l => l.Text));

    [Fact]
    public void LineIndexLookup()
    {
        var l = new Lyrics.Lyrics("t", LrcParser.Parse("[00:10]a\n[00:20]b\n[00:30]c"), null);
        Assert.Null(l.LineIndex(5));
        Assert.Equal(0, l.LineIndex(10));
        Assert.Equal(0, l.LineIndex(19.99));
        Assert.Equal(1, l.LineIndex(20));
        Assert.Equal(2, l.LineIndex(999));
    }
}

public class LrclibRankingTests
{
    internal static LrclibProvider.Entry Entry(int id, string track, string artist, bool synced, double duration = 200) =>
        JsonSerializer.Deserialize<LrclibProvider.Entry>($$"""
        {"id":{{id}},"trackName":"{{track}}","artistName":"{{artist}}","albumName":null,"duration":{{duration}},
         "instrumental":false,"plainLyrics":"x","syncedLyrics":{{(synced ? "\"[00:01]x\"" : "null")}}}
        """)!;

    [Fact]
    public void PrefersSyncedAndExactTitle()
    {
        var entries = new[] { Entry(1, "Viva la Vida (Live)", "Coldplay", true), Entry(2, "Viva la Vida", "Coldplay", false), Entry(3, "Viva la Vida", "Coldplay", true) };
        Assert.Equal(3, LrclibProvider.Best(entries, "Viva La Vida", "Coldplay")?.Id);
    }

    [Fact]
    public void TieKeepsApiOrder()
    {
        var entries = new[] { Entry(7, "Song", "A", true), Entry(8, "Song", "A", true) };
        Assert.Equal(7, LrclibProvider.Best(entries, "Song", "A")?.Id);
    }

    [Fact]
    public void TitleAndArtistCleanup()
    {
        Assert.Equal("Song", LrclibProvider.CleanTitle("Song (feat. X) [Remastered 2011]"));
        Assert.Equal("Muslih Fvnky", LrclibProvider.PrimaryArtist("Muslih Fvnky & Friend feat. Z"));
        Assert.Equal("cafedelmar", LrclibProvider.Norm("Café Del Mar!"));
    }

    [Fact]
    public void RankedBestFirstKeepingApiOrderOnTies()
    {
        var r = LrclibProvider.Ranked([Entry(1, "Viva la Vida (Live)", "Coldplay", true), Entry(2, "Viva la Vida", "Coldplay", false),
                                       Entry(3, "Viva la Vida", "Coldplay", true), Entry(4, "Viva la Vida", "Coldplay", true)],
                                      "Viva La Vida", "Coldplay");
        Assert.Equal([3, 4, 1, 2], r.Select(e => e.Id));
    }

    [Fact]
    public void EntryToLyrics()
    {
        var l = LrclibProvider.FromEntry(Entry(9, "Viva la Vida", "Coldplay", true, 242));
        Assert.StartsWith("LRCLIB #9", l.Source);
        Assert.True(l.IsSynced);
        Assert.Equal(242, l.Duration);
    }
}

public class LyricsTimingTests
{
    [Fact]
    public void Rounding()
    {
        Assert.Equal(0.25, LyricsTiming.Rounded(0.26));
        Assert.Equal(-1.25, LyricsTiming.Rounded(-1.234));
        Assert.Equal(2.0, LyricsTiming.Rounded(2.0));
    }

    [Fact]
    public void OffsetToShowALine()
    {
        // Song is at 40 s, user clicks the line at 44.6 s → offset +4.7 (with 0.1 s lead)
        Assert.Equal(4.7, LyricsTiming.OffsetToShow(44.6, 40));
        var l = new Lyrics.Lyrics("t", LrcParser.Parse("[00:40.72]a\n[00:44.6]b\n[00:47.8]c"), null);
        Assert.Equal(1, l.LineIndex(40 + LyricsTiming.OffsetToShow(44.6, 40)));
    }

    [Fact]
    public void ClockFormat()
    {
        Assert.Equal("0:00", LyricsTiming.Clock(0));
        Assert.Equal("1:23", LyricsTiming.Clock(83.9));
        Assert.Equal("0:00", LyricsTiming.Clock(-5));
    }
}
