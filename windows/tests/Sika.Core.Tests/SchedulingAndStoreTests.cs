using Sika.Core.Lyrics;
using Sika.Core.Recognition;
using Sika.Core.Store;
using Sika.Core.Support;
using static Sika.Core.Tests.Signals;
using Phase = Sika.Core.Recognition.RecognitionScheduler.Phase;

namespace Sika.Core.Tests;

public class SchedulerTests
{
    private static readonly DateTime T0 = DateTime.UnixEpoch.AddSeconds(10_000);

    private static bool Ready(RecognitionScheduler s, DateTime at, Phase? phase = null, bool forced = false) =>
        s.ShouldAttempt(at, phase ?? Phase.SearchingPhase, silent: false, audibleSeconds: 10, forced);

    [Fact]
    public void IntervalsPerPhase()
    {
        var s = new RecognitionScheduler();
        Assert.Equal(4, s.Interval(Phase.SearchingPhase, T0));
        Assert.Equal(3, s.Interval(Phase.ConfirmingPhase, T0));
        Assert.Equal(5, s.Interval(new Phase.Tracking(T0), T0.AddSeconds(5)));     // early
        Assert.Equal(10, s.Interval(new Phase.Tracking(T0), T0.AddSeconds(25)));   // steady
    }

    [Fact]
    public void RespectsIntervalSilenceAndClipLength()
    {
        var s = new RecognitionScheduler();
        Assert.True(Ready(s, T0));
        s.DidAttempt(T0);
        Assert.False(Ready(s, T0.AddSeconds(3.9)));
        Assert.True(Ready(s, T0.AddSeconds(4)));
        Assert.False(s.ShouldAttempt(T0.AddSeconds(9), Phase.SearchingPhase, silent: true, audibleSeconds: 10, forced: true));
        Assert.False(s.ShouldAttempt(T0.AddSeconds(9), Phase.SearchingPhase, silent: false, audibleSeconds: 3.9, forced: true));
    }

    [Fact]
    public void ForcedSkipsIntervalButNotBackoff()
    {
        var s = new RecognitionScheduler();
        s.DidAttempt(T0);
        Assert.True(Ready(s, T0.AddSeconds(1), forced: true));
        s.DidFail(T0);
        Assert.False(Ready(s, T0.AddSeconds(1), forced: true));
    }

    [Fact]
    public void ExponentialBackoffCappedAndReset()
    {
        var s = new RecognitionScheduler();
        Assert.Equal(2, s.DidFail(T0));
        Assert.Equal(4, s.DidFail(T0));
        Assert.Equal(8, s.DidFail(T0));
        for (var i = 0; i < 10; i++) s.DidFail(T0);
        Assert.Equal(60, s.DidFail(T0));
        s.DidSucceed(null, T0);
        Assert.Equal(0, s.ConsecutiveErrors);
        Assert.True(Ready(s, T0));
    }

    [Fact]
    public void HonoursServiceRetryHintCapped()
    {
        var s = new RecognitionScheduler();
        s.DidSucceed(12, T0);
        Assert.False(Ready(s, T0.AddSeconds(11.9)));
        Assert.True(Ready(s, T0.AddSeconds(12)));
        s.DidSucceed(600, T0);
        Assert.True(Ready(s, T0.AddSeconds(60)));
    }

    [Fact]
    public void SoundResumedAllowsImmediateAttempt()
    {
        var s = new RecognitionScheduler();
        s.DidAttempt(T0);
        Assert.False(Ready(s, T0.AddSeconds(1), new Phase.Tracking(T0)));
        s.SoundResumed();
        Assert.True(Ready(s, T0.AddSeconds(1), new Phase.Tracking(T0)));
    }
}

public class TrackSwitcherTests
{
    [Fact]
    public void FirstMatchSwitchesImmediately()
    {
        var s = new TrackSwitcher();
        Assert.Equal(new TrackSwitcher.Decision.SwitchTo(Track("A")), s.Decide(Track("A"), false));
        Assert.Equal(new TrackSwitcher.Decision.SameTrack(), s.Decide(Track("A"), false));
    }

    [Fact]
    public void DifferentSongNeedsTwoMatches()
    {
        var s = new TrackSwitcher();
        s.Decide(Track("A"), false);
        Assert.Equal(new TrackSwitcher.Decision.Pending(Track("B")), s.Decide(Track("B"), false));
        Assert.True(s.IsConfirming);
        Assert.Equal(new TrackSwitcher.Decision.SwitchTo(Track("B")), s.Decide(Track("B"), false));
        Assert.Equal("B", s.CurrentId);
        Assert.False(s.IsConfirming);
    }

    [Fact]
    public void OneOffMismatchIsIgnored()
    {
        var s = new TrackSwitcher();
        s.Decide(Track("A"), false);
        s.Decide(Track("X"), false);
        Assert.Equal(new TrackSwitcher.Decision.SameTrack(), s.Decide(Track("A"), false));
        Assert.False(s.IsConfirming);
        Assert.Equal(new TrackSwitcher.Decision.Pending(Track("Y")), s.Decide(Track("Y"), false));
        Assert.Equal(new TrackSwitcher.Decision.Pending(Track("Z")), s.Decide(Track("Z"), false));   // replaces candidate
    }

    [Fact]
    public void AfterSilenceOneMatchIsEnough()
    {
        var s = new TrackSwitcher();
        s.Decide(Track("A"), false);
        Assert.Equal(new TrackSwitcher.Decision.SwitchTo(Track("B")), s.Decide(Track("B"), true));
    }

    [Fact]
    public void NoMatchDropsCandidate()
    {
        var s = new TrackSwitcher();
        s.Decide(Track("A"), false);
        s.Decide(Track("B"), false);
        s.NoMatch();
        Assert.Equal(new TrackSwitcher.Decision.Pending(Track("B")), s.Decide(Track("B"), false));
    }
}

public class StoreTests
{
    [Fact]
    public void TrackPrefsPersistAndDefaultsAreNotStored()
    {
        var paths = TempPaths();
        var a = new TrackPrefsStore(paths);
        a.Update("k1", p => p.LyricsOffset = 0.5);
        a.Update("k2", p => p.Instrumental = true);
        var b = new TrackPrefsStore(paths);
        Assert.Equal(0.5, b["k1"].LyricsOffset);
        Assert.True(b["k2"].Instrumental);
        Assert.Equal(new TrackPrefs(), b["nope"]);
        b.Update("k1", p => p.LyricsOffset = 0);
        Assert.DoesNotContain("k1", File.ReadAllText(paths.TrackPrefs));
    }

    [Fact]
    public void TrackPrefsCarryOverToTheSameSongUnderAnotherId()
    {
        var paths = TempPaths();
        static RecognizedTrack Song(string id, string title, string artist) => new(id, title, artist, null, null, null, 0);
        var video = Song("yt:abc", "Viva La Vida", "Coldplay");
        var a = new TrackPrefsStore(paths);
        a.Update(video, p => p.LyricsOffset = -1.5);
        // Another video, or a Shazam match, of the same song: same offset, saved forever.
        var b = new TrackPrefsStore(paths);
        Assert.Equal(-1.5, b.PrefsFor(Song("12345", "Viva la Vida (Remastered)", "Coldplay")).LyricsOffset);
        Assert.Equal(-1.5, b.PrefsFor(Song("yt:xyz", "Viva La Vida", "Coldplay feat. Someone")).LyricsOffset);
        Assert.Equal(new TrackPrefs(), b.PrefsFor(Song("9", "Yellow", "Coldplay")));
        // A song tuned under its own id keeps its own value; adjusting starts from what is shown.
        var shazam = Song("777", "Viva La Vida", "Coldplay");
        b.Update(shazam, p => p.LyricsOffset += 0.25);
        Assert.Equal(-1.25, b.PrefsFor(shazam).LyricsOffset);
        Assert.Equal(-1.5, b.PrefsFor(video).LyricsOffset);
    }

    [Fact]
    public async Task ChosenLyricsWinUnderAnyIdUntilReload()
    {
        var cache = new LyricsCache(TempPaths());
        var upstream = new CountingProvider(new Lyrics.Lyrics("auto", [new LyricLine(1, "a")], null));
        var p = new CachedLyricsProvider(upstream, cache);
        var one = new RecognizedTrack("yt:1", "Song", "Band", null, null, null, 0);
        var two = new RecognizedTrack("555", "Song", "Band", null, null, null, 0);
        Assert.Equal("auto", (await p.LyricsForAsync(one))?.Source);
        cache.PutChoice(new Lyrics.Lyrics("LRCLIB #9 picked", [new LyricLine(2, "b")], null), one, DateTime.UtcNow);
        Assert.Equal("LRCLIB #9 picked", (await p.LyricsForAsync(one))?.Source);
        Assert.Equal("LRCLIB #9 picked", (await p.LyricsForAsync(two))?.Source);
        cache.RemoveChoice(two);
        Assert.Equal("auto", (await p.LyricsForAsync(one))?.Source);
    }

    [Fact]
    public void HistoryDedupesCapsAndPersists()
    {
        var paths = TempPaths();
        var h = new HistoryStore(paths);
        h.Record(Track("A")); h.Record(Track("A")); h.Record(Track("B"));
        Assert.Equal(["B", "A"], h.All.Select(e => e.Track.Id));
        for (var i = 0; i < 250; i++) h.Record(Track($"t{i}"));
        Assert.Equal(HistoryStore.Limit, h.All.Count);
        Assert.Equal("t249", h.All[0].Track.Id);
        Assert.Equal(HistoryStore.Limit, new HistoryStore(paths).All.Count);
    }

    [Fact]
    public void LyricsCacheHitsMissesAndExpiry()
    {
        var cache = new LyricsCache(TempPaths());
        var t0 = DateTime.UnixEpoch.AddSeconds(1_000_000);
        var l = new Lyrics.Lyrics("s", [new LyricLine(1, "x")], null, duration: 200);
        Assert.Null(cache.Get("a", t0));
        cache.Put("a", l, t0);
        Assert.Equal(l, cache.Get("a", t0)?.Lyrics);
        cache.Put("b", null, t0);
        var miss = cache.Get("b", t0.AddHours(1));                         // known miss
        Assert.NotNull(miss);
        Assert.Null(miss.Lyrics);
        Assert.Null(cache.Get("b", t0 + LyricsCache.MissRetry + TimeSpan.FromSeconds(1)));   // retry later
        cache.Remove("a");
        Assert.Null(cache.Get("a", t0));
    }
}

public class LyricsChainTests
{
    [Fact]
    public async Task LocalFileMatchesArtistTitleOrTitle()
    {
        var paths = TempPaths();
        Directory.CreateDirectory(paths.LocalLyrics);
        await File.WriteAllTextAsync(Path.Combine(paths.LocalLyrics, "Coldplay - Viva la Vida.lrc"), "[00:01.00]mine");
        await File.WriteAllTextAsync(Path.Combine(paths.LocalLyrics, "Négoro Angin.lrc"), "[00:02.00]other");
        var local = new LocalLyricsProvider(paths.LocalLyrics);
        var viva = new RecognizedTrack("1", "Viva La Vida", "Coldplay", null, null, null, 0);
        var negoro = new RecognizedTrack("2", "Negoro Angin", "Muslih Fvnky", null, null, null, 0);
        Assert.Equal("mine", (await local.LyricsForAsync(viva))?.Lines[0].Text);
        Assert.Equal("other", (await local.LyricsForAsync(negoro))?.Lines[0].Text);
        Assert.Null(await local.LyricsForAsync(Track("zzz")));
    }

    [Fact]
    public async Task ChainUsesFirstHit()
    {
        var a = new CountingProvider(null);
        var b = new CountingProvider(new Lyrics.Lyrics("b", [], "p"));
        var c = new CountingProvider(null);
        var l = await new ChainLyricsProvider([a, b, c]).LyricsForAsync(Track("x"));
        Assert.Equal("b", l?.Source);
        Assert.Equal((1, 1, 0), (a.Calls, b.Calls, c.Calls));
    }

    [Fact]
    public async Task CachedProviderCallsUpstreamOnceIncludingMisses()
    {
        var cache = new LyricsCache(TempPaths());
        var hit = new CountingProvider(new Lyrics.Lyrics("u", [], "p"));
        var p = new CachedLyricsProvider(hit, cache);
        await p.LyricsForAsync(Track("x")); await p.LyricsForAsync(Track("x"));
        Assert.Equal(1, hit.Calls);
        var miss = new CountingProvider(null);
        var q = new CachedLyricsProvider(miss, cache);
        await q.LyricsForAsync(Track("y")); await q.LyricsForAsync(Track("y"));
        Assert.Equal(1, miss.Calls);
    }
}

public class LogTests
{
    /// <summary>Fake songs from the engine tests must not end up in the real log.</summary>
    [Fact]
    public void TestsDoNotWriteToTheRealLog() => Assert.False(Log.Enabled);
}
