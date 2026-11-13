using System.Buffers.Binary;

namespace Sika.Core.Audio;

/// <summary>Minimal WAV reader (PCM 16/24/32-bit and IEEE float) for the debug CLI and tests.</summary>
public static class WavFile
{
    public sealed record Audio(float[] Interleaved, int SampleRate, int Channels)
    {
        public double Seconds => Interleaved.Length / (double)Channels / SampleRate;
    }

    public static Audio Read(string path)
    {
        var data = File.ReadAllBytes(path);
        if (data.Length < 12 || BinaryPrimitives.ReadUInt32BigEndian(data) != 0x52494646 /* RIFF */
            || BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8)) != 0x57415645 /* WAVE */)
            throw new InvalidDataException("not a WAV file");
        int format = 0, channels = 0, rate = 0, bits = 0;
        var pos = 12;
        while (pos + 8 <= data.Length)
        {
            var id = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos));
            var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 4));
            var body = pos + 8;
            if (id == 0x666D7420 /* "fmt " */)
            {
                format = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(body));
                channels = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(body + 2));
                rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(body + 4));
                bits = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(body + 14));
                if (format == 0xFFFE && size >= 26) format = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(body + 24));   // extensible
            }
            else if (id == 0x64617461 /* "data" */)
            {
                if (channels == 0) throw new InvalidDataException("data before fmt");
                size = Math.Min(size, data.Length - body);
                return new Audio(Decode(data.AsSpan(body, size), format, bits), rate, channels);
            }
            pos = body + size + (size & 1);
        }
        throw new InvalidDataException("no data chunk");
    }

    private static float[] Decode(ReadOnlySpan<byte> d, int format, int bits)
    {
        var bytes = bits / 8;
        var n = d.Length / bytes;
        var out_ = new float[n];
        for (var i = 0; i < n; i++)
        {
            var s = d.Slice(i * bytes, bytes);
            out_[i] = (format, bits) switch
            {
                (3, 32) => BinaryPrimitives.ReadSingleLittleEndian(s),
                (1, 16) => BinaryPrimitives.ReadInt16LittleEndian(s) / 32768f,
                (1, 24) => ((s[0] << 8 | s[1] << 16 | s[2] << 24) >> 8) / 8388608f,
                (1, 32) => BinaryPrimitives.ReadInt32LittleEndian(s) / 2147483648f,
                _ => throw new InvalidDataException($"unsupported WAV format {format}/{bits}-bit"),
            };
        }
        return out_;
    }

    /// <summary>[start, start+length) seconds as 16 kHz mono.</summary>
    public static short[] Read16kMono(string path, double start, double length)
    {
        var a = Read(path);
        var from = (int)(start * a.SampleRate) * a.Channels;
        var count = (int)(length * a.SampleRate) * a.Channels;
        from = Math.Clamp(from, 0, a.Interleaved.Length);
        count = Math.Clamp(count, 0, a.Interleaved.Length - from);
        return new To16kMono(a.SampleRate, a.Channels).Convert(a.Interleaved.AsSpan(from, count));
    }
}
