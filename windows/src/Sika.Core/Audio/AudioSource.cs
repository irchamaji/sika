namespace Sika.Core.Audio;

/// <summary>Something that delivers audio as 16 kHz mono Int16 (system audio, a file, a test fake).</summary>
public interface IAudioSource
{
    string Label { get; }

    /// <summary>Starts capture. <paramref name="handler"/> is called on a background thread with 16 kHz mono samples.</summary>
    void Start(Action<short[]> handler);

    void Stop();

    /// <summary>Whether capture is working. Windows needs no permission for loopback, so this is about
    /// the device: no output device, or capture failed to start. Feeds the "can't hear your PC" hint.</summary>
    CaptureStatus Status { get; }

    /// <summary>Which kind of input this is (decides the "can't hear" wording and which settings page helps).</summary>
    AudioInput Input => AudioInput.SystemAudio;
}

public enum CaptureStatus { Working, Failed, Unknown }

/// <summary>Where Sika's audio comes from.</summary>
public enum AudioInput
{
    /// <summary>What the PC itself plays (WASAPI loopback).</summary>
    SystemAudio,
    /// <summary>What the microphone hears: music in the room, a café, a TV.</summary>
    Microphone,
}

/// <summary>
/// Converts interleaved float PCM at any rate and channel count to 16 kHz mono Int16. Streaming-safe: keeps
/// filter state between calls. Downmixes by averaging channels, then resamples with a windowed-sinc low-pass
/// (cut-off just under 8 kHz, so nothing above the 16 kHz Nyquist folds back into the fingerprint bands).
/// </summary>
public sealed class To16kMono
{
    public const int OutRate = 16_000;
    private const int HalfTaps = 16;              // zero crossings each side

    public int InRate { get; }
    public int Channels { get; }

    private readonly double _step;                // input samples per output sample
    private readonly double _cutoff;              // normalised to the input rate (cycles/sample)
    private readonly List<float> _history = [];   // mono input not yet fully consumed
    private double _pos;                          // position of the next output sample, in _history indices

    public To16kMono(int inRate, int channels)
    {
        if (inRate <= 0 || channels <= 0) throw new ArgumentException("bad format");
        InRate = inRate;
        Channels = channels;
        _step = (double)inRate / OutRate;
        _cutoff = Math.Min(0.5, 0.5 / _step) * 0.94;
        _pos = HalfTaps * Math.Max(1, _step);     // need history before the first output sample
    }

    /// <summary>Converts a block of interleaved float samples (−1…1).</summary>
    public short[] Convert(ReadOnlySpan<float> interleaved)
    {
        var frames = interleaved.Length / Channels;
        for (var f = 0; f < frames; f++)
        {
            var sum = 0f;
            for (var c = 0; c < Channels; c++) sum += interleaved[f * Channels + c];
            _history.Add(sum / Channels);
        }
        return Drain();
    }

    /// <summary>Converts a block of interleaved Int16 samples.</summary>
    public short[] Convert(ReadOnlySpan<short> interleaved)
    {
        var frames = interleaved.Length / Channels;
        for (var f = 0; f < frames; f++)
        {
            var sum = 0f;
            for (var c = 0; c < Channels; c++) sum += interleaved[f * Channels + c] / 32768f;
            _history.Add(sum / Channels);
        }
        return Drain();
    }

    private short[] Drain()
    {
        var reach = HalfTaps * Math.Max(1, _step);
        var outList = new List<short>();
        while (_pos + reach < _history.Count)
        {
            outList.Add(ToShort(Sample(_pos, reach)));
            _pos += _step;
        }
        // Drop history that no future output sample can reach.
        var drop = (int)Math.Floor(_pos - reach) - 1;
        if (drop > 0)
        {
            _history.RemoveRange(0, drop);
            _pos -= drop;
        }
        return outList.ToArray();
    }

    private double Sample(double center, double reach)
    {
        var lo = (int)Math.Ceiling(center - reach);
        var hi = (int)Math.Floor(center + reach);
        double acc = 0, norm = 0;
        for (var i = lo; i <= hi; i++)
        {
            if (i < 0 || i >= _history.Count) continue;
            var x = i - center;
            var w = Kernel(x, reach);
            acc += _history[i] * w;
            norm += w;
        }
        return norm != 0 ? acc / norm : 0;
    }

    /// <summary>Low-pass sinc at _cutoff, Blackman-windowed over ±reach input samples.</summary>
    private double Kernel(double x, double reach)
    {
        var t = 2 * _cutoff * x;
        var sinc = Math.Abs(t) < 1e-9 ? 1.0 : Math.Sin(Math.PI * t) / (Math.PI * t);
        var u = (x / reach + 1) / 2;                       // 0…1 across the window
        if (u < 0 || u > 1) return 0;
        var window = 0.42 - 0.5 * Math.Cos(2 * Math.PI * u) + 0.08 * Math.Cos(4 * Math.PI * u);
        return sinc * window;
    }

    private static short ToShort(double v) => (short)Math.Clamp(Math.Round(v * 32767), short.MinValue, short.MaxValue);
}
