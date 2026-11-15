using System.Text.Json;
using Sika.Core.Audio;
using Sika.Core.Lyrics;
using Sika.Core.Player;
using Sika.Core.Playback;
using Sika.Core.Recognition;
using Sika.Core.Store;
using static Sika.Core.Tests.Signals;

namespace Sika.Core.Tests;

// Mirrors Tests/SikaCoreTests/PlayerTests.swift.

public class TickLockTests
{
    private static readonly DateTime T0 = DateTime.UnixEpoch.AddSeconds(5000);
    /// <summary>How late each whole-second tick arrived from Pear Desktop (ms), measured on 2026-11-14.</summary>
    private static readonly int[] MeasuredLag = [125, 190, 250, 48, 112, 172, 242, 40, 98, 164, 215, 43, 114, 172, 235, 40,
                                                94, 161, 213, 15, 78, 139, 203, 0, 63, 126, 189, 249, 46, 112, 170, 235];

    /// <summary>Song at 0 s at T0; tick n arrives n seconds later plus its lag.</summary>
    private static void Feed(TickLock lk, int from = 1, int count = 1)
    {
        for (var i = 0; i < count; i++)
        {
            var n = from + i;
            lk.Report(n, T0.AddSeconds(n + MeasuredLag[i % MeasuredLag.Length] / 1000.0));
        }
    }

    [Fact]
    public void LocksOntoTheEarliestTickWithinAFewTicks()
    {
        var lk = new TickLock();
        lk.NewSong(playing: true);
        Assert.Null(lk.Position(T0));                                   // nothing known before the first tick
        Feed(lk, count: 20);
        var est = lk.Position(T0.AddSeconds(20.5))!.Value;
        Assert.True(est <= 20.5 && est > 20.5 - 0.07, $"{est}");      // never ahead, under 70 ms behind
    }

    [Fact]
    public void FirstTickAloneIsAtMostOneStepBehind()
    {
        var lk = new TickLock();
        lk.NewSong(playing: true);
        Feed(lk, count: 1);                                             // tick 1, 125 ms late
        var est = lk.Position(T0.AddSeconds(1.5))!.Value;
        Assert.True(Math.Abs(est - (1.5 - 0.125)) < 0.001, $"{est}");
    }

    [Fact]
    public void ASeekStartsOver()
    {
        var lk = new TickLock();
        lk.NewSong(playing: true);
        Feed(lk, count: 10);
        lk.Report(100.3, T0.AddSeconds(11));                            // fractional seek report
        var est = lk.Position(T0.AddSeconds(12))!.Value;
        Assert.True(Math.Abs(est - 101.3) < 0.001, $"{est}");
    }

    [Fact]
    public void PauseFreezesAndPlayContinuesFromTheFineEstimate()
    {
        var lk = new TickLock();
        lk.NewSong(playing: true);
        Feed(lk, count: 10);
        var pauseAt = T0.AddSeconds(10.6);
        lk.SetPlaying(false, 10, pauseAt);                              // the player rounds down
        var frozen = lk.Position(pauseAt.AddSeconds(30))!.Value;
        Assert.True(frozen > 10.5 && frozen <= 10.6, $"{frozen}");
        var playAt = pauseAt.AddSeconds(30);
        lk.SetPlaying(true, 10, playAt);
        var est = lk.Position(playAt.AddSeconds(2))!.Value;
        Assert.True(Math.Abs(est - (frozen + 2)) < 0.001, $"{est}");
    }

    [Fact]
    public void PlayAfterASeekWhilePausedUsesThePlayersPosition()
    {
        var lk = new TickLock();
        lk.NewSong(playing: true);
        Feed(lk, count: 5);
        lk.SetPlaying(false, 5, T0.AddSeconds(5.5));
        lk.SetPlaying(true, 80, T0.AddSeconds(9));
        Assert.Equal(81, lk.Position(T0.AddSeconds(10)));
    }
}

public class PearDesktopTests
{
    private static readonly DateTime T0 = DateTime.UnixEpoch.AddSeconds(9000);

    [Fact]
    public void ParsesTheMessagesSikaUses()
    {
        // Shapes as captured from Pear Desktop 3.12 (extra fields trimmed).
        var info = PearEvent.Parse("""
            {"type":"PLAYER_INFO","song":{"title":"I Love You Baby","artist":"Paul Anka","songDuration":226,
             "videoId":"RFLyozPOeVQ","elapsedSeconds":14,"isPaused":false,"views":1,"mediaType":"AUDIO"},
             "isPlaying":true,"muted":false,"position":14,"volume":49,"repeat":"NONE","shuffle":false}
            """);
        var i = Assert.IsType<PearEvent.Info>(info);
        Assert.True(i.IsPlaying);
        Assert.Equal(14, i.Position);
        Assert.Equal("yt:RFLyozPOeVQ", i.Song!.PlayerSong.Id);
        Assert.Equal(226, i.Song.PlayerSong.Duration);
        Assert.Equal(new PearEvent.PositionChanged(15), PearEvent.Parse("""{"type":"POSITION_CHANGED","position":15}"""));
        Assert.Equal(new PearEvent.State(false, 40), PearEvent.Parse("""{"type":"PLAYER_STATE_CHANGED","isPlaying":false,"position":40}"""));
        Assert.Null(PearEvent.Parse("""{"type":"VOLUME_CHANGED","volume":50,"muted":false}"""));
        Assert.Null(PearEvent.Parse("not json"));
        var changed = PearEvent.Parse("""
            {"type":"VIDEO_CHANGED","song":{"title":"T","artist":"A","songDuration":0,"videoId":"v1"},"position":0}
            """);
        var c = Assert.IsType<PearEvent.VideoChanged>(changed);
        Assert.Null(c.Song.PlayerSong.Duration);                        // 0 = unknown
    }

    [Fact]
    public void ModelFollowsTicksAndSongChanges()
    {
        var m = new PearDesktopModel();
        var song = new PearSong("T", "A", SongDuration: 200, VideoId: "v1", IsPaused: false);
        m.Apply(new PearEvent.VideoChanged(song), T0);
        var snap = m.Snapshot(PlayerLinkStatus.Connected, T0.AddSeconds(0.5));
        Assert.True(snap.CanLead && snap.IsPlaying && snap.Position is null);
        m.Apply(new PearEvent.PositionChanged(1), T0.AddSeconds(1.1));
        snap = m.Snapshot(PlayerLinkStatus.Connected, T0.AddSeconds(2.1));
        Assert.True(Math.Abs(snap.Position!.Value - 2) < 0.001);
        m.Apply(new PearEvent.State(false, 2), T0.AddSeconds(3));
        snap = m.Snapshot(PlayerLinkStatus.Connected, T0.AddSeconds(60));
        Assert.True(!snap.IsPlaying && snap.Status == PlayerLinkStatus.Connected);   // paused: no positions expected
    }

    /// <summary>Seek and play/pause reports use the video element's time, which ran on from the song before.</summary>
    [Fact]
    public void VideoTimeReportsDoNotMoveTheLyrics()
    {
        var m = new PearDesktopModel();
        m.Apply(new PearEvent.VideoChanged(new PearSong("Golden", "A", SongDuration: 195, VideoId: "g")), T0);
        for (var n = 1; n <= 5; n++) m.Apply(new PearEvent.PositionChanged(n), T0.AddSeconds(n + 0.05));
        m.Apply(new PearEvent.PositionChanged(266.6), T0.AddSeconds(5.5));                 // seek, video time
        var pos = m.Snapshot(PlayerLinkStatus.Connected, T0.AddSeconds(5.6)).Position!.Value;
        Assert.True(Math.Abs(pos - 5.55) < 0.001, $"{pos}");
        m.Apply(new PearEvent.PositionChanged(131), T0.AddSeconds(6.1));                   // next tick: song time
        pos = m.Snapshot(PlayerLinkStatus.Connected, T0.AddSeconds(6.6)).Position!.Value;
        Assert.True(Math.Abs(pos - 131.5) < 0.001, $"{pos}");
        m.Apply(new PearEvent.State(false, 266), T0.AddSeconds(7));
        pos = m.Snapshot(PlayerLinkStatus.Connected, T0.AddSeconds(30)).Position!.Value;
        Assert.True(Math.Abs(pos - 131.9) < 0.001, $"{pos}");                             // frozen at the estimate
        m.Apply(new PearEvent.State(true, 266), T0.AddSeconds(30));
        pos = m.Snapshot(PlayerLinkStatus.Connected, T0.AddSeconds(31)).Position!.Value;
        Assert.True(Math.Abs(pos - 132.9) < 0.001, $"{pos}");
    }

    [Fact]
    public void NoPositionsWhilePlayingMeansPearNeedsARestart()
    {
        var m = new PearDesktopModel();
        m.Apply(new PearEvent.Info(new PearSong("T", "A", VideoId: "v1"), true, 326), T0);
        Assert.Equal(PlayerLinkStatus.Connected, m.Snapshot(PlayerLinkStatus.Connected, T0.AddSeconds(3)).Status);
        var late = m.Snapshot(PlayerLinkStatus.Connected, T0.AddSeconds(5));
        Assert.True(late.Status == PlayerLinkStatus.NeedsRestart && !late.CanLead);
    }

    /// <summary>Seen live: after a song change, PLAYER_INFO said 822.1 s for a 245 s song (video-element time).</summary>
    [Fact]
    public void InfoPositionIsNotTrusted()
    {
        var m = new PearDesktopModel();
        m.Apply(new PearEvent.Info(new PearSong("Escape", "Muse", SongDuration: 211, VideoId: "e"), true, 40), T0);
        for (var n = 41; n <= 43; n++) m.Apply(new PearEvent.PositionChanged(n), T0.AddSeconds(n - 40 + 0.1));
        m.Apply(new PearEvent.Info(new PearSong("Minor Days", "Soundlanding", SongDuration: 245, VideoId: "m"), true, 822.1), T0.AddSeconds(4));
        var snap = m.Snapshot(PlayerLinkStatus.Connected, T0.AddSeconds(4.5));
        Assert.True(snap.CanLead && snap.IsPlaying && snap.Position is null);           // no position until a tick
        m.Apply(new PearEvent.PositionChanged(83), T0.AddSeconds(5));
        var pos = m.Snapshot(PlayerLinkStatus.Connected, T0.AddSeconds(5.5)).Position!.Value;
        Assert.True(Math.Abs(pos - 83.5) < 0.001, $"{pos}");
        m.Apply(new PearEvent.Info(m.Song, false, 900), T0.AddSeconds(6));               // same song, paused
        pos = m.Snapshot(PlayerLinkStatus.Connected, T0.AddSeconds(30)).Position!.Value;
        Assert.True(Math.Abs(pos - 84) < 0.001, $"{pos}");                               // frozen at the estimate
    }

    [Fact]
    public void EmptyInfoMeansNothingPlays()
    {
        var m = new PearDesktopModel();
        m.Apply(new PearEvent.Info(null, false, 0), T0);
        Assert.Null(m.Snapshot(PlayerLinkStatus.Connected, T0).Song);
    }
}

public class LrclibDurationTests
{
    private static LrclibProvider.Entry Entry(int id, bool synced, double duration)
    {
        var json = $$"""
            {"id":{{id}},"trackName":"Song","artistName":"A","albumName":null,"duration":{{duration}},
             "instrumental":false,"plainLyrics":"x","syncedLyrics":{{(synced ? "\"[00:01]x\"" : "null")}}}
            """;
        return JsonSerializer.Deserialize<LrclibProvider.Entry>(json)!;
    }

    [Fact]
    public void ClosestLengthWins()
    {
        var entries = new[] { Entry(1, true, 250), Entry(2, true, 226), Entry(3, true, 229) };
        Assert.Equal(2, LrclibProvider.Best(entries, "Song", "A", 226)?.Id);
        Assert.Equal(1, LrclibProvider.Best(entries, "Song", "A")?.Id);       // unknown: API order
    }

    [Fact]
    public void AnotherVersionLosesToPlainLyricsOfThisOne()
    {
        var entries = new[] { Entry(1, true, 300), Entry(2, false, 226) };
        Assert.Equal(2, LrclibProvider.Best(entries, "Song", "A", 226)?.Id);
    }

    [Fact]
    public void BogusShortLengthsAreIgnored()
    {
        var entries = new[] { Entry(1, true, 4), Entry(2, true, 240) };
        Assert.Equal(1, LrclibProvider.Best(entries, "Song", "A", 226)?.Id);
    }
}

internal sealed class FakePlayer : IPlayerLink
{
    public string Label => "Fake player";
    private readonly object _lock = new();
    private PlayerSnapshot _snap = new(PlayerLinkStatus.Connecting);
    public void Set(PlayerSnapshot s) { lock (_lock) _snap = s; }
    public void Start() { }
    public void Stop() { }
    public PlayerSnapshot Snapshot(DateTime now) { lock (_lock) return _snap; }
}

[Collection("Engine")]
public class EnginePlayerTests
{
    private static (NowPlayingEngine, FakeSource) MakeEngine(IRecognizer rec, FakePlayer player)
    {
        var o = new NowPlayingEngine.Options { TickInterval = 0.02, CaptureCheck = () => CaptureStatus.Working };
        o.Scheduler.MinClipSeconds = 0.2;
        o.Scheduler.SearchInterval = 0.1;
        o.Scheduler.ConfirmInterval = 0.1;
        o.Scheduler.EarlyInterval = 0.1;
        o.Scheduler.TrackingInterval = 0.1;
        var paths = TempPaths();
        var src = new FakeSource();
        var e = new NowPlayingEngine(src, rec, new StaticLyrics(), new TrackPrefsStore(paths), new HistoryStore(paths),
                                     options: o, player: player);
        return (e, src);
    }

    private static readonly PlayerSong Song = new("yt:abc", "Song", "Artist", Duration: 226);

    [Fact]
    public async Task FollowsThePlayerWithoutShazam()
    {
        var rec = new ScriptedRecognizer(ScriptedRecognizer.Match(Track("A")));
        var player = new FakePlayer();
        var (engine, src) = MakeEngine(rec, player);
        player.Set(new PlayerSnapshot(PlayerLinkStatus.Connected, Song, true, 13));
        engine.Start();
        src.Push(Melody(5));                                             // the PC is playing it, too
        Assert.True(await WaitUntil(2, () => engine.Snapshot.CurrentLine?.Text == "first"));
        var s = engine.Snapshot;
        Assert.True(s.FollowingPlayer && s.Status == PlaybackStatus.Tracking && s.Track?.Id == "yt:abc" && s.Track?.Duration == 226);
        player.Set(new PlayerSnapshot(PlayerLinkStatus.Connected, Song, true, 31));   // seek
        Assert.True(await WaitUntil(1, () => engine.Snapshot.CurrentLine?.Text == "second"));
        player.Set(new PlayerSnapshot(PlayerLinkStatus.Connected, Song, false, 31));
        Assert.True(await WaitUntil(1, () => engine.Snapshot.Status == PlaybackStatus.Paused));
        Assert.Equal(0, rec.Calls);
        engine.Stop();
    }

    [Fact]
    public async Task GoesBackToShazamWhenThePlayerIsGone()
    {
        var rec = new ScriptedRecognizer(ScriptedRecognizer.Match(Track("A")));
        var player = new FakePlayer();
        var (engine, src) = MakeEngine(rec, player);
        player.Set(new PlayerSnapshot(PlayerLinkStatus.Connected, Song, true, 5));
        engine.Start();
        Assert.True(await WaitUntil(2, () => engine.Snapshot.Track?.Id == "yt:abc"));
        player.Set(new PlayerSnapshot(PlayerLinkStatus.NotRunning));
        Assert.True(await WaitUntil(1, () => !engine.Snapshot.FollowingPlayer && engine.Snapshot.Player == PlayerLinkStatus.NotRunning));
        src.Push(Melody(5));
        Assert.True(await WaitUntil(3, () => engine.Snapshot.Track?.Id == "A"));
        Assert.True(rec.Calls >= 1);
        engine.Stop();
    }

    [Fact]
    public async Task APausedPlayerDoesNotTakeOverFromShazam()
    {
        var rec = new ScriptedRecognizer(ScriptedRecognizer.Match(Track("A")));
        var player = new FakePlayer();
        var (engine, src) = MakeEngine(rec, player);
        player.Set(new PlayerSnapshot(PlayerLinkStatus.Connected, Song, false, 40));
        engine.Start();
        src.Push(Melody(5));
        Assert.True(await WaitUntil(3, () => engine.Snapshot.Track?.Id == "A"));
        Assert.False(engine.Snapshot.FollowingPlayer);
        engine.Stop();
    }

    /// <summary>Windows only: the media controls hint is ignored while the player leads.</summary>
    [Fact]
    public async Task MediaControlsAreIgnoredWhileThePlayerLeads()
    {
        var rec = new ScriptedRecognizer(ScriptedRecognizer.Match(Track("A")));
        var player = new FakePlayer();
        var (engine, src) = MakeEngine(rec, player);
        var hint = new MediaHint("YouTube Music.exe", "Song", "Artist", true);
        engine.Settings.MediaHint = () => hint;
        player.Set(new PlayerSnapshot(PlayerLinkStatus.Connected, Song, true, 13));
        engine.Start();
        src.Push(Melody(5));
        Assert.True(await WaitUntil(2, () => engine.Snapshot.FollowingPlayer));
        hint = hint with { Title = "Another" };                          // would re-identify without the player
        src.Push(Melody(4));
        Assert.True(await Stays(0.8, () => !engine.Snapshot.IsIdentifying && engine.Snapshot.Track?.Id == "yt:abc"));
        Assert.Equal(0, rec.Calls);
        engine.Stop();
    }
}
