namespace Sika.Core.Audio;

/// <summary>
/// Rolling buffer of the last N seconds of 16 kHz mono audio, with a silence detector.
/// Thread-safe: audio is appended from the capture thread, read from the engine.
/// </summary>
public sealed class AudioRing
{
    public const int SampleRate = 16_000;

    private readonly object _lock = new();
    private readonly short[] _buf;
    private int _writePos;
    private int _filled;
    private readonly int _capacity;

    private DateTime? _quietSince;
    private double _lastLevel = -120;
    private long _totalWritten;
    /// <summary>_totalWritten at the start of the current run of sound (after a real silence).</summary>
    private long? _soundRunStart;

    public double SilenceThresholdDb { get; }
    public double SilenceHold { get; }

    public AudioRing(double seconds, double silenceThresholdDb = -50, double silenceHold = 1.5)
    {
        _capacity = (int)(seconds * SampleRate);
        _buf = new short[_capacity];
        SilenceThresholdDb = silenceThresholdDb;
        SilenceHold = silenceHold;
    }

    /// <summary>RMS level of a chunk in dBFS (−120 for digital silence).</summary>
    public static double LevelDb(ReadOnlySpan<short> samples)
    {
        if (samples.IsEmpty) return -120;
        var sum = 0.0;
        foreach (var s in samples) { var f = s / 32768.0; sum += f * f; }
        return Math.Max(-120, 10 * Math.Log10(Math.Max(sum / samples.Length, 1e-12)));
    }

    public void Append(ReadOnlySpan<short> samples) => Append(samples, DateTime.UtcNow);

    public void Append(ReadOnlySpan<short> samples, DateTime now)
    {
        if (samples.IsEmpty) return;
        var db = LevelDb(samples);
        lock (_lock)
        {
            if (db > SilenceThresholdDb)
            {
                // A new run of sound starts after a real silence (or at the very beginning).
                var wasSilent = _quietSince is { } q ? (now - q).TotalSeconds >= SilenceHold : _soundRunStart is null;
                if (wasSilent) _soundRunStart = _totalWritten;
                _quietSince = null;
            }
            else if (_quietSince is null)
            {
                _quietSince = now;
            }
            foreach (var s in samples)
            {
                _buf[_writePos] = s;
                _writePos = (_writePos + 1) % _capacity;
            }
            _filled = Math.Min(_filled + samples.Length, _capacity);
            _totalWritten += samples.Length;
            _lastLevel = db;
        }
    }

    /// <summary>Seconds of audio captured since sound last resumed after silence (0 while silent).
    /// Counted in samples, not wall-clock time, so bursty delivery can't shorten clips.</summary>
    public double AudibleSeconds(DateTime now)
    {
        lock (_lock)
        {
            if (_quietSince is { } q && (now - q).TotalSeconds >= SilenceHold) return 0;
            if (_soundRunStart is not { } start) return 0;
            return (double)(_totalWritten - start) / SampleRate;
        }
    }

    public double Level { get { lock (_lock) return _lastLevel; } }

    /// <summary>True once audio has stayed below the threshold for SilenceHold (or nothing arrived yet).</summary>
    public bool IsSilent(DateTime now)
    {
        lock (_lock)
        {
            if (_quietSince is not { } q) return _filled == 0;
            return (now - q).TotalSeconds >= SilenceHold;
        }
    }

    /// <summary>When the current quiet stretch started (≈ the moment playback paused).</summary>
    public DateTime? QuietStartedAt { get { lock (_lock) return _quietSince; } }

    /// <summary>Most recent <paramref name="seconds"/> of audio (fewer if not enough yet), oldest first.</summary>
    public short[] Latest(double seconds)
    {
        lock (_lock)
        {
            var n = Math.Min((int)(seconds * SampleRate), _filled);
            var out_ = new short[n];
            for (var i = 0; i < n; i++) out_[i] = _buf[((_writePos - n + i) % _capacity + _capacity) % _capacity];
            return out_;
        }
    }
}
