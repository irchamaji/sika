using System.Net.Http;
using System.Net.Sockets;
using Sika.Core.Audio;
using Sika.Core.Lyrics;
using Sika.Core.Player;
using Sika.Core.Recognition;
using Sika.Core.Store;
using Sika.Core.Support;

namespace Sika.Core.Playback;

/// <summary>
/// Shazam-only "now playing" engine (port of NowPlayingEngine.swift):
/// audio → ring buffer + silence gate → scheduled recognition → track switching → clock → lyrics → line.
/// </summary>
public sealed class NowPlayingEngine
{
    public sealed class Options
    {
        public RecognitionScheduler.Config Scheduler { get; set; } = new();
        public double ClipSeconds { get; set; } = 10;            // Shazam accepts 3–12 s
        /// <summary>Shorter clips once a song is known: in gapless mixes a re-match then hears less of the old song.</summary>
        public double TrackingClipSeconds { get; set; } = 7;
        public double SilenceThresholdDb { get; set; } = -50;
        public double SeekThreshold { get; set; } = 0.7;         // |drift| above this is logged as a seek/resync
        /// <summary>A re-match within this many seconds of the lyrics clock corrects it at once. A bigger jump must be
        /// heard twice in a row first: Shazam sometimes places a clip at a repeated part of the song (e.g. 15 s off),
        /// and one such match must not move the lyrics.</summary>
        public double MaxDirectCorrection { get; set; } = 1.0;
        public double FreshWindow { get; set; } = 30;            // after silence, a new song is accepted on 1 match
        public double TrackEndGrace { get; set; } = 8;           // position past lyrics duration → song over
        public int UncertainAfterMisses { get; set; } = 3;       // ≈30 s of no matches → Uncertain
        public int DropAfterMisses { get; set; } = 6;            // ≈60 s of no matches (no duration known) → forget song
        public double TickInterval { get; set; } = 0.1;
        /// <summary>How the "can't hear your PC" hint learns the capture status (injectable for tests). Null = ask the source.</summary>
        public Func<CaptureStatus>? CaptureCheck { get; set; }
        public double BlockedAfterFailed { get; set; } = 3;
        public double BlockedAfterUnknown { get; set; } = 60;
        /// <summary>What the OS media controls say is playing (null = no hint; Sika then works on sound alone).
        /// Read every tick, so it can be switched on and off while running.</summary>
        public Func<MediaHint?>? MediaHint { get; set; }
        /// <summary>After the media controls change item, listen this long (to the new audio only) before re-identifying.</summary>
        public double HintListenSeconds { get; set; } = 5;
        /// <summary>The followed player has been paused this long while the PC plays something else → recognise that.</summary>
        public double PlayerPauseHandover { get; set; } = 5;
    }

    /// <summary>Called whenever the displayed state changes, on the SynchronizationContext that called Start (the UI thread).</summary>
    public event Action<NowPlaying>? Changed;

    public Options Settings { get; }
    public HistoryStore? History { get; }
    private readonly IAudioSource _source;
    private readonly IPlayerLink? _player;
    private readonly IRecognizer _recognizer;
    private readonly ILyricsProvider _lyricsProvider;
    private readonly TrackPrefsStore? _prefs;
    private readonly LyricsCache? _lyricsCache;
    private readonly AudioRing _ring;

    private readonly object _lock = new();
    private NowPlaying _snapshot = new();
    private bool _reidentifyRequested;
    private bool _lyricsReloadRequested;
    private double? _pendingTrackingInterval;
    private CancellationTokenSource? _loopCts;
    private SynchronizationContext? _context;

    // Loop-owned state (only touched from the loop)
    private PlaybackClock _clock;
    private readonly RecognitionScheduler _scheduler;
    private readonly TrackSwitcher _switcher = new();
    private bool _wasSilent = true;
    private DateTime? _resumedAt;
    private DateTime _trackSince = DateTime.MinValue;
    private int _misses;
    private bool _warnedBlocked;
    private CaptureStatus _capture = CaptureStatus.Unknown;
    private DateTime _nextCaptureCheck = DateTime.MinValue;
    private bool _heardSound;
    private DateTime? _digitalSilenceSince;
    /// <summary>A user-requested re-identify is waiting for its result.</summary>
    private bool _userReidentifyPending;
    // Media hint (loop-owned)
    private string? _hintKey;                 // last item the media controls reported as playing
    private string? _hintKeyAtTrack;          // the item that was playing when the current song was (re)matched
    private DateTime? _hintChangedAt;         // the media controls moved to another item: re-identify from here
    private bool _holdingQuiet;               // quiet, but the same item still plays: clock keeps running
    /// <summary>A re-match put the song somewhere else; jump there only if the next match agrees.</summary>
    private (double Position, DateTime At)? _resyncCandidate;
    /// <summary>When the followed player paused (null while it plays).</summary>
    private DateTime? _playerPausedSince;

    /// <summary>Which kind of input the engine listens to.</summary>
    public AudioInput Input => _source.Input;

    /// <summary>Last known capture status (for diagnostics).</summary>
    public CaptureStatus CaptureStatus { get { lock (_lock) return _capture; } }

    public NowPlayingEngine(IAudioSource source, IRecognizer? recognizer = null, ILyricsProvider? lyrics = null,
                            TrackPrefsStore? prefs = null, HistoryStore? history = null, LyricsCache? lyricsCache = null,
                            Options? options = null, IPlayerLink? player = null)
    {
        _source = source;
        _player = player;
        _recognizer = recognizer ?? new ShazamRecognizer();
        _lyricsProvider = lyrics ?? new LrclibProvider();
        _prefs = prefs;
        History = history;
        _lyricsCache = lyricsCache;
        Settings = options ?? new Options();
        _scheduler = new RecognitionScheduler(Settings.Scheduler);
        _ring = new AudioRing(12, Settings.SilenceThresholdDb);
    }

    /// <summary>The standard setup: local .lrc files → cached LRCLIB, with prefs and history on disk.</summary>
    public static NowPlayingEngine Standard(AppPaths paths, IAudioSource source, Options? options = null, IPlayerLink? player = null)
    {
        var cache = new LyricsCache(paths);
        Directory.CreateDirectory(paths.LocalLyrics);
        var lyrics = new ChainLyricsProvider([new LocalLyricsProvider(paths.LocalLyrics), new CachedLyricsProvider(new LrclibProvider(), cache)]);
        return new NowPlayingEngine(source, lyrics: lyrics, prefs: new TrackPrefsStore(paths), history: new HistoryStore(paths),
                                    lyricsCache: cache, options: options, player: player);
    }

    public NowPlaying Snapshot
    {
        get
        {
            lock (_lock) return _snapshot with { Position = _clock.Position(), LevelDb = _ring.Level };
        }
    }

    public void Start()
    {
        _context = SynchronizationContext.Current;
        _source.Start(samples => _ring.Append(samples));
        Log.Info($"engine: listening to {_source.Label}; re-match every {(int)Settings.Scheduler.TrackingInterval}s"
                 + (_player is { } pl ? $"; following {pl.Label} while it plays" : ""));
        _player?.Start();
        Update(s => s with
        {
            Status = PlaybackStatus.Searching, Input = _source.Input, Player = _player is null ? null : PlayerLinkStatus.Connecting,
        });
        _loopCts = new CancellationTokenSource();
        var ct = _loopCts.Token;
        Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try { await Tick(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception e) { Log.Info($"engine: tick error: {e.Message}"); }
                try { await Task.Delay(TimeSpan.FromSeconds(Settings.TickInterval), ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }, ct);
    }

    /// <summary>Stops the loop (and the audio source if <paramref name="stopAudio"/>).</summary>
    public void Stop(bool stopAudio = false)
    {
        _loopCts?.Cancel();
        _loopCts = null;
        _player?.Stop();
        if (stopAudio) _source.Stop();
        Update(_ => new NowPlaying { Input = _source.Input });
    }

    // MARK: - User actions (any thread)

    /// <summary>Ask for a recognition as soon as there is enough audio.</summary>
    public void ReidentifyNow()
    {
        lock (_lock) _reidentifyRequested = true;
        Log.Info("engine: re-identify requested");
    }

    /// <summary>Change the steady re-match interval while running (applied on the next tick).</summary>
    public void SetTrackingInterval(double seconds)
    {
        lock (_lock) _pendingTrackingInterval = Math.Max(3, seconds);
    }

    /// <summary>Shift lyrics for the current song (saved per song). Positive = lyrics earlier.</summary>
    public void AdjustOffset(double delta)
    {
        if (Current.Track is not { } track) return;
        var id = track.Id;
        var newValue = Math.Round((Current.LyricsOffset + delta) * 100, MidpointRounding.AwayFromZero) / 100;
        if (_prefs is not null)
        {
            _prefs.Update(track, p => p.LyricsOffset = Math.Round((p.LyricsOffset + delta) * 100, MidpointRounding.AwayFromZero) / 100);
            newValue = _prefs.PrefsFor(track).LyricsOffset;
        }
        Update(s => s with { LyricsOffset = newValue });
        Log.Info($"engine: lyrics offset {newValue:+0.00;-0.00;+0.00}s for {id}");
    }

    public void ResetOffset() => SetOffset(0);

    /// <summary>Set the current song's lyrics offset to an exact value (saved per song).</summary>
    public void SetOffset(double seconds)
    {
        if (Current.Track is not { } track) return;
        var id = track.Id;
        var value = LyricsTiming.Rounded(seconds);
        _prefs?.Update(track, p => p.LyricsOffset = value);
        Update(s => s with { LyricsOffset = value });
        Log.Info($"engine: lyrics offset set to {value:+0.00;-0.00;+0.00}s for {id}");
    }

    /// <summary>"This line is being sung right now": shift the timing so <paramref name="index"/> becomes the current line.</summary>
    public void SyncToLine(int index)
    {
        var s = Snapshot;
        if (s.Lyrics is not { } lyrics || index < 0 || index >= lyrics.Lines.Count || s.Track is null) return;
        SetOffset(LyricsTiming.OffsetToShow(lyrics.Lines[index].Time, s.Position));
    }

    /// <summary>Use these lyrics for the current song from now on (e.g. picked from LRCLIB candidates).
    /// Saved as the song's choice, so they're used again whenever the song plays (under any id).</summary>
    public void UseLyrics(Lyrics.Lyrics lyrics)
    {
        if (Current.Track is not { } track) return;
        var id = track.Id;
        _lyricsCache?.Put(id, lyrics, DateTime.UtcNow);
        _lyricsCache?.PutChoice(lyrics, track, DateTime.UtcNow);
        var withPron = lyrics.WithPronunciation();
        var userInstrumental = _prefs?.PrefsFor(track).Instrumental ?? false;
        Update(s => s with { Lyrics = withPron, LineIndex = null, IsInstrumental = userInstrumental || lyrics.Instrumental });
        Log.Info($"engine: using lyrics {lyrics.Source} for {id}");
    }

    /// <summary>Mark/unmark the current song as instrumental (saved per song).</summary>
    public void SetInstrumental(bool on)
    {
        if (Current.Track is not { } track) return;
        _prefs?.Update(track, p => p.Instrumental = on);
        Update(s => s with { IsInstrumental = on || (s.Lyrics?.Instrumental ?? false) });
    }

    /// <summary>Forget cached lyrics (and the lyrics the user picked) for the current song and fetch again.</summary>
    public void ReloadLyrics()
    {
        if (Current.Track is not { } track) return;
        _lyricsCache?.Remove(track.Id);
        _lyricsCache?.RemoveChoice(track);
        lock (_lock) _lyricsReloadRequested = true;
    }

    // MARK: - Loop

    private NowPlaying Current { get { lock (_lock) return _snapshot; } }

    private async Task Tick(CancellationToken ct)
    {
        double? interval;
        lock (_lock) { interval = _pendingTrackingInterval; _pendingTrackingInterval = null; }
        if (interval is { } iv && iv != _scheduler.Settings.TrackingInterval)
        {
            _scheduler.Settings.TrackingInterval = iv;
            Log.Info($"engine: re-match interval set to {(int)iv}s");
        }
        var now = DateTime.UtcNow;
        var silent = _ring.IsSilent(now);
        var state = Current;

        // A music app that says what it plays (Pear Desktop) leads while it plays: no Shazam needed.
        var following = await FollowPlayer(now, silent, state, ct).ConfigureAwait(false);
        if (following)
        {
            lock (_lock) _reidentifyRequested = false;
            _hintChangedAt = null;                      // the media controls are not used while the player leads
        }
        state = Current;

        // Media hint: the media controls moved on to another item (next song, another video) → re-identify with
        // audio from that moment on, and accept the new song on one match. Shazam still decides what it is.
        var hint = following ? null : Settings.MediaHint?.Invoke();
        if (hint is { Playing: true })
        {
            if (_hintKey is not null && hint.Key != _hintKey)
            {
                _hintChangedAt = now;
                _resumedAt = now;
                Log.Info($"engine: media controls now show {hint}; re-identifying");
            }
            _hintKey = hint.Key;
        }
        // Quiet, but the item the song was matched on is still playing (a soft intro, bridge or fade): not a pause,
        // so the lyrics clock keeps running.
        var wasHolding = _holdingQuiet;
        _holdingQuiet = silent && state.Track is not null && hint is { Playing: true } && hint.Key == _hintKeyAtTrack;
        if (_holdingQuiet && !wasHolding) Log.Info($"engine: quiet, but {hint!.App} is still playing; clock keeps running");
        var paused = silent && !_holdingQuiet;

        // "Can't hear" hint. Pure digital silence happens both when capture is broken AND when nothing is playing,
        // so ask the capture for its real status instead of guessing from silence.
        if (_ring.Level > -119) { _heardSound = true; _digitalSilenceSince = null; }
        else _digitalSilenceSince ??= now;
        // The input in use can change while running (system audio ⇄ microphone fallback).
        var inputNow = _source.Input;
        if (inputNow != state.Input)
        {
            Update(s => s with { Input = inputNow });
            _nextCaptureCheck = now;                        // the capture that matters changed with it
        }
        if (now >= _nextCaptureCheck)
        {
            _nextCaptureCheck = now.AddSeconds(5);
            var c = Settings.CaptureCheck?.Invoke() ?? _source.Status;
            if (c != CaptureStatus)
            {
                lock (_lock) _capture = c;
                Log.Info($"engine: audio capture: {c}");
            }
        }
        var blocked = !following && CaptureHealth.LooksBlocked(CaptureStatus,
            _digitalSilenceSince is { } ds ? (now - ds).TotalSeconds : 0, _heardSound,
            Settings.BlockedAfterFailed, Settings.BlockedAfterUnknown);
        if (blocked != Current.AudioLooksBlocked)
        {
            Update(s => s with { AudioLooksBlocked = blocked });
            if (blocked && !_warnedBlocked)
            {
                _warnedBlocked = true;
                Log.Info(_source.Input == AudioInput.Microphone
                    ? $"engine: can't hear the microphone (capture {CaptureStatus}). Check Settings → Privacy & security → Microphone and the input device in Settings → System → Sound."
                    : $"engine: can't hear the PC (capture {CaptureStatus}). Check the output device in Settings → System → Sound.");
            }
        }

        // Silence edges → pause / resume
        if (following)
        {
            // The player says when it plays and pauses.
        }
        else if (paused && !_wasSilent)
        {
            if (_clock.Running)
            {
                // After a held quiet stretch the pause is "now" (the media controls just said so), not its start.
                _clock.Pause(wasHolding ? now : _ring.QuietStartedAt ?? now);
                Log.Info($"engine: silence → paused at {_clock.Position():0.0}s");
            }
            Update(s => s with { Status = PlaybackStatus.Paused });
        }
        else if (!paused && _wasSilent)
        {
            _resumedAt = now;
            _scheduler.SoundResumed();
            if (Current.Track is not null)
            {
                _clock.Resume(now);
                var status = _misses >= Settings.UncertainAfterMisses ? PlaybackStatus.Uncertain : PlaybackStatus.Tracking;
                Update(s => s with { Status = status });
                Log.Info("engine: sound resumed");
            }
            else
            {
                Update(s => s with { Status = PlaybackStatus.Searching });
            }
        }
        _wasSilent = paused;

        // Song over? (position well past the length the lyrics were timed for)
        state = Current;
        if (!following && state.Track is { } t0 && _clock.Running && state.Lyrics?.TrustedDuration is { } d
            && _clock.Position() > d + Settings.TrackEndGrace)
        {
            Log.Info($"engine: {t0.Title} should have ended ({_clock.Position():0}s > {d:0}s); searching");
            ForgetTrack();
        }

        // Pending lyrics reload
        bool reload;
        lock (_lock) { reload = _lyricsReloadRequested; _lyricsReloadRequested = false; }
        if (reload && Current.Track is { } rt) await LoadLyrics(rt, ct).ConfigureAwait(false);

        // Schedule a recognition
        state = Current;
        RecognitionScheduler.Phase phase = state.Track is null ? RecognitionScheduler.Phase.SearchingPhase
            : _switcher.IsConfirming || _resyncCandidate is not null ? RecognitionScheduler.Phase.ConfirmingPhase
            : new RecognitionScheduler.Phase.Tracking(_trackSince);
        bool forced;
        lock (_lock) forced = _reidentifyRequested;
        if (forced) _userReidentifyPending = true;
        PublishIdentifying(silent);
        var audible = _ring.AudibleSeconds(now);
        // After a media-controls change, only audio from after the change counts (the old song is in the ring too).
        var hintDue = false;
        if (_hintChangedAt is { } hc)
        {
            audible = Math.Min(audible, (now - hc).TotalSeconds);
            hintDue = audible >= Math.Max(3, Settings.HintListenSeconds);   // Shazam needs ≥ 3 s
        }
        if (!following && _scheduler.ShouldAttempt(now, phase, silent, audible, forced || hintDue))
        {
            lock (_lock) _reidentifyRequested = false;
            _scheduler.DidAttempt(now);
            if (hintDue) _hintChangedAt = null;
            var clip = state.Track is null ? Settings.ClipSeconds : Settings.TrackingClipSeconds;
            await Recognize(Math.Min(clip, audible), now, ct).ConfigureAwait(false);
            if (forced) _userReidentifyPending = false;
            PublishIdentifying(_ring.IsSilent(DateTime.UtcNow));
        }

        // Current lyric line
        var cur = Current;
        if (cur.Lyrics is { IsSynced: true } lyrics && (_clock.Running || cur.FollowingPlayer))
        {
            var idx = lyrics.LineIndex(_clock.Position() + cur.LyricsOffset);
            if (idx != cur.LineIndex) Update(s => s with { LineIndex = idx });
        }
    }

    private async Task Recognize(double clipSeconds, DateTime now, CancellationToken ct)
    {
        var samples = _ring.Latest(clipSeconds);
        var clipEnd = DateTime.UtcNow;
        var clipLength = (double)samples.Length / AudioRing.SampleRate;
        if (clipLength < 3) return;
        // Only a clip taken soon after a silence counts as "fresh" (likely a song boundary).
        var fresh = _resumedAt is { } ra && (now - ra).TotalSeconds <= Settings.FreshWindow;

        RecognitionResult result;
        try
        {
            result = await _recognizer.RecognizeAsync(samples, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e)
        {
            var delay = _scheduler.DidFail(DateTime.UtcNow);
            var offline = e is HttpRequestException { InnerException: SocketException } or TaskCanceledException or TimeoutException
                          || e is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError };
            Log.Info($"engine: recognition {(offline ? "offline" : "error")}: {e.Message} (retry in {delay:0}s)");
            return;
        }

        switch (result)
        {
            case RecognitionResult.Match m:
            {
                var t = m.Track;
                _scheduler.DidSucceed(null, DateTime.UtcNow);
                _misses = 0;
                var posAtClipEnd = t.Offset + clipLength;
                switch (_switcher.Decide(t, fresh))
                {
                    case TrackSwitcher.Decision.SameTrack:
                        var drift = posAtClipEnd - _clock.Position(clipEnd);
                        if (Math.Abs(drift) <= Settings.MaxDirectCorrection)
                        {
                            if (Math.Abs(drift) > Settings.SeekThreshold)
                                Log.Info($"engine: resync {drift:+0.0;-0.0}s → {posAtClipEnd:0.0}s");
                            _clock.Set(posAtClipEnd, clipEnd);
                            _resyncCandidate = null;
                        }
                        else if (_resyncCandidate is { } c
                                 && Math.Abs(posAtClipEnd - (c.Position + (clipEnd - c.At).TotalSeconds)) <= Settings.MaxDirectCorrection)
                        {
                            Log.Info($"engine: resync {drift:+0.0;-0.0}s → {posAtClipEnd:0.0}s (heard twice)");
                            _clock.Set(posAtClipEnd, clipEnd);
                            _resyncCandidate = null;
                        }
                        else
                        {
                            Log.Info($"engine: match puts the song at {posAtClipEnd:0.0}s, lyrics are at {_clock.Position(clipEnd):0.0}s ({drift:+0.0;-0.0}s); checking again before moving");
                            _resyncCandidate = (posAtClipEnd, clipEnd);
                        }
                        _hintKeyAtTrack = _hintKey;
                        if (Current.Status == PlaybackStatus.Uncertain) Update(s => s with { Status = PlaybackStatus.Tracking });
                        break;
                    case TrackSwitcher.Decision.Pending p:
                        Log.Info($"engine: heard {p.Track.Title} — {p.Track.Artist} once; confirming before switching");
                        break;
                    case TrackSwitcher.Decision.SwitchTo sw:
                        _clock.Set(posAtClipEnd, clipEnd);
                        _trackSince = DateTime.UtcNow;
                        _resumedAt = null;                              // the fresh window is used up
                        _hintKeyAtTrack = _hintKey;
                        _resyncCandidate = null;
                        var prefs = _prefs?.PrefsFor(sw.Track) ?? new TrackPrefs();
                        Update(s => s with
                        {
                            Track = sw.Track, Lyrics = null, LineIndex = null, Status = PlaybackStatus.Tracking,
                            LyricsOffset = prefs.LyricsOffset, IsInstrumental = prefs.Instrumental,
                        });
                        History?.Record(sw.Track);
                        Log.Info($"engine: 🎵 {sw.Track.Title} — {sw.Track.Artist} @ {_clock.Position():0.0}s" +
                                 (prefs.LyricsOffset != 0 ? $" (offset {prefs.LyricsOffset:+0.00;-0.00}s)" : ""));
                        await LoadLyrics(sw.Track, ct).ConfigureAwait(false);
                        break;
                }
                break;
            }
            case RecognitionResult.NoMatch nm:
            {
                _scheduler.DidSucceed(nm.RetryAfter, DateTime.UtcNow);
                _switcher.NoMatch();
                _resyncCandidate = null;                                // "twice in a row" means in a row
                _misses++;
                var state = Current;
                Log.Info($"engine: no match ({_misses} in a row)" +
                         (nm.RetryAfter is { } r ? $", service asks to wait {r:0}s" : ""));
                if (state.Track is null) return;
                if (_misses >= Settings.DropAfterMisses && state.Lyrics?.TrustedDuration is null)
                {
                    Log.Info($"engine: no matches for a while; forgetting {state.Track.Title}");
                    ForgetTrack();
                }
                else if (_misses >= Settings.UncertainAfterMisses && state.Status == PlaybackStatus.Tracking)
                {
                    Update(s => s with { Status = PlaybackStatus.Uncertain });
                }
                break;
            }
        }
    }

    /// <summary>Follows the player while it plays (and while it stays paused in silence). Returns whether it leads.</summary>
    private async Task<bool> FollowPlayer(DateTime now, bool silent, NowPlaying state, CancellationToken ct)
    {
        if (_player is not { } player) return false;
        var p = player.Snapshot(now);
        if (p.Status != state.Player)
        {
            Log.Info($"engine: {player.Label}: {p.Status}");
            Update(s => s with { Player = p.Status });
        }
        _playerPausedSince = p.CanLead && !p.IsPlaying ? _playerPausedSince ?? now : null;
        var pausedLong = _playerPausedSince is { } ps && (now - ps).TotalSeconds > Settings.PlayerPauseHandover;
        // Once paused, keep showing its song while the PC is quiet. Something else playing for a while
        // (another app, a video) goes back to Shazam.
        var leads = p.CanLead && (p.IsPlaying || (state.FollowingPlayer && (silent || !pausedLong)));
        if (!leads || p.Song is not { } song)
        {
            if (state.FollowingPlayer)
            {
                Log.Info($"engine: {player.Label} " + (p.CanLead ? "is paused and something else plays" : "is gone")
                         + "; recognising audio again");
                Update(s => s with { FollowingPlayer = false });
                ForgetTrack();
            }
            return false;
        }

        var before = _clock.Position(now);
        _clock.Set(p.Position ?? 0, now);
        if (!p.IsPlaying || p.Position is null) _clock.Pause(now);

        if (state.Track?.Id != song.Id)
        {
            _switcher.Reset();
            _misses = 0;
            _resyncCandidate = null;
            _userReidentifyPending = false;
            var t = song.Track;
            var prefs = _prefs?.PrefsFor(t) ?? new TrackPrefs();
            Update(s => s with
            {
                Track = t, Lyrics = null, LineIndex = null, FollowingPlayer = true,
                LyricsOffset = prefs.LyricsOffset, IsInstrumental = prefs.Instrumental,
                Status = p.IsPlaying ? PlaybackStatus.Tracking : PlaybackStatus.Paused, AudioLooksBlocked = false, IsIdentifying = false,
            });
            History?.Record(t);
            Log.Info($"engine: 🎵 {t.Title} — {t.Artist} @ {_clock.Position(now):0.0}s from {player.Label}"
                     + (t.Duration is { } d ? $" ({d:0}s long)" : ""));
            await LoadLyrics(t, ct).ConfigureAwait(false);
        }
        else
        {
            if (p.Position is { } pos && p.IsPlaying && Math.Abs(pos - before) > 1.5)
                Log.Info($"engine: {player.Label} moved to {pos:0.0}s");
            if ((state.Status == PlaybackStatus.Tracking) != p.IsPlaying || !state.FollowingPlayer)
                Log.Info($"engine: {player.Label} {(p.IsPlaying ? "playing" : "paused")} at {_clock.Position(now):0.0}s");
            Update(s => s with
            {
                FollowingPlayer = true, Status = p.IsPlaying ? PlaybackStatus.Tracking : PlaybackStatus.Paused,
                AudioLooksBlocked = false, IsIdentifying = false,
            });
        }
        return true;
    }

    private void PublishIdentifying(bool silent)
    {
        if (Current.FollowingPlayer) return;
        var cur = Current;
        var identifying = !silent && (cur.Track is null || _switcher.IsConfirming || _userReidentifyPending || _hintChangedAt is not null);
        if (identifying != cur.IsIdentifying) Update(s => s with { IsIdentifying = identifying });
    }

    private void ForgetTrack()
    {
        _switcher.Reset();
        _clock = new PlaybackClock();
        _misses = 0;
        _hintKeyAtTrack = null;
        _resyncCandidate = null;
        _resumedAt = DateTime.UtcNow;                // treat what comes next as a fresh song
        _scheduler.SoundResumed();
        Update(s => s with
        {
            Track = null, Lyrics = null, LineIndex = null, LyricsOffset = 0, IsInstrumental = false,
            Status = PlaybackStatus.Searching,
        });
    }

    private async Task LoadLyrics(RecognizedTrack track, CancellationToken ct)
    {
        try
        {
            // Pronunciation for Japanese/Chinese/Korean/etc. lines (on-device, a few ms).
            var lyrics = (await _lyricsProvider.LyricsForAsync(track, ct).ConfigureAwait(false))?.WithPronunciation();
            if (Current.Track?.Id != track.Id) return;                 // song changed meanwhile
            var userInstrumental = _prefs?.PrefsFor(track).Instrumental ?? false;
            Update(s => s with { Lyrics = lyrics, LineIndex = null, IsInstrumental = userInstrumental || (lyrics?.Instrumental ?? false) });
            Log.Info(lyrics is null ? "engine: no lyrics found"
                : $"engine: lyrics from {lyrics.Source}: " +
                  (lyrics.IsSynced ? $"{lyrics.Lines.Count} synced lines" : lyrics.Instrumental ? "instrumental" : "plain only"));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e)
        {
            Log.Info($"engine: lyrics error: {e.Message}");
        }
    }

    // MARK: - State publishing

    private void Update(Func<NowPlaying, NowPlaying> change)
    {
        NowPlaying old, @new;
        lock (_lock)
        {
            old = _snapshot;
            _snapshot = change(_snapshot);
            @new = _snapshot with { Position = _clock.Position(), LevelDb = _ring.Level };
        }
        if (@new.SameDisplay(old) || Changed is not { } handler) return;
        if (_context is { } ctx) ctx.Post(_ => handler(@new), null);
        else handler(@new);
    }
}
