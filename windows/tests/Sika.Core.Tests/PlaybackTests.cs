using Sika.Core.Audio;
using Sika.Core.Playback;
using Sika.Core.Recognition;
using static Sika.Core.Tests.Signals;

namespace Sika.Core.Tests;

public class PlaybackClockTests
{
    private static readonly DateTime T0 = DateTime.UnixEpoch.AddSeconds(1000);

    [Fact]
    public void RunsInRealTime()
    {
        var c = new PlaybackClock();
        c.Set(10, T0);
        Assert.Equal(12.5, c.Position(T0.AddSeconds(2.5)));
    }

    [Fact]
    public void PauseFreezesAndResumeContinues()
    {
        var c = new PlaybackClock();
        c.Set(10, T0);
        c.Pause(T0.AddSeconds(3));                     // 13
        Assert.Equal(13, c.Position(T0.AddSeconds(60)));
        c.Resume(T0.AddSeconds(60));
        Assert.Equal(15, c.Position(T0.AddSeconds(62)));
    }

    [Fact]
    public void DoublePauseAndResumeAreNoOps()
    {
        var c = new PlaybackClock();
        c.Set(0, T0);
        c.Pause(T0.AddSeconds(1));
        c.Pause(T0.AddSeconds(5));
        Assert.Equal(1, c.Position());
        c.Resume(T0.AddSeconds(10));
        c.Resume(T0.AddSeconds(20));
        Assert.Equal(2, c.Position(T0.AddSeconds(11)));
    }
}

public class AudioRingTests
{
    [Fact]
    public void LatestReturnsNewestInOrderAcrossWrap()
    {
        var ring = new AudioRing(1);                                  // 16 000 samples
        ring.Append(Enumerable.Range(0, 10_000).Select(i => (short)(i % 30_000)).ToArray());
        ring.Append(Enumerable.Range(10_000, 10_000).Select(i => (short)(i % 30_000)).ToArray());   // wraps
        var last = ring.Latest(0.25);                                 // 4 000 samples
        Assert.Equal(4_000, last.Length);
        Assert.Equal(16_000, last[0]);
        Assert.Equal(19_999, last[^1]);
    }

    [Fact]
    public void LatestIsShorterWhenNotFilled()
    {
        var ring = new AudioRing(10);
        ring.Append(Enumerable.Repeat((short)1, 8_000).ToArray());
        Assert.Equal(8_000, ring.Latest(5).Length);
    }

    [Fact]
    public void SilenceNeedsHoldTime()
    {
        var ring = new AudioRing(2, -50, 1.5);
        var t = DateTime.UnixEpoch;
        Assert.True(ring.IsSilent(t));                                // nothing yet
        ring.Append(Tone([440], 0.1), t);
        Assert.False(ring.IsSilent(t));
        ring.Append(new short[1_600], t.AddSeconds(1));
        Assert.False(ring.IsSilent(t.AddSeconds(2)));                 // quiet for 1.0 s
        Assert.True(ring.IsSilent(t.AddSeconds(2.6)));                // quiet for 1.6 s
        Assert.Equal(t.AddSeconds(1), ring.QuietStartedAt);
        ring.Append(Tone([440], 0.1), t.AddSeconds(3));
        Assert.False(ring.IsSilent(t.AddSeconds(3)));
    }

    [Fact]
    public void AudibleSecondsCountsSamplesNotWallClock()
    {
        var ring = new AudioRing(12, -50, 1.5);
        var t = DateTime.UnixEpoch;
        ring.Append(Tone([440], 5), t);                               // 5 s delivered at once
        Assert.True(Math.Abs(ring.AudibleSeconds(t) - 5) < 0.001);
        ring.Append(new short[1_600], t.AddSeconds(1));
        Assert.True(ring.AudibleSeconds(t.AddSeconds(1.2)) > 5);      // short gap keeps the run
        Assert.Equal(0, ring.AudibleSeconds(t.AddSeconds(3)));        // real silence
        ring.Append(Tone([440], 2), t.AddSeconds(4));                 // new run
        Assert.True(Math.Abs(ring.AudibleSeconds(t.AddSeconds(4)) - 2) < 0.001);
    }

    [Fact]
    public void Levels()
    {
        Assert.Equal(-120, AudioRing.LevelDb(new short[100]));
        Assert.True(Math.Abs(AudioRing.LevelDb(Enumerable.Repeat((short)32_767, 100).ToArray())) < 0.01);
        var sine = AudioRing.LevelDb(Tone([1000], 0.5, 16_384));
        Assert.True(Math.Abs(sine - -9.03) < 0.2);                   // −6 dB amplitude, −3 dB sine RMS
    }
}

/// <summary>New for Windows: the Mac uses AVAudioConverter; Windows has our own resampler.</summary>
public class ResamplerTests
{
    private static float[] Sine(double freq, int rate, double seconds, int channels = 1, double amp = 0.5)
    {
        var n = (int)(rate * seconds);
        var out_ = new float[n * channels];
        for (var i = 0; i < n; i++)
        for (var c = 0; c < channels; c++)
            out_[i * channels + c] = (float)(amp * Math.Sin(2 * Math.PI * freq * i / rate));
        return out_;
    }

    /// <summary>Dominant frequency by counting zero crossings.</summary>
    private static double Frequency(short[] s, int rate)
    {
        var crossings = 0;
        for (var i = 1; i < s.Length; i++) if ((s[i - 1] < 0) != (s[i] < 0)) crossings++;
        return crossings / 2.0 / (s.Length / (double)rate);
    }

    [Theory]
    [InlineData(48_000, 2)]
    [InlineData(44_100, 2)]
    [InlineData(96_000, 8)]
    [InlineData(16_000, 1)]
    public void KeepsPitchLengthAndLevel(int rate, int channels)
    {
        var conv = new To16kMono(rate, channels);
        var input = Sine(1000, rate, 2, channels);
        // Feed in uneven blocks, like a capture device does.
        var out_ = new List<short>();
        var pos = 0;
        var block = 0;
        while (pos < input.Length)
        {
            var size = Math.Min(input.Length - pos, (441 + 97 * (block++ % 7)) * channels);
            out_.AddRange(conv.Convert(input.AsSpan(pos, size)));
            pos += size;
        }
        var samples = out_.ToArray();
        Assert.InRange(samples.Length, 32_000 - 200, 32_000);          // ≈ 2 s at 16 kHz (minus filter latency)
        Assert.InRange(Frequency(samples[1000..^1000], 16_000), 990, 1010);
        Assert.InRange(AudioRing.LevelDb(samples[1000..^1000]), -9.4, -8.6);   // 0.5 amplitude sine ≈ −9 dBFS
    }

    [Fact]
    public void RemovesContentAboveEightKilohertz()
    {
        var conv = new To16kMono(48_000, 1);
        var out_ = conv.Convert(Sine(12_000, 48_000, 1));             // would alias to 4 kHz without filtering
        Assert.True(AudioRing.LevelDb(out_[500..^500]) < -40);
    }

    [Fact]
    public void Int16InputDownmixes()
    {
        var conv = new To16kMono(16_000, 2);
        var stereo = new short[3200];
        for (var i = 0; i < 1600; i++) { stereo[2 * i] = 10_000; stereo[2 * i + 1] = -10_000; }
        var out_ = conv.Convert(stereo);
        Assert.All(out_, s => Assert.InRange(s, (short)-2, (short)2));   // L + R cancel out
    }
}
