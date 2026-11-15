namespace Sika.Core.Player;

/// <summary>
/// Song position from a music player that reports it in coarse ticks (e.g. Pear Desktop's whole seconds).
/// Port of TickLock.swift.
///
/// Each report says "the song was at least at <c>position</c> when this arrived": reports come late (the player
/// updates its progress bar about every 250 ms, then IPC and the socket add a little), never early. So every report
/// gives an upper bound on when the song was at 0, and the earliest of the recent ones is the best estimate. Keeping
/// only the last few lets a slow drift between the two clocks through. A report far from the estimate is a seek (or
/// a fresh start) and starts over.
/// </summary>
public sealed class TickLock
{
    /// <summary>Reports kept for the estimate. The player's 250 ms steps cycle every ~4 s, so 8 covers two cycles.</summary>
    public int Window { get; set; } = 8;
    /// <summary>A report this far from the estimate is a seek, not a late tick.</summary>
    public double SeekThreshold { get; set; } = 1.5;

    /// <summary>When the song was at 0 s, one per recent report (<c>arrival - position</c>).</summary>
    private readonly List<DateTime> _zeros = [];
    public bool IsPlaying { get; private set; }
    private double? _frozen;

    /// <summary>Best estimate of the song position, or null before the first report.</summary>
    public double? Position(DateTime now)
    {
        if (!IsPlaying) return _frozen;
        if (_zeros.Count == 0) return null;
        return (now - _zeros.Min()).TotalSeconds;
    }

    /// <summary>The player says the song is at <paramref name="position"/> (a tick, a seek or a play/pause report).</summary>
    public void Report(double position, DateTime date)
    {
        if (!IsPlaying) { _frozen = position; return; }
        if (Position(date) is { } est && Math.Abs(position - est) > SeekThreshold) _zeros.Clear();
        _zeros.Add(date.AddSeconds(-position));
        if (_zeros.Count > Window) _zeros.RemoveRange(0, _zeros.Count - Window);
    }

    /// <summary>Playing or paused. <paramref name="position"/> is what the player said along with it, if it can be
    /// trusted (null: keep the estimate, and let the next report correct it).</summary>
    public void SetPlaying(bool playing, double? position, DateTime date)
    {
        if (playing == IsPlaying)
        {
            if (position is { } p) Report(p, date);
            return;
        }
        if (playing)
        {
            // The player's number is rounded down; the frozen estimate is finer when they agree.
            var start = Pick(_frozen, position, SeekThreshold);
            IsPlaying = true;
            _zeros.Clear();
            if (start is { } s) _zeros.Add(date.AddSeconds(-s));
        }
        else
        {
            _frozen = Pick(Position(date), position, SeekThreshold);
            IsPlaying = false;
            _zeros.Clear();
        }
    }

    /// <summary>The estimate when it agrees with the report (it's finer), the report when they disagree (a seek).</summary>
    private static double? Pick(double? estimate, double? reported, double threshold)
    {
        if (reported is not { } r) return estimate;
        if (estimate is not { } e) return r;
        return Math.Abs(e - r) <= threshold ? e : r;
    }

    /// <summary>A new song: nothing known until its first report.</summary>
    public void NewSong(bool playing)
    {
        _zeros.Clear();
        _frozen = playing ? null : 0;
        IsPlaying = playing;
    }
}
