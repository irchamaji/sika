using System.Buffers.Binary;
using System.Security.Cryptography;
using Sika.Core.Recognition;
using static Sika.Core.Tests.Signals;

namespace Sika.Core.Tests;

public class SignatureTests
{
    [Fact]
    public void Crc32KnownVector() => Assert.Equal(0xCBF4_3926u, Crc32.Checksum("123456789"u8));

    [Fact]
    public void SilenceHasNoPeaks()
    {
        var sig = ShazamSignatureGenerator.SignatureFrom(new short[16_000 * 4]);
        Assert.Equal(0, sig.PeakCount);
        Assert.Equal(4, sig.DurationSeconds);
    }

    [Fact]
    public void SteadyToneHasNoPeaks()
    {
        // Shazam keeps only peaks that stand out in time; a constant tone has none after the onset.
        var sig = ShazamSignatureGenerator.SignatureFrom(new short[16_000].Concat(Tone([1000], 5)).ToArray());
        Assert.True((sig.Peaks.GetValueOrDefault(ShazamSignature.Band.Hz520_1450)?.Count ?? 0) <= 3);
    }

    [Fact]
    public void PluckedNotesProducePeaksAtTheirFrequency()
    {
        // Decaying 1 kHz "plucks" every second, like real notes: the onset stands out in time.
        var pluck = Enumerable.Range(0, 16_000).Select(i =>
        {
            var t = i / 16_000.0;
            return (short)Math.Clamp((int)(Math.Sin(2 * Math.PI * 1000 * t) * 12_000 * Math.Exp(-t / 0.12)), short.MinValue, short.MaxValue);
        }).ToArray();
        var samples = Enumerable.Repeat(pluck, 6).SelectMany(x => x).ToArray();
        var sig = ShazamSignatureGenerator.SignatureFrom(samples);
        var peaks = sig.Peaks.GetValueOrDefault(ShazamSignature.Band.Hz520_1450) ?? [];
        Assert.NotEmpty(peaks);
        foreach (var p in peaks) Assert.True(Math.Abs(p.FrequencyHz - 1000) < 15);
        Assert.False(sig.Peaks.ContainsKey(ShazamSignature.Band.Hz3500_5500));
    }

    [Fact]
    public void EncodingHasValidHeaderAndCrc()
    {
        var sig = ShazamSignatureGenerator.SignatureFrom(Melody(6));
        var data = sig.Encode();
        uint U32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
        Assert.Equal(0xCAFE_2580u, U32(0));
        Assert.Equal(0x9411_9C00u, U32(12));
        Assert.Equal(3u << 27, U32(28));                         // 16 kHz
        Assert.Equal(data.Length - 48, (int)U32(8));             // size minus header
        Assert.Equal(Crc32.Checksum(data.AsSpan(8)), U32(4));
        Assert.Equal(0x4000_0000u, U32(48));
        Assert.StartsWith("data:audio/vnd.shazam.sig;base64,", sig.DataUri());
    }

    [Fact]
    public void EncodingIsDeterministic() =>
        Assert.Equal(ShazamSignatureGenerator.SignatureFrom(Melody(6)).Encode(), ShazamSignatureGenerator.SignatureFrom(Melody(6)).Encode());

    /// <summary>Same golden value as the Mac app's SignatureTests.swift: the two implementations must produce
    /// byte-identical fingerprints for the same audio.</summary>
    [Fact]
    public void EncodingMatchesMacGolden()
    {
        var data = ShazamSignatureGenerator.SignatureFrom(Melody(6)).Encode();
        var hex = Convert.ToHexStringLower(SHA256.HashData(data));
        Assert.Equal(SignatureGolden.Melody6s, hex);
    }
}

internal static class SignatureGolden
{
    public const string Melody6s = "eb35ee66f36c70db46fd123a19da720ae69abea9fc8d364470e05e930219a3ed";
}
