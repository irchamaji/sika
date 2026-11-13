using System.Runtime.CompilerServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Sika.Core.Audio;
using Sika.Core.Lyrics;
using Sika.Core.Support;
using Sika.Windows;
using Xunit.Abstractions;

namespace Sika.Windows.Tests;

internal static class Setup
{
    [ModuleInitializer]
    internal static void Init()
    {
        Log.Enabled = false;
        Romanizer.JapaneseReader = new WinJapaneseReader();
    }
}

/// <summary>Windows ships ICU as icu.dll; these transforms carry Chinese, Cyrillic and full-width text.</summary>
public class WindowsIcuTests
{
    [Fact]
    public void IcuDllHasTheTransformsSikaUses()
    {
        Assert.True(Icu.IsAvailable, "icu.dll not found");
        Assert.True(Icu.Supports("Han-Latin"), "no Han-Latin in Windows' ICU");
        Assert.True(Icu.Supports("Any-Latin"));
        Assert.True(Icu.Supports("Fullwidth-Halfwidth"));
    }

    [Theory]
    [InlineData("月亮代表我的心", "yuè liàng dài biǎo wǒ de xīn")]
    [InlineData("我爱你 baby", "wǒ ài nǐ baby")]
    [InlineData("Привет мир", "Privet mir")]
    public void SameAsTheMac(string input, string expected) => Assert.Equal(expected, Romanizer.Romanize(input));
}

/// <summary>The real JapanesePhoneticAnalyzer. The expectations are the Mac's (RomanizerTests.swift); where Microsoft's
/// dictionary reads a word differently, the failure message shows the Windows reading.</summary>
public class JapaneseAnalyzerTests(ITestOutputHelper output)
{
    [Fact]
    public void AnalyzerReturnsWordsWithReadings()
    {
        var words = new WinJapaneseReader().Words("今日は良い天気ですね");
        output.WriteLine(string.Join(" | ", words.Select(w => $"{w.Display}/{w.Reading}")));
        Assert.NotEmpty(words);
        Assert.Contains(words, w => w.Display == "今日" && w.Reading == "きょう");
        Assert.Contains(words, w => w.Display == "は");
    }

    [Theory]
    [InlineData("今日は良い天気ですね", "kyou wa yoi tenki desu ne")]
    [InlineData("君の名は。", "kimi no na wa.")]
    [InlineData("東京タワーへ行こう", "toukyou tawā e ikou")]
    [InlineData("夜に駆ける", "yoru ni kakeru")]
    [InlineData("「さよなら」だけだった", "\"sayonara\" dake datta")]
    [InlineData("二人だけの空が広がる夜に", "futari dake no sora ga hirogaru yoru ni")]
    public void RomanizesLikeTheMac(string input, string expected)
    {
        var actual = Romanizer.Romanize(input);
        output.WriteLine($"{input} → {actual}");
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void LongLinesAreSplitForTheAnalyzer()
    {
        var text = string.Concat(Enumerable.Repeat("夜空に光る星のように、", 15));
        var chunks = WinJapaneseReader.Chunks(text).ToList();
        Assert.All(chunks, c => Assert.True(c.Length <= 90));
        Assert.Equal(text, string.Concat(chunks));
        Assert.False(Romanizer.NeedsRomanization(Romanizer.Romanize(text) ?? ""));
    }
}

/// <summary>Plays a tone through the default output and checks loopback capture hears it (needs a real or virtual
/// audio device; GitHub's hosted runners have none, so this returns early there).</summary>
public class LoopbackTests(ITestOutputHelper output)
{
    [Fact]
    public async Task HearsWhatThePcPlays()
    {
        using var enumerator = new MMDeviceEnumerator();
        if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
        {
            output.WriteLine("no output device: skipped");
            return;
        }
        using var source = new WasapiLoopbackSource();
        var ring = new AudioRing(6);
        source.Start(s => ring.Append(s));
        await Task.Delay(400);
        Assert.Equal(CaptureStatus.Working, source.Status);
        output.WriteLine($"output: {source.Output()}");

        var tone = new SignalGenerator(48_000, 2) { Frequency = 1000, Gain = 0.2, Type = SignalGeneratorType.Sin };
        using (var player = new WasapiOut(AudioClientShareMode.Shared, 50))
        {
            player.Init(tone.Take(TimeSpan.FromSeconds(2.5)));
            player.Play();
            await Task.Delay(2700);
        }
        var clip = ring.Latest(2);
        var level = AudioRing.LevelDb(clip);
        var crossings = 0;
        for (var i = 1; i < clip.Length; i++) if ((clip[i - 1] < 0) != (clip[i] < 0)) crossings++;
        var freq = crossings / 2.0 / (clip.Length / 16_000.0);
        output.WriteLine($"level {level:0.0} dBFS, pitch {freq:0} Hz");
        if (source.Output()?.Muted == true)
        {
            output.WriteLine("output is muted: level not checked (driver-dependent)");
            return;
        }
        Assert.True(level > -50, $"heard nothing (level {level:0.0} dBFS)");
        Assert.InRange(freq, 970, 1030);
    }

    [Fact]
    public async Task SilenceKeepsFlowingWhenNothingPlays()
    {
        using var enumerator = new MMDeviceEnumerator();
        if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) return;
        using var source = new WasapiLoopbackSource();
        var received = 0;
        source.Start(s => Interlocked.Add(ref received, s.Length));
        await Task.Delay(1500);
        source.Stop();
        // Whether or not something plays, about 1.5 s of samples must arrive (real audio or filled-in silence).
        Assert.InRange(received, 16_000, 16_000 * 3);
    }
}
