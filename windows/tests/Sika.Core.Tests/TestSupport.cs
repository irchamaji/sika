using System.Runtime.CompilerServices;
using Sika.Core.Audio;
using Sika.Core.Lyrics;
using Sika.Core.Playback;
using Sika.Core.Recognition;
using Sika.Core.Store;
using Sika.Core.Support;

namespace Sika.Core.Tests;

internal static class TestSetup
{
    /// <summary>Tests must not write fake songs into the real log (roadmap 1.2).</summary>
    [ModuleInitializer]
    internal static void Init()
    {
        Log.Enabled = false;
        Romanizer.JapaneseReader = new FakeJapaneseReader();
    }
}

internal static class Signals
{
    /// <summary>16 kHz mono tone(s), deterministic.</summary>
    public static short[] Tone(double[] freqs, double seconds, double amplitude = 8000)
    {
        var n = (int)(seconds * 16_000);
        var out_ = new short[n];
        for (var i = 0; i < n; i++)
        {
            var t = i / 16_000.0;
            var v = freqs.Sum(f => Math.Sin(2 * Math.PI * f * t)) / freqs.Length;
            out_[i] = (short)Math.Clamp((int)(v * amplitude), short.MinValue, short.MaxValue);
        }
        return out_;
    }

    /// <summary>A deterministic "music-like" signal: a few tones that change every 0.5 s.</summary>
    public static short[] Melody(double seconds)
    {
        double[][] notes = [[440, 880], [523, 1046, 2093], [659, 1318], [784, 3136], [392, 1568, 4000]];
        var out_ = new List<short>();
        var k = 0;
        while (out_.Count / 16_000.0 < seconds)
        {
            out_.AddRange(Tone(notes[k % notes.Length], 0.5));
            k++;
        }
        return out_.Take((int)(seconds * 16_000)).ToArray();
    }

    public static RecognizedTrack Track(string id, double offset = 10) =>
        new(id, $"Song {id}", "Artist", null, null, null, offset);

    public static AppPaths TempPaths() =>
        new(Path.Combine(Path.GetTempPath(), "sika-tests-" + Guid.NewGuid().ToString("N")));

    public static async Task<bool> WaitUntil(double timeout, Func<bool> cond, int stepMs = 20)
    {
        var end = DateTime.UtcNow.AddSeconds(timeout);
        while (DateTime.UtcNow < end)
        {
            if (cond()) return true;
            await Task.Delay(stepMs);
        }
        return cond();
    }

    /// <summary>True if <paramref name="cond"/> holds the whole time.</summary>
    public static async Task<bool> Stays(double seconds, Func<bool> cond)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            if (!cond()) return false;
            await Task.Delay(20);
        }
        return true;
    }
}

internal sealed class FakeSource : IAudioSource
{
    private Action<short[]>? _handler;
    public string Label => "fake";
    public CaptureStatus Status { get; set; } = CaptureStatus.Working;
    public AudioInput Input { get; set; } = AudioInput.SystemAudio;
    public void Start(Action<short[]> handler) => _handler = handler;
    public void Stop() { }
    public void Push(short[] samples) => _handler?.Invoke(samples);
}

internal sealed class ScriptedRecognizer : IRecognizer
{
    public abstract record Step
    {
        public sealed record MatchStep(RecognizedTrack Track) : Step;
        public sealed record NoMatchStep : Step;
        public sealed record FailStep : Step;
    }

    public static Step Match(RecognizedTrack t) => new Step.MatchStep(t);
    public static readonly Step NoMatch = new Step.NoMatchStep();
    public static readonly Step Fail = new Step.FailStep();

    private readonly object _lock = new();
    private readonly List<Step> _steps;
    private int _calls;
    public int Calls { get { lock (_lock) return _calls; } }

    public ScriptedRecognizer(params Step[] steps) => _steps = steps.ToList();

    public Task<RecognitionResult> RecognizeAsync(short[] samples16k, CancellationToken ct = default)
    {
        Step step;
        lock (_lock)
        {
            _calls++;
            step = _steps[0];
            if (_steps.Count > 1) _steps.RemoveAt(0);      // last step repeats
        }
        return step switch
        {
            Step.MatchStep m => Task.FromResult<RecognitionResult>(new RecognitionResult.Match(m.Track)),
            Step.NoMatchStep => Task.FromResult<RecognitionResult>(new RecognitionResult.NoMatch(null)),
            _ => Task.FromException<RecognitionResult>(new HttpRequestException("offline", null, null)),
        };
    }
}

internal sealed class StaticLyrics(double? duration = null) : ILyricsProvider
{
    public Task<Lyrics.Lyrics?> LyricsForAsync(RecognizedTrack track, CancellationToken ct = default) =>
        Task.FromResult<Lyrics.Lyrics?>(new Lyrics.Lyrics("static", LrcParser.Parse("[00:00]intro\n[00:12]first\n[00:30]second"), null, duration: duration));
}

internal sealed class CountingProvider(Lyrics.Lyrics? result) : ILyricsProvider
{
    private int _calls;
    public int Calls => Volatile.Read(ref _calls);

    public Task<Lyrics.Lyrics?> LyricsForAsync(RecognizedTrack track, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _calls);
        return Task.FromResult(result);
    }
}

/// <summary>Stands in for Windows' JapanesePhoneticAnalyzer in tests that run on the Mac: fixed word splits
/// and readings (the same splits Apple's tokenizer makes), so the romaji rules can be tested anywhere.</summary>
internal sealed class FakeJapaneseReader : IJapaneseReader
{
    private static readonly Dictionary<string, (string, string)[]> Splits = new()
    {
        ["今日は良い天気ですね"] = [("今日", "きょう"), ("は", "は"), ("良い", "よい"), ("天気", "てんき"), ("です", "です"), ("ね", "ね")],
        ["君の名は。"] = [("君", "きみ"), ("の", "の"), ("名", "な"), ("は", "は"), ("。", "。")],
        ["東京タワーへ行こう"] = [("東京", "とうきょう"), ("タワー", "たわー"), ("へ", "へ"), ("行こう", "いこう")],
        ["夜に駆ける"] = [("夜", "よる"), ("に", "に"), ("駆ける", "かける")],
        ["愛してる I love you"] = [("愛し", "あいし"), ("てる", "てる"), (" ", " "), ("I", "I"), (" ", " "), ("love", "love"), (" ", " "), ("you", "you")],
        ["「さよなら」だけだった"] = [("「", "「"), ("さよなら", "さよなら"), ("」", "」"), ("だけ", "だけ"), ("だっ", "だっ"), ("た", "た")],
        ["二人だけの空が広がる夜に"] = [("二人", "ふたり"), ("だけ", "だけ"), ("の", "の"), ("空", "そら"), ("が", "が"), ("広がる", "ひろがる"), ("夜", "よる"), ("に", "に")],
        ["東京"] = [("東京", "とうきょう")],
        ["沈むように溶けてゆくように"] = [("沈む", "しずむ"), ("よう", "よう"), ("に", "に"), ("溶け", "とけ"), ("て", "て"), ("ゆく", "ゆく"), ("よう", "よう"), ("に", "に")],
    };

    public IReadOnlyList<JapaneseWord> Words(string text) =>
        Splits.TryGetValue(text, out var w) ? w.Select(x => new JapaneseWord(x.Item1, x.Item2)).ToList() : [];
}
