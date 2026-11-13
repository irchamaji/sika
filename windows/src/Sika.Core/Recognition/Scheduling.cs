namespace Sika.Core.Recognition;

/// <summary>Decides <em>when</em> to send the next recognition request. Pure (unit-tested with explicit times).</summary>
public sealed class RecognitionScheduler
{
    public sealed class Config
    {
        public double TrackingInterval { get; set; } = 10;  // steady state while a song is known
        public double SearchInterval { get; set; } = 4;     // nothing identified yet
        public double ConfirmInterval { get; set; } = 3;    // a different song was heard once; confirm quickly
        public double EarlyInterval { get; set; } = 5;      // first EarlyWindow seconds after a song is identified
        public double EarlyWindow { get; set; } = 20;
        public double MinClipSeconds { get; set; } = 4;
        public double BackoffBase { get; set; } = 2;        // after errors: 2, 4, 8, … s
        public double BackoffMax { get; set; } = 60;

        public Config Copy() => (Config)MemberwiseClone();
    }

    public abstract record Phase
    {
        public sealed record Searching : Phase;                    // no current song
        public sealed record Tracking(DateTime Since) : Phase;     // current song identified at Since
        public sealed record Confirming : Phase;                   // current song + a pending different candidate

        public static readonly Phase SearchingPhase = new Searching();
        public static readonly Phase ConfirmingPhase = new Confirming();
    }

    public Config Settings { get; }
    public DateTime LastAttempt { get; private set; } = DateTime.MinValue;
    public DateTime NotBefore { get; private set; } = DateTime.MinValue;   // service hint or error backoff
    public int ConsecutiveErrors { get; private set; }

    public RecognitionScheduler(Config? config = null) => Settings = config?.Copy() ?? new Config();

    public double Interval(Phase phase, DateTime now) => phase switch
    {
        Phase.Searching => Settings.SearchInterval,
        Phase.Confirming => Settings.ConfirmInterval,
        Phase.Tracking t => (now - t.Since).TotalSeconds < Settings.EarlyWindow ? Settings.EarlyInterval : Settings.TrackingInterval,
        _ => Settings.TrackingInterval,
    };

    /// <summary>Should a request go out now? <paramref name="forced"/>: the user asked to re-identify
    /// (still respects backoff and the minimum clip length).</summary>
    public bool ShouldAttempt(DateTime now, Phase phase, bool silent, double audibleSeconds, bool forced)
    {
        if (silent || audibleSeconds < Settings.MinClipSeconds || now < NotBefore) return false;
        return forced || Since(now, LastAttempt) >= Interval(phase, now);
    }

    public void DidAttempt(DateTime now) => LastAttempt = now;

    /// <summary>Sound resumed after silence: allow an immediate attempt (new song or a seek).</summary>
    public void SoundResumed() => LastAttempt = DateTime.MinValue;

    public void DidSucceed(double? retryAfter, DateTime now)
    {
        ConsecutiveErrors = 0;
        NotBefore = retryAfter is { } r ? now.AddSeconds(Math.Min(r, Settings.BackoffMax)) : DateTime.MinValue;
    }

    /// <summary>Network/HTTP failure. Returns the delay applied (seconds).</summary>
    public double DidFail(DateTime now)
    {
        ConsecutiveErrors++;
        var delay = Math.Min(Settings.BackoffBase * Math.Pow(2, ConsecutiveErrors - 1), Settings.BackoffMax);
        NotBefore = now.AddSeconds(delay);
        return delay;
    }

    private static double Since(DateTime now, DateTime then) =>
        then == DateTime.MinValue ? double.PositiveInfinity : (now - then).TotalSeconds;
}

/// <summary>
/// Decides what a match means for the current song. Pure.
/// No current song, or the clip started right after a silence → accept a new song at once.
/// Otherwise a <em>different</em> song must be heard twice in a row before switching.
/// </summary>
public sealed class TrackSwitcher
{
    public abstract record Decision
    {
        public sealed record SameTrack : Decision;                         // use it to resync the clock
        public sealed record SwitchTo(RecognizedTrack Track) : Decision;   // new current song
        public sealed record Pending(RecognizedTrack Track) : Decision;    // heard once; waiting for confirmation
    }

    public string? CurrentId { get; private set; }
    public RecognizedTrack? Candidate { get; private set; }
    public bool IsConfirming => Candidate is not null;

    public Decision Decide(RecognizedTrack match, bool freshAfterSilence)
    {
        if (match.Id == CurrentId)
        {
            Candidate = null;
            return new Decision.SameTrack();
        }
        if (CurrentId is null || freshAfterSilence || Candidate?.Id == match.Id)
        {
            CurrentId = match.Id;
            Candidate = null;
            return new Decision.SwitchTo(match);
        }
        Candidate = match;
        return new Decision.Pending(match);
    }

    /// <summary>A no-match drops a pending candidate (it wasn't confirmed).</summary>
    public void NoMatch() => Candidate = null;

    public void Reset() { CurrentId = null; Candidate = null; }
}
