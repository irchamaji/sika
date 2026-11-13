using Sika.Core.Audio;
using Sika.Core.Lyrics;
using Sika.Core.Playback;
using Sika.Core.Recognition;
using Sika.Core.Store;

namespace Sika.App;

/// <summary>
/// <c>--demo</c>: a fake song with original sample lyrics (Japanese, Korean, English) and a synthetic audio stream,
/// so the panel, tray and windows can be checked and screenshotted with no music, network, or Shazam.
/// Data goes to a temp folder, never into the real history.
/// </summary>
internal static class DemoMode
{
    public sealed record Parts(NowPlayingEngine Engine, IAudioSource Source);

    private const string Lrc = """
        [00:00.00]Sika demo
        [00:04.00]夜空に光る星のように
        [00:08.00]Every line slides up like this
        [00:12.00]次の行がここに来る
        [00:16.00]
        [00:19.00]노래가 흘러가요
        [00:23.00]A very long line that has to shrink a little so that it still fits inside the panel
        [00:28.00]月の光が道を照らす
        [00:32.00]Last line, then it starts again
        """;

    public static Parts Create(AppPaths paths, NowPlayingEngine.Options options)
    {
        var source = new DemoSource();
        var engine = new NowPlayingEngine(source, new DemoRecognizer(), new DemoLyrics(),
                                          new TrackPrefsStore(paths), new HistoryStore(paths), options: options);
        return new Parts(engine, source);
    }

    private sealed class DemoRecognizer : IRecognizer
    {
        private readonly DateTime _start = DateTime.UtcNow;

        public async Task<RecognitionResult> RecognizeAsync(short[] samples16k, CancellationToken ct = default)
        {
            await Task.Delay(600, ct);       // feels like a network round trip
            var clip = samples16k.Length / 16_000.0;
            var position = ((DateTime.UtcNow - _start).TotalSeconds + 2) % 36;
            return new RecognitionResult.Match(new RecognizedTrack("sika-demo", "夜に光る (Demo)", "Sika", "Demo Album", null, null, Math.Max(0, position - clip)));
        }
    }

    private sealed class DemoLyrics : ILyricsProvider
    {
        public Task<Sika.Core.Lyrics.Lyrics?> LyricsForAsync(RecognizedTrack track, CancellationToken ct = default) =>
            Task.FromResult<Sika.Core.Lyrics.Lyrics?>(new Sika.Core.Lyrics.Lyrics("Demo lyrics", LrcParser.Parse(Lrc), null));
    }

    /// <summary>Quiet noise, delivered in real time like a capture device.</summary>
    private sealed class DemoSource : IAudioSource, IDisposable
    {
        private Timer? _timer;
        private readonly Random _random = new(1);
        public string Label => "demo audio";
        public CaptureStatus Status => CaptureStatus.Working;

        public void Start(Action<short[]> handler)
        {
            _timer = new Timer(_ =>
            {
                var chunk = new short[1600];
                for (var i = 0; i < chunk.Length; i++) chunk[i] = (short)_random.Next(-3000, 3000);
                handler(chunk);
            }, null, 0, 100);
        }

        public void Stop() => _timer?.Dispose();
        public void Dispose() => Stop();
    }
}
