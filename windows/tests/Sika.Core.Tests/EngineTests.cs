using Sika.Core.Audio;
using Sika.Core.Lyrics;
using Sika.Core.Playback;
using Sika.Core.Recognition;
using Sika.Core.Store;
using static Sika.Core.Tests.Signals;

namespace Sika.Core.Tests;

/// <summary>Engine tests run one at a time: they are timing-based.</summary>
[CollectionDefinition("Engine", DisableParallelization = true)]
public sealed class EngineCollection;

[Collection("Engine")]
public class EngineTests
{
    internal static NowPlayingEngine.Options Fast(double tracking = 0.1, double early = 0.1, double confirm = 0.1)
    {
        var o = new NowPlayingEngine.Options { TickInterval = 0.02, CaptureCheck = () => CaptureStatus.Working };
        o.Scheduler.MinClipSeconds = 0.2;
        o.Scheduler.SearchInterval = 0.1;
        o.Scheduler.ConfirmInterval = confirm;
        o.Scheduler.EarlyInterval = early;
        o.Scheduler.TrackingInterval = tracking;
        o.Scheduler.BackoffBase = 0.5;
        return o;
    }

    private static (NowPlayingEngine, FakeSource) Make(IRecognizer rec, ILyricsProvider? lyrics = null, AppPaths? paths = null,
                                                      NowPlayingEngine.Options? options = null, LyricsCache? cache = null)
    {
        var src = new FakeSource();
        paths ??= TempPaths();
        var e = new NowPlayingEngine(src, rec, lyrics ?? new StaticLyrics(), new TrackPrefsStore(paths), new HistoryStore(paths),
                                     cache, options ?? Fast());
        return (e, src);
    }

    [Fact]
    public async Task IdentifiesLoadsLyricsTracksAndPausesOnSilence()
    {
        var track = new RecognizedTrack("k1", "Song", "Artist", null, null, null, 10);
        var o = new NowPlayingEngine.Options { CaptureCheck = () => CaptureStatus.Working };
        o.Scheduler.MinClipSeconds = 0.2;
        var (engine, source) = Make(new ScriptedRecognizer(ScriptedRecognizer.Match(track)), options: o);
        engine.Start();
        source.Push(Melody(5));       // 5 s clip → offset 10 + 5 = position 15

        Assert.True(await WaitUntil(3, () => engine.Snapshot.Lyrics is not null, 50));
        var s = engine.Snapshot;
        Assert.Equal(PlaybackStatus.Tracking, s.Status);
        Assert.Equal(track, s.Track);
        Assert.True(Math.Abs(s.Position - 15) < 1.0);
        Assert.True(await WaitUntil(1, () => engine.Snapshot.CurrentLine?.Text == "first", 50));

        // Silence for longer than the 1.5 s hold → paused, clock frozen.
        source.Push(new short[1_600]);
        Assert.True(await WaitUntil(3, () => engine.Snapshot.Status == PlaybackStatus.Paused, 50));
        var frozen = engine.Snapshot.Position;
        await Task.Delay(300);
        Assert.Equal(frozen, engine.Snapshot.Position);
        engine.Stop();
    }

    [Fact]
    public async Task SwitchesOnlyAfterTwoMatches()
    {
        var rec = new ScriptedRecognizer(ScriptedRecognizer.Match(Track("A")), ScriptedRecognizer.Match(Track("A")),
            ScriptedRecognizer.Match(Track("B")), ScriptedRecognizer.Match(Track("A")),
            ScriptedRecognizer.Match(Track("B")), ScriptedRecognizer.Match(Track("B")));
        var (engine, src) = Make(rec);
        engine.Start();
        src.Push(Melody(5));
        Assert.True(await WaitUntil(3, () => engine.Snapshot.Track?.Id == "A"));
        // A, A, B (pending), A (cancels), B (pending), B (switch)
        Assert.True(await WaitUntil(3, () => engine.Snapshot.Track?.Id == "B"));
        Assert.True(rec.Calls >= 6);
        Assert.Equal(["B", "A"], engine.History!.All.Select(e => e.Track.Id));
        engine.Stop();
    }

    [Fact]
    public async Task OffsetShiftsLineAndPersists()
    {
        var paths = TempPaths();
        var (engine, src) = Make(new ScriptedRecognizer(ScriptedRecognizer.Match(Track("A"))), paths: paths);
        engine.Start();
        src.Push(Melody(5));                     // position ≈ 15 → "first"
        Assert.True(await WaitUntil(3, () => engine.Snapshot.CurrentLine?.Text == "first"));
        engine.AdjustOffset(20);                 // 35 → "second"
        Assert.True(await WaitUntil(1, () => engine.Snapshot.CurrentLine?.Text == "second"));
        Assert.Equal(20, new TrackPrefsStore(paths)["A"].LyricsOffset);
        engine.Stop();
    }

    [Fact]
    public async Task ForgetsSongPastLyricsDuration()
    {
        var o = Fast();
        o.TrackEndGrace = 1;
        var (engine, src) = Make(new ScriptedRecognizer(ScriptedRecognizer.Match(Track("A", offset: 40)), ScriptedRecognizer.NoMatch),
                                 new StaticLyrics(34), options: o);
        engine.Start();
        src.Push(Melody(5));                     // position ≈ 45 > 34 + 1
        Assert.True(await WaitUntil(3, () => engine.Snapshot.Track?.Id == "A"));
        Assert.True(await WaitUntil(3, () => engine.Snapshot.Track is null && engine.Snapshot.Status == PlaybackStatus.Searching));
        engine.Stop();
    }

    /// LRCLIB said 3 s for a 3½-minute song: the song "ended" at once and recognitions looped (Shazam 429).
    [Fact]
    public async Task IgnoresBogusLyricsDuration()
    {
        var o = Fast();
        o.TrackEndGrace = 1;
        o.DropAfterMisses = 1000;
        var (engine, src) = Make(new ScriptedRecognizer(ScriptedRecognizer.Match(Track("A", offset: 20)), ScriptedRecognizer.NoMatch),
                                 new StaticLyrics(3), options: o);
        engine.Start();
        src.Push(Melody(5));
        Assert.True(await WaitUntil(3, () => engine.Snapshot.Track?.Id == "A"));
        await Task.Delay(1000);
        Assert.Equal("A", engine.Snapshot.Track?.Id);   // still the same song, not forgotten
        engine.Stop();
    }

    [Fact]
    public void TrustedDuration()
    {
        var lines = LrcParser.Parse("[00:10]a\n[03:34]b");
        Assert.Null(new Lyrics.Lyrics("", lines, null, duration: 3).TrustedDuration);
        Assert.Null(new Lyrics.Lyrics("", lines, null, duration: 200).TrustedDuration);   // before the last line
        Assert.Equal(220, new Lyrics.Lyrics("", lines, null, duration: 220).TrustedDuration);
        Assert.Null(new Lyrics.Lyrics("", [], "x", duration: 12).TrustedDuration);
        Assert.Equal(180, new Lyrics.Lyrics("", [], "x", duration: 180).TrustedDuration);
        Assert.Null(new Lyrics.Lyrics("", lines, null).TrustedDuration);
    }

    [Fact]
    public async Task BacksOffAfterErrors()
    {
        var rec = new ScriptedRecognizer(ScriptedRecognizer.Fail);
        var (engine, src) = Make(rec);
        engine.Start();
        src.Push(Melody(5));
        await Task.Delay(1300);
        // Without backoff ≈ 12 attempts in 1.3 s; with 0.5, 1, 2 s backoff: at most 3.
        Assert.InRange(rec.Calls, 1, 3);
        engine.Stop();
    }

    [Fact]
    public async Task BecomesUncertainAfterMisses()
    {
        var o = Fast();
        o.UncertainAfterMisses = 2;
        var (engine, src) = Make(new ScriptedRecognizer(ScriptedRecognizer.Match(Track("A")), ScriptedRecognizer.NoMatch), options: o);
        engine.Start();
        src.Push(Melody(5));
        Assert.True(await WaitUntil(3, () => engine.Snapshot.Status == PlaybackStatus.Uncertain));
        Assert.Equal("A", engine.Snapshot.Track?.Id);       // keeps the song and lyrics meanwhile
        engine.Stop();
    }

    [Fact]
    public async Task SyncToLineAndSetOffset()
    {
        var paths = TempPaths();
        var (engine, src) = Make(new ScriptedRecognizer(ScriptedRecognizer.Match(Track("A"))), paths: paths, options: Fast(tracking: 5, early: 5));
        engine.Start();
        src.Push(Melody(5));                                 // position ≈ 15 → "first" (12 s)
        Assert.True(await WaitUntil(3, () => engine.Snapshot.CurrentLine?.Text == "first"));
        engine.SyncToLine(2);                                // "second" (30 s) is being sung now
        Assert.True(await WaitUntil(1, () => engine.Snapshot.CurrentLine?.Text == "second"));
        Assert.True(Math.Abs(engine.Snapshot.LyricsOffset - 15) < 0.5);
        Assert.True(Math.Abs(new TrackPrefsStore(paths)["A"].LyricsOffset - engine.Snapshot.LyricsOffset) < 0.001);
        engine.SetOffset(0);
        Assert.True(await WaitUntil(1, () => engine.Snapshot.CurrentLine?.Text == "first"));
        engine.Stop();
    }

    [Fact]
    public async Task UseLyricsReplacesAndIsCached()
    {
        var paths = TempPaths();
        var cache = new LyricsCache(paths);
        var (engine, src) = Make(new ScriptedRecognizer(ScriptedRecognizer.Match(Track("A"))), paths: paths,
                                 options: Fast(tracking: 5, early: 5), cache: cache);
        engine.Start();
        src.Push(Melody(5));
        Assert.True(await WaitUntil(3, () => engine.Snapshot.Lyrics is not null));
        var chosen = new Lyrics.Lyrics("LRCLIB #77", LrcParser.Parse("[00:10]東京"), null);
        engine.UseLyrics(chosen);
        Assert.True(await WaitUntil(1, () => engine.Snapshot.Lyrics?.Source == "LRCLIB #77"));
        Assert.Equal("dōng jīng", engine.Snapshot.Lyrics?.Lines[0].Pronunciation);   // pronunciation added
        Assert.Equal("LRCLIB #77", cache.Get("A", DateTime.UtcNow)?.Lyrics?.Source);
        engine.Stop();
    }

    [Fact]
    public async Task IdentifyingWhileSearchingNotWhileTracking()
    {
        // ~1 s of failed searching (10 × 0.1 s) so the identifying state is easy to observe.
        var steps = Enumerable.Repeat(ScriptedRecognizer.NoMatch, 10).Append(ScriptedRecognizer.Match(Track("A"))).ToArray();
        var (engine, src) = Make(new ScriptedRecognizer(steps));
        engine.Start();
        Assert.False(engine.Snapshot.IsIdentifying);          // no audio yet
        src.Push(Melody(5));
        Assert.True(await WaitUntil(2, () => engine.Snapshot.IsIdentifying));
        Assert.True(await WaitUntil(3, () => engine.Snapshot.Track?.Id == "A"));
        Assert.True(await WaitUntil(1, () => !engine.Snapshot.IsIdentifying));
        // Routine re-checks of the known song keep it off.
        await Task.Delay(400);
        Assert.False(engine.Snapshot.IsIdentifying);
        engine.Stop();
    }

    [Fact]
    public async Task IdentifyingWhileConfirmingANewSong()
    {
        var rec = new ScriptedRecognizer(ScriptedRecognizer.Match(Track("A")), ScriptedRecognizer.Match(Track("B")));
        var (engine, src) = Make(rec, options: Fast(confirm: 0.6));
        engine.Start();
        src.Push(Melody(5));
        Assert.True(await WaitUntil(3, () => engine.Snapshot.Track?.Id == "A"));
        Assert.True(await WaitUntil(2, () => engine.Snapshot.IsIdentifying && engine.Snapshot.Track?.Id == "A"));
        Assert.True(await WaitUntil(3, () => engine.Snapshot.Track?.Id == "B"));
        Assert.True(await WaitUntil(1, () => !engine.Snapshot.IsIdentifying));
        engine.Stop();
    }

    [Fact]
    public async Task OneOffMatchAtAnotherPartOfTheSongDoesNotMoveTheLyrics()
    {
        // Shazam places one clip 30 s later (a repeated chorus), then agrees with the clock again.
        var rec = new ScriptedRecognizer(ScriptedRecognizer.Match(Track("A", 10)), ScriptedRecognizer.Match(Track("A", 40)),
                                         ScriptedRecognizer.Match(Track("A", 10)));
        var (engine, src) = Make(rec);
        engine.Start();
        src.Push(Melody(5));                                   // position ≈ 15
        Assert.True(await WaitUntil(3, () => engine.Snapshot.Track?.Id == "A"));
        Assert.True(await Stays(1.0, () => engine.Snapshot.Position < 20));
        Assert.True(rec.Calls >= 3);
        engine.Stop();
    }

    [Fact]
    public async Task JumpHeardTwiceInARowMovesTheLyrics()
    {
        // A real seek: every match after the first puts the song 30 s later.
        var rec = new ScriptedRecognizer(ScriptedRecognizer.Match(Track("A", 10)), ScriptedRecognizer.Match(Track("A", 40)));
        var (engine, src) = Make(rec);
        engine.Start();
        src.Push(Melody(5));
        Assert.True(await WaitUntil(3, () => engine.Snapshot.Position > 40));
        Assert.True(Math.Abs(engine.Snapshot.Position - 45) < 1.5);
        engine.Stop();
    }

    [Fact]
    public async Task MediaControlsSongChangeReidentifiesAndSwitchesOnOneMatch()
    {
        var hint = new MediaHint("chrome.exe", "Video 1", "Channel", true);
        var o = Fast(tracking: 30, early: 30);                // no routine re-match during the test
        o.MediaHint = () => hint;
        o.HintListenSeconds = 3;
        var rec = new ScriptedRecognizer(ScriptedRecognizer.Match(Track("A")), ScriptedRecognizer.Match(Track("B")));
        var (engine, src) = Make(rec, options: o);
        engine.Start();
        src.Push(Melody(5));
        Assert.True(await WaitUntil(3, () => engine.Snapshot.Track?.Id == "A"));
        Assert.True(await Stays(0.5, () => rec.Calls == 1));    // nothing changed: no extra request

        hint = hint with { Title = "Video 2" };                 // the browser moved on to the next video
        src.Push(Melody(4));
        Assert.True(await WaitUntil(2, () => engine.Snapshot.IsIdentifying && engine.Snapshot.Track?.Id == "A"));
        Assert.True(await WaitUntil(5, () => engine.Snapshot.Track?.Id == "B"));
        Assert.Equal(2, rec.Calls);                             // one match was enough
        engine.Stop();
    }

    [Fact]
    public async Task QuietPassageKeepsTheClockRunningWhileTheSameItemPlays()
    {
        var hint = new MediaHint("Spotify", "Song A", "Artist", true);
        var o = Fast(tracking: 30, early: 30);
        o.MediaHint = () => hint;
        var (engine, src) = Make(new ScriptedRecognizer(ScriptedRecognizer.Match(Track("A"))), options: o);
        engine.Start();
        src.Push(Melody(5));
        Assert.True(await WaitUntil(3, () => engine.Snapshot.Lyrics is not null));

        src.Push(new short[1_600]);                             // a very quiet passage, longer than the 1.5 s hold
        Assert.True(await Stays(2.0, () => engine.Snapshot.Status == PlaybackStatus.Tracking));
        var p1 = engine.Snapshot.Position;
        await Task.Delay(300);
        Assert.True(engine.Snapshot.Position > p1 + 0.2);      // the clock kept running

        hint = hint with { Playing = false };                   // now the user paused it
        Assert.True(await WaitUntil(1, () => engine.Snapshot.Status == PlaybackStatus.Paused));
        var frozen = engine.Snapshot.Position;
        await Task.Delay(300);
        Assert.Equal(frozen, engine.Snapshot.Position);
        engine.Stop();
    }

    [Fact]
    public async Task ChangedEventFires()
    {
        var (engine, src) = Make(new ScriptedRecognizer(ScriptedRecognizer.Match(Track("A"))));
        var seen = new List<NowPlaying>();
        engine.Changed += np => { lock (seen) seen.Add(np); };
        engine.Start();
        src.Push(Melody(5));
        Assert.True(await WaitUntil(3, () => { lock (seen) return seen.Any(n => n.Track?.Id == "A" && n.Lyrics is not null); }));
        engine.Stop();
    }
}

[Collection("Engine")]
public class CaptureHealthTests
{
    [Fact]
    public void WorkingNeverWarnsEvenAfterLongSilence()
    {
        // Nothing playing for an hour must not say "can't hear your PC".
        Assert.False(CaptureHealth.LooksBlocked(CaptureStatus.Working, 3600, false));
        Assert.False(CaptureHealth.LooksBlocked(CaptureStatus.Working, 3600, true));
    }

    [Fact]
    public void FailedWarnsQuickly()
    {
        Assert.False(CaptureHealth.LooksBlocked(CaptureStatus.Failed, 1, false));
        Assert.True(CaptureHealth.LooksBlocked(CaptureStatus.Failed, 3, false));
    }

    [Fact]
    public void UnknownOnlyWarnsIfNothingWasEverHeard()
    {
        Assert.False(CaptureHealth.LooksBlocked(CaptureStatus.Unknown, 59, false));
        Assert.True(CaptureHealth.LooksBlocked(CaptureStatus.Unknown, 60, false));
        Assert.False(CaptureHealth.LooksBlocked(CaptureStatus.Unknown, 3600, true));   // a song ended
    }

    private static (NowPlayingEngine, FakeSource) Engine(CaptureStatus s, double unknownAfter = 0.3)
    {
        var o = new NowPlayingEngine.Options
        {
            TickInterval = 0.02, CaptureCheck = () => s, BlockedAfterFailed = 0.2, BlockedAfterUnknown = unknownAfter,
        };
        var src = new FakeSource();
        return (new NowPlayingEngine(src, new ScriptedRecognizer(ScriptedRecognizer.NoMatch), new StaticLyrics(), options: o), src);
    }

    [Fact]
    public async Task WorkingAndSilentIsNotBlocked()
    {
        var (e, _) = Engine(CaptureStatus.Working);
        e.Start();                                       // no audio at all = the PC is silent
        Assert.True(await Stays(0.8, () => !e.Snapshot.AudioLooksBlocked));
        Assert.Equal(CaptureStatus.Working, e.CaptureStatus);
        e.Stop();
    }

    [Fact]
    public async Task FailedAndSilentIsBlocked()
    {
        var (e, _) = Engine(CaptureStatus.Failed);
        e.Start();
        Assert.True(await WaitUntil(2, () => e.Snapshot.AudioLooksBlocked));
        e.Stop();
    }

    [Fact]
    public async Task UnknownAfterRealSoundIsNotBlocked()
    {
        var (e, src) = Engine(CaptureStatus.Unknown);
        e.Start();
        src.Push(Melody(1));                             // something was heard…
        await Task.Delay(100);
        src.Push(new short[16_000]);                     // …then the music stopped
        Assert.True(await Stays(0.8, () => !e.Snapshot.AudioLooksBlocked));
        e.Stop();
    }

    [Fact]
    public async Task UnknownAndNeverHeardIsBlocked()
    {
        var (e, _) = Engine(CaptureStatus.Unknown);
        e.Start();
        Assert.True(await WaitUntil(2, () => e.Snapshot.AudioLooksBlocked));
        e.Stop();
    }
}

/// <summary>"Listen to Microphone" (mirrors the Mac's MicrophoneInputTests).</summary>
[Collection("Engine")]
public class MicrophoneInputTests
{
    [Fact]
    public void BlockedWordingFollowsTheInput()
    {
        var s = new NowPlaying { Status = PlaybackStatus.Searching, AudioLooksBlocked = true };
        Assert.Equal(PanelContent.CantHearTitle, PanelContent.Make(s)?.Primary);
        var c = PanelContent.Make(s with { Input = AudioInput.Microphone });
        Assert.Equal("Sika can’t hear the microphone", c?.Primary);
        Assert.Equal("Open microphone settings", c?.Secondary);
        Assert.True(c?.NeedsAction);
    }

    private static (NowPlayingEngine, FakeSource) Engine(CaptureStatus s)
    {
        var o = new NowPlayingEngine.Options { TickInterval = 0.02, CaptureCheck = () => s, BlockedAfterFailed = 0.2 };
        var src = new FakeSource { Input = AudioInput.Microphone };
        return (new NowPlayingEngine(src, new ScriptedRecognizer(ScriptedRecognizer.NoMatch), new StaticLyrics(), options: o), src);
    }

    [Fact]
    public void SnapshotSaysMicrophone()
    {
        var (e, _) = Engine(CaptureStatus.Working);
        Assert.Equal(AudioInput.Microphone, e.Input);
        e.Start();
        Assert.Equal(AudioInput.Microphone, e.Snapshot.Input);
        e.Stop();
        Assert.Equal(AudioInput.Microphone, e.Snapshot.Input);     // still known after stopping
    }

    [Fact]
    public async Task BlockedMicrophoneIsBlocked()
    {
        var (e, _) = Engine(CaptureStatus.Failed);           // e.g. Windows' microphone privacy switch is off
        e.Start();
        Assert.True(await WaitUntil(2, () => e.Snapshot.AudioLooksBlocked));
        Assert.Equal("Sika can’t hear the microphone", PanelContent.Make(e.Snapshot)?.Primary);
        e.Stop();
    }
}

/// <summary>"The PC, else the microphone" (mirrors the Mac's FallbackSourceTests).</summary>
[Collection("Engine")]
public class FallbackSourceTests
{
    private static readonly DateTime T0 = new(2026, 11, 14, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ArbiterPrefersThePcWhileItIsAudible()
    {
        var a = new InputArbiter();
        Assert.Equal(AudioInput.Microphone, a.Active(T0));               // nothing heard from the PC yet
        a.SystemAudio(-70, T0);
        Assert.Equal(AudioInput.Microphone, a.Active(T0));               // a quiet PC doesn't count
        a.SystemAudio(-20, T0);
        Assert.Equal(AudioInput.SystemAudio, a.Active(T0));              // switches back at once
        Assert.Equal(AudioInput.SystemAudio, a.Active(T0.AddSeconds(2.9)));
        Assert.Equal(AudioInput.Microphone, a.Active(T0.AddSeconds(3)));
    }

    [Fact]
    public void PassesOnOneSourceAtATime()
    {
        var now = T0;
        var pc = new FakeSource();
        var mic = new FakeSource { Input = AudioInput.Microphone, Status = CaptureStatus.Failed };
        var src = new FallbackAudioSource(pc, mic, now: () => now);
        var output = new List<double>();                                // level of each delivered chunk
        src.Start(s => output.Add(AudioRing.LevelDb(s)));
        var loud = Melody(0.2);

        pc.Push(loud);                                                  // the PC plays → passed on
        mic.Push(loud);                                                 // the room → ignored meanwhile
        Assert.Single(output);
        Assert.True(output[0] > -50);
        Assert.Equal(AudioInput.SystemAudio, src.Input);
        Assert.Equal(CaptureStatus.Working, src.Status);                // health of the input in use

        now = T0.AddSeconds(4);                                         // the PC has been quiet for 4 s
        pc.Push(new short[3_200]);
        Assert.Equal(AudioInput.Microphone, src.Input);
        Assert.Equal(CaptureStatus.Failed, src.Status);
        Assert.Equal(2, output.Count);
        Assert.True(output[1] <= -119);                                 // mic silent so far → digital silence
        mic.Push(loud);
        Assert.Equal(3, output.Count);
        Assert.True(output[2] > -50);                                   // the room is passed on now
        pc.Push(new short[3_200]);
        Assert.Equal(3, output.Count);                                  // the mic delivers, so no filler

        pc.Push(loud);                                                  // the PC plays again → back at once
        Assert.Equal(AudioInput.SystemAudio, src.Input);
        Assert.Equal(4, output.Count);
        src.Stop();
    }

    [Fact]
    public async Task EngineFollowsTheInputInUse()
    {
        var o = new NowPlayingEngine.Options { TickInterval = 0.02, CaptureCheck = () => CaptureStatus.Working };
        var src = new FakeSource();
        var e = new NowPlayingEngine(src, new ScriptedRecognizer(ScriptedRecognizer.NoMatch), new StaticLyrics(), options: o);
        e.Start();
        Assert.Equal(AudioInput.SystemAudio, e.Snapshot.Input);
        src.Input = AudioInput.Microphone;
        Assert.True(await WaitUntil(2, () => e.Snapshot.Input == AudioInput.Microphone));
        e.Stop();
    }
}
