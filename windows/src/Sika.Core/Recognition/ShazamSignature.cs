using System.Buffers.Binary;

namespace Sika.Core.Recognition;

/// <summary>
/// Shazam audio fingerprint ("signature"). Same algorithm as the Mac app's ShazamSignature.swift, which follows
/// the one reverse-engineered by SongRec (https://github.com/marin-m/SongRec).
/// Input must be 16 kHz mono signed 16-bit PCM. Shazam accepts signatures of roughly 3–12 seconds.
/// </summary>
public sealed class ShazamSignature
{
    public readonly record struct Peak(int FftPassNumber, int Magnitude, int CorrectedBin)
    {
        /// <summary>Frequency of the peak in Hz.</summary>
        public double FrequencyHz => CorrectedBin * (16000.0 / 2 / 1024 / 64);
    }

    /// <summary>Frequency band ids used in the binary format.</summary>
    public enum Band { Hz250_520 = 0, Hz520_1450 = 1, Hz1450_3500 = 2, Hz3500_5500 = 3 }

    public const int SampleRate = 16_000;
    public int NumberOfSamples { get; internal set; }
    public Dictionary<Band, List<Peak>> Peaks { get; } = new();

    public double DurationSeconds => (double)NumberOfSamples / SampleRate;
    public int PeakCount => Peaks.Values.Sum(p => p.Count);

    public byte[] Encode()
    {
        var contents = new List<byte>();
        foreach (var band in Enum.GetValues<Band>())
        {
            if (!Peaks.TryGetValue(band, out var bandPeaks) || bandPeaks.Count == 0) continue;
            var peaksBuf = new List<byte>();
            var pass = 0;
            foreach (var p in bandPeaks)
            {
                if (p.FftPassNumber < pass) throw new InvalidOperationException("peaks out of order");
                if (p.FftPassNumber - pass >= 255)
                {
                    peaksBuf.Add(0xFF);
                    AppendLE(peaksBuf, (uint)p.FftPassNumber);
                    pass = p.FftPassNumber;
                }
                peaksBuf.Add((byte)(p.FftPassNumber - pass));
                AppendLE(peaksBuf, Clamp16(p.Magnitude));
                AppendLE(peaksBuf, Clamp16(p.CorrectedBin));
                pass = p.FftPassNumber;
            }
            AppendLE(contents, (uint)(0x6003_0040 + (int)band));
            AppendLE(contents, (uint)peaksBuf.Count);
            contents.AddRange(peaksBuf);
            for (var i = 0; i < (4 - peaksBuf.Count % 4) % 4; i++) contents.Add(0);
        }

        // 48-byte header
        var message = new List<byte>(48 + 8 + contents.Count);
        AppendLE(message, 0xCAFE_2580u);                       // magic1
        AppendLE(message, 0u);                                 // crc32 placeholder
        AppendLE(message, (uint)(contents.Count + 8));         // size minus header
        AppendLE(message, 0x9411_9C00u);                       // magic2
        AppendLE(message, 0u); AppendLE(message, 0u); AppendLE(message, 0u);
        AppendLE(message, 3u << 27);                           // sample-rate id (16 kHz = 3)
        AppendLE(message, 0u); AppendLE(message, 0u);
        AppendLE(message, (uint)(NumberOfSamples + SampleRate * 0.24));
        AppendLE(message, (15u << 19) + 0x40000u);             // fixed value

        AppendLE(message, 0x4000_0000u);
        AppendLE(message, (uint)(contents.Count + 8));
        message.AddRange(contents);

        var bytes = message.ToArray();
        var crc = Crc32.Checksum(bytes.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), crc);
        return bytes;
    }

    public string DataUri() => "data:audio/vnd.shazam.sig;base64," + Convert.ToBase64String(Encode());

    private static ushort Clamp16(int v) => (ushort)Math.Clamp(v, 0, ushort.MaxValue);

    private static void AppendLE(List<byte> b, uint v)
    {
        b.Add((byte)v); b.Add((byte)(v >> 8)); b.Add((byte)(v >> 16)); b.Add((byte)(v >> 24));
    }

    private static void AppendLE(List<byte> b, ushort v)
    {
        b.Add((byte)v); b.Add((byte)(v >> 8));
    }
}

/// <summary>Turns 16 kHz mono Int16 samples into a <see cref="ShazamSignature"/>.</summary>
public sealed class ShazamSignatureGenerator
{
    private const int FftSize = 2048;
    private const int Bins = 1025;          // FftSize / 2 + 1
    private const int RingSize = 256;

    private readonly double[] _samplesRing = new double[FftSize];
    private int _samplesPos;

    private readonly double[][] _fftOutputs;
    private int _fftPos;
    private readonly double[][] _spreadOutputs;
    private int _spreadPos;
    private int _spreadWritten;

    private static readonly double[] Window = MakeWindow();
    private readonly RealFft _fft = new(FftSize);
    private readonly double[] _excerpt = new double[FftSize];

    public ShazamSignature Signature { get; } = new();

    public ShazamSignatureGenerator()
    {
        _fftOutputs = new double[RingSize][];
        _spreadOutputs = new double[RingSize][];
        for (var i = 0; i < RingSize; i++)
        {
            _fftOutputs[i] = new double[Bins];
            _spreadOutputs[i] = new double[Bins];
        }
    }

    // numpy: np.hanning(2050)[1:-1]
    private static double[] MakeWindow()
    {
        const double m = 2050.0;
        var w = new double[FftSize];
        for (var n = 1; n <= FftSize; n++) w[n - 1] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * n / (m - 1));
        return w;
    }

    /// <summary>Feed samples; processed in chunks of 128 (a trailing partial chunk is ignored).</summary>
    public void Process(ReadOnlySpan<short> samples)
    {
        var i = 0;
        while (i + 128 <= samples.Length)
        {
            Signature.NumberOfSamples += 128;
            DoFft(samples.Slice(i, 128));
            DoPeakSpreading();
            _spreadWritten++;
            if (_spreadWritten >= 46) DoPeakRecognition();
            i += 128;
        }
    }

    /// <summary>One-shot signature from samples.</summary>
    public static ShazamSignature SignatureFrom(ReadOnlySpan<short> samples)
    {
        var g = new ShazamSignatureGenerator();
        g.Process(samples);
        return g.Signature;
    }

    private void DoFft(ReadOnlySpan<short> chunk)
    {
        foreach (var s in chunk)
        {
            _samplesRing[_samplesPos] = s;
            _samplesPos = (_samplesPos + 1) % FftSize;
        }
        for (var k = 0; k < FftSize; k++)
            _excerpt[k] = _samplesRing[(_samplesPos + k) % FftSize] * Window[k];

        var out_ = _fftOutputs[_fftPos];
        _fft.PowerSpectrum(_excerpt, out_, 1.0 / (1 << 17), 1e-10);
        _fftPos = (_fftPos + 1) % RingSize;
    }

    private void DoPeakSpreading()
    {
        var spread = (double[])_fftOutputs[(_fftPos - 1 + RingSize) % RingSize].Clone();
        for (var position = 0; position < Bins; position++)
        {
            if (position < 1023)                    // frequency-domain spreading
                spread[position] = Math.Max(spread[position], Math.Max(spread[position + 1], spread[position + 2]));
            var maxValue = spread[position];         // time-domain spreading into earlier frames
            foreach (var former in Formers)
            {
                var idx = ((_spreadPos + former) % RingSize + RingSize) % RingSize;
                maxValue = Math.Max(_spreadOutputs[idx][position], maxValue);
                _spreadOutputs[idx][position] = maxValue;
            }
        }
        _spreadOutputs[_spreadPos] = spread;
        _spreadPos = (_spreadPos + 1) % RingSize;
    }

    private static readonly int[] Formers = [-1, -3, -6];
    private static readonly int[] NeighborOffsets = [-10, -7, -4, -3, 1, 2, 5, 8];
    private static readonly int[] OtherOffsets = MakeOtherOffsets();

    private static int[] MakeOtherOffsets()
    {
        var l = new List<int> { -53, -45 };
        for (var v = 165; v < 201; v += 7) l.Add(v);
        for (var v = 214; v < 250; v += 7) l.Add(v);
        return l.ToArray();
    }

    private void DoPeakRecognition()
    {
        const int r = RingSize;
        var fft46 = _fftOutputs[((_fftPos - 46) % r + r) % r];
        var spread49 = _spreadOutputs[((_spreadPos - 49) % r + r) % r];

        for (var bin = 10; bin < 1015; bin++)
        {
            var v = fft46[bin];
            if (!(v >= 1.0 / 64) || !(v >= spread49[bin - 1])) continue;

            var maxNeighbor = 0.0;
            foreach (var off in NeighborOffsets) maxNeighbor = Math.Max(spread49[bin + off], maxNeighbor);
            if (!(v > maxNeighbor)) continue;

            var maxOther = maxNeighbor;
            foreach (var off in OtherOffsets)
                maxOther = Math.Max(_spreadOutputs[((_spreadPos + off) % r + r) % r][bin - 1], maxOther);
            if (!(v > maxOther)) continue;

            var mag = Math.Log(Math.Max(1.0 / 64, v)) * 1477.3 + 6144;
            var before = Math.Log(Math.Max(1.0 / 64, fft46[bin - 1])) * 1477.3 + 6144;
            var after = Math.Log(Math.Max(1.0 / 64, fft46[bin + 1])) * 1477.3 + 6144;
            var variation1 = mag * 2 - before - after;
            var variation2 = (after - before) * 32 / variation1;
            var correctedBin = bin * 64.0 + variation2;
            var hz = correctedBin * (16000.0 / 2 / 1024 / 64);

            ShazamSignature.Band band;
            if (hz < 250) continue;
            else if (hz < 520) band = ShazamSignature.Band.Hz250_520;
            else if (hz < 1450) band = ShazamSignature.Band.Hz520_1450;
            else if (hz < 3500) band = ShazamSignature.Band.Hz1450_3500;
            else if (hz <= 5500) band = ShazamSignature.Band.Hz3500_5500;
            else continue;

            if (!Signature.Peaks.TryGetValue(band, out var list)) Signature.Peaks[band] = list = [];
            // Swift's Int(Double) truncates toward zero, like a C# cast.
            list.Add(new ShazamSignature.Peak(_spreadWritten - 46, (int)mag, (int)correctedBin));
        }
    }
}

/// <summary>Radix-2 real FFT returning the power spectrum the way numpy's rfft does (|X|² · scale).</summary>
internal sealed class RealFft
{
    private readonly int _n;
    private readonly double[] _re, _im, _cos, _sin;
    private readonly int[] _rev;

    public RealFft(int n)
    {
        if (n <= 0 || (n & (n - 1)) != 0) throw new ArgumentException("size must be a power of two", nameof(n));
        _n = n;
        _re = new double[n];
        _im = new double[n];
        _cos = new double[n / 2];
        _sin = new double[n / 2];
        for (var k = 0; k < n / 2; k++)
        {
            _cos[k] = Math.Cos(2 * Math.PI * k / n);
            _sin[k] = -Math.Sin(2 * Math.PI * k / n);
        }
        _rev = new int[n];
        var bits = (int)Math.Log2(n);
        for (var i = 0; i < n; i++)
        {
            int r = 0, x = i;
            for (var b = 0; b < bits; b++) { r = (r << 1) | (x & 1); x >>= 1; }
            _rev[i] = r;
        }
    }

    /// <summary>output[k] = max(|X[k]|² · scale, floor) for k in 0…n/2.</summary>
    public void PowerSpectrum(double[] input, double[] output, double scale, double floor)
    {
        for (var i = 0; i < _n; i++) { _re[_rev[i]] = input[i]; _im[_rev[i]] = 0; }
        for (var size = 2; size <= _n; size <<= 1)
        {
            var half = size >> 1;
            var step = _n / size;
            for (var start = 0; start < _n; start += size)
            {
                for (var k = 0; k < half; k++)
                {
                    var wr = _cos[k * step];
                    var wi = _sin[k * step];
                    var a = start + k;
                    var b = a + half;
                    var tr = wr * _re[b] - wi * _im[b];
                    var ti = wr * _im[b] + wi * _re[b];
                    _re[b] = _re[a] - tr;
                    _im[b] = _im[a] - ti;
                    _re[a] += tr;
                    _im[a] += ti;
                }
            }
        }
        for (var k = 0; k <= _n / 2; k++)
            output[k] = Math.Max((_re[k] * _re[k] + _im[k] * _im[k]) * scale, floor);
    }
}

public static class Crc32
{
    private static readonly uint[] Table = MakeTable();

    private static uint[] MakeTable()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB8_8320 ^ (c >> 1) : c >> 1;
            t[i] = c;
        }
        return t;
    }

    public static uint Checksum(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFF_FFFFu;
        foreach (var b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFF_FFFF;
    }
}
