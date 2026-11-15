using System.Diagnostics;
using Sika.Core.Audio;
using Sika.Core.Lyrics;
using Sika.Core.Player;
using Sika.Core.Playback;
using Sika.Core.Recognition;
using Sika.Core.Store;
using Sika.Core.Support;
#if WINDOWS
using NAudio.Wave;
using Sika.Windows;
#endif

const string Usage = """
sika-cli: debug tool for the Sika engine (Windows port)

  sika-cli recognize <audio-file> [startSec=30] [lengthSec=10]   (WAV anywhere; mp3/m4a/… on Windows)
  sika-cli lyrics "<title>" "<artist>" [lines=8]                  (shows pronunciation for non-Latin lyrics)
  sika-cli romanize "<text>" [ja|zh]                             (pronunciation in Latin letters)
  sika-cli listen [--interval 10] [--seconds N] [--mic|--both|--pear]
      (Windows: live, from what the PC plays, the microphone, or both.
       --pear: follow Pear Desktop's API Server while it plays, else the PC. Shares the app's token.)
  sika-cli record <dir> [seconds=10] [--mic]                      (Windows: saves raw + engine audio, asks Shazam per channel)
  sika-cli loopback-test                                         (Windows: plays a tone and checks capture hears it)
  sika-cli devices                                                (Windows: default output device and mute state)
  sika-cli media [seconds=20]                                     (Windows: what the media controls say is playing)

""";

Console.OutputEncoding = System.Text.Encoding.UTF8;
System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
#if WINDOWS
Romanizer.JapaneseReader = new WinJapaneseReader();
#endif
Log.EchoToStdout = false;
var a = args.Skip(1).ToArray();
return args.FirstOrDefault() switch
{
    "recognize" => await Recognize(a),
    "lyrics" => await Lyrics(a),
    "romanize" => Romanize(a),
#if WINDOWS
    "listen" => await Listen(a),
    "loopback-test" => await LoopbackTest(),
    "record" => await Record(a),
    "devices" => Devices(),
    "media" => await Media(a),
#endif
    _ => PrintUsage(),
};

static int PrintUsage() { Console.Write(Usage); return 2; }

static short[] ReadClip(string path, double start, double length)
{
    if (Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase))
        return WavFile.Read16kMono(path, start, length);
#if WINDOWS
    using var reader = new MediaFoundationReader(path);
    var fmt = reader.WaveFormat;
    reader.CurrentTime = TimeSpan.FromSeconds(start);
    var floats = new List<float>();
    var provider = reader.ToSampleProvider();
    var buf = new float[fmt.SampleRate * fmt.Channels];
    var want = (int)(length * fmt.SampleRate) * fmt.Channels;
    int n;
    while (floats.Count < want && (n = provider.Read(buf, 0, Math.Min(buf.Length, want - floats.Count))) > 0) floats.AddRange(buf.Take(n));
    return new To16kMono(fmt.SampleRate, fmt.Channels).Convert(floats.ToArray());
#else
    throw new NotSupportedException("only .wav files on this platform (convert with: afconvert -f WAVE -d LEI16 in.mp3 out.wav)");
#endif
}

static async Task<int> Recognize(string[] a)
{
    if (a.Length == 0) return PrintUsage();
    var start = a.Length > 1 && double.TryParse(a[1], out var s) ? s : 30;
    var length = a.Length > 2 && double.TryParse(a[2], out var l) ? l : 10;
    try
    {
        var samples = ReadClip(a[0], start, length);
        var sw = Stopwatch.StartNew();
        var result = await new ShazamRecognizer().RecognizeAsync(samples);
        var ms = sw.ElapsedMilliseconds;
        switch (result)
        {
            case RecognitionResult.Match m:
                var t = m.Track;
                Console.WriteLine($"MATCH ({ms} ms): {t.Title} — {t.Artist}{(t.Album is { } al ? $" [{al}]" : "")}");
                Console.WriteLine($"  id={t.Id} isrc={t.Isrc ?? "-"} clip start {start:0.0}s, offset {t.Offset:0.00}s (Δ {t.Offset - start:+0.00;-0.00}s)");
                return 0;
            case RecognitionResult.NoMatch nm:
                Console.WriteLine($"noMatch ({ms} ms){(nm.RetryAfter is { } r ? $" retry in {r:0}s" : "")}");
                return 1;
        }
    }
    catch (Exception e)
    {
        Console.WriteLine($"error: {e.Message}");
    }
    return 1;
}

static async Task<int> Lyrics(string[] a)
{
    if (a.Length < 2) return PrintUsage();
    var track = new RecognizedTrack("cli", a[0], a[1], null, null, null, 0);
    try
    {
        if (await new LrclibProvider().LyricsForAsync(track) is not { } found) { Console.WriteLine("not found"); return 1; }
        var l = found.WithPronunciation();
        Console.WriteLine($"{l.Source} {(l.IsSynced ? $"(synced, {l.Lines.Count} lines)" : "(plain only)")}");
        var count = a.Length > 2 && int.TryParse(a[2], out var c) ? c : 8;
        foreach (var line in l.Lines.Take(count))
        {
            Console.WriteLine($"  {line.Time,6:0.00}  {line.Text}");
            if (line.Pronunciation is { } p) Console.WriteLine($"          ↳ {p}");
        }
        return 0;
    }
    catch (Exception e)
    {
        Console.WriteLine($"error: {e.Message}");
        return 1;
    }
}

static int Romanize(string[] a)
{
    var text = a.FirstOrDefault() ?? "";
    var hint = a.Length > 1 ? a[1] switch { "ja" => Romanizer.Hint.Japanese, "zh" => Romanizer.Hint.Chinese, _ => Romanizer.Hint.None } : Romanizer.Hint.None;
    Console.WriteLine(Romanizer.Romanize(text, hint) ?? "(already Latin)");
    Console.Error.WriteLine($"(ICU: {Icu.LibraryName ?? "not found"}; Japanese reader: {Romanizer.JapaneseReader?.GetType().Name ?? "none"})");
    return 0;
}

#if WINDOWS
static async Task<int> Listen(string[] a)
{
    var options = new NowPlayingEngine.Options();
    double? seconds = null;
    var mic = a.Contains("--mic");
    var both = a.Contains("--both");
    var pear = a.Contains("--pear");
    a = a.Where(x => x is not ("--mic" or "--both" or "--pear")).ToArray();
    for (var i = 0; i + 1 < a.Length; i += 2)
    {
        switch (a[i])
        {
            case "--interval": options.Scheduler.TrackingInterval = double.Parse(a[i + 1]); break;
            case "--seconds": seconds = double.Parse(a[i + 1]); break;
            default: return PrintUsage();
        }
    }
    Log.EchoToStdout = true;
    IAudioSource source = both ? new FallbackAudioSource(new WasapiLoopbackSource(), new WasapiMicrophoneSource())
        : mic ? new WasapiMicrophoneSource() : new WasapiLoopbackSource();
    using var sourceLifetime = (IDisposable)source;
    using var media = new WinMediaSessions();
    if (!mic) options.MediaHint = () => source.Input == AudioInput.SystemAudio ? media.Current : null;
    IPlayerLink? player = pear ? new PearDesktopLink(new AppPaths().PearDesktopToken) : null;
    var engine = new NowPlayingEngine(source, options: options, player: player);
    string? lastSong = null;
    engine.Changed += np =>
    {
        if (np.Track is { } t && t.Id != lastSong)
        {
            lastSong = t.Id;
            Console.WriteLine($"🎵 {t.Title} — {t.Artist}{(np.FollowingPlayer ? " (Pear Desktop)" : "")}");
        }
        if (np.CurrentLine is { } line)
            Console.WriteLine($"   {(int)line.Time / 60}:{line.Time % 60:00.0}  {(line.Text.Length == 0 ? "♪" : line.Text)}" +
                              (line.Pronunciation is { } p ? $"   ({p})" : ""));
    };
    engine.Start();
    if (seconds is { } s) await Task.Delay(TimeSpan.FromSeconds(s));
    else await Task.Delay(Timeout.Infinite);
    var final = engine.Snapshot;
    Console.WriteLine($"status={final.Status} track={(final.Track is { } t ? $"{t.Title} — {t.Artist}" : "none")} level={final.LevelDb:0} dB");
    engine.Stop(stopAudio: true);
    return final.Track is null ? 1 : 0;
}

/// <summary>Records what a capture delivers (raw, as Windows gives it) and what the engine hears (16 kHz mono),
/// then asks Shazam about the engine's clip and about each raw channel on its own. Shows whether a failure to
/// recognise comes from the sound itself or from turning it into mono.</summary>
static async Task<int> Record(string[] a)
{
    var mic = a.Contains("--mic");
    a = a.Where(x => x != "--mic").ToArray();
    var dir = a.Length > 0 ? a[0] : ".";
    var seconds = a.Length > 1 ? double.Parse(a[1]) : 10;
    Directory.CreateDirectory(dir);

    using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
    var device = enumerator.GetDefaultAudioEndpoint(mic ? NAudio.CoreAudioApi.DataFlow.Capture : NAudio.CoreAudioApi.DataFlow.Render,
                                                    NAudio.CoreAudioApi.Role.Multimedia);
    using var raw = mic ? new NAudio.CoreAudioApi.WasapiCapture(device) : new WasapiLoopbackCapture(device);
    var fmt = raw.WaveFormat;
    var rawPath = Path.Combine(dir, "raw.wav");
    var perChannel = Enumerable.Range(0, fmt.Channels).Select(_ => new List<float>()).ToArray();
    using (var writer = new WaveFileWriter(rawPath, fmt))
    {
        raw.DataAvailable += (_, e) =>
        {
            writer.Write(e.Buffer, 0, e.BytesRecorded);
            if (fmt.Encoding != WaveFormatEncoding.IeeeFloat && fmt is not WaveFormatExtensible { BitsPerSample: 32 }) return;
            var n = e.BytesRecorded / 4;
            for (var i = 0; i < n; i++) perChannel[i % fmt.Channels].Add(BitConverter.ToSingle(e.Buffer, i * 4));
        };

        // The engine's view, through the same source class Sika uses.
        IAudioSource source = mic ? new WasapiMicrophoneSource() : new WasapiLoopbackSource();
        var engineView = new List<short>();
        source.Start(s => { lock (engineView) engineView.AddRange(s); });
        raw.StartRecording();
        Console.WriteLine($"recording {seconds:0} s from {device.FriendlyName} ({fmt})…");
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        raw.StopRecording();
        source.Stop();
        (source as IDisposable)?.Dispose();

        short[] clip;
        lock (engineView) clip = engineView.ToArray();
        using (var w = new WaveFileWriter(Path.Combine(dir, "engine.wav"), new WaveFormat(16_000, 16, 1)))
            foreach (var s in clip) w.WriteSample(s / 32768f);
        Console.WriteLine($"saved {rawPath} and engine.wav");

        async Task Try(string what, short[] samples)
        {
            var take = samples.Length > 12 * 16_000 ? samples[^(12 * 16_000)..] : samples;
            var level = AudioRing.LevelDb(take);
            string answer;
            try
            {
                answer = await new ShazamRecognizer().RecognizeAsync(take) switch
                {
                    RecognitionResult.Match m => $"MATCH {m.Track.Title} — {m.Track.Artist}",
                    _ => "no match",
                };
            }
            catch (Exception e) { answer = $"error: {e.Message}"; }
            Console.WriteLine($"  {what,-14} level {level,6:0.0} dBFS  →  {answer}");
        }
        await Try("engine (mono)", clip);
        for (var c = 0; c < fmt.Channels; c++)
            await Try($"channel {c + 1}", new To16kMono(fmt.SampleRate, 1).Convert(perChannel[c].ToArray()));
        if (fmt.Channels == 2)
        {
            var diff = perChannel[0].Zip(perChannel[1], (l, r) => (l - r) / 2).ToArray();
            await Try("L − R", new To16kMono(fmt.SampleRate, 1).Convert(diff));
        }
    }
    return 0;
}

/// <summary>Plays a 1 kHz tone through the default output while capturing loopback; checks level and pitch.</summary>
static async Task<int> LoopbackTest()
{
    using var source = new WasapiLoopbackSource();
    var ring = new AudioRing(6);
    source.Start(s => ring.Append(s));
    await Task.Delay(500);
    Console.WriteLine($"device: {source.Output()?.Device ?? "?"}, muted={source.Output()?.Muted}, volume={source.Output()?.Volume:0.00}");

    var tone = new NAudio.Wave.SampleProviders.SignalGenerator(48_000, 2)
        { Frequency = 1000, Gain = 0.2, Type = NAudio.Wave.SampleProviders.SignalGeneratorType.Sin };
    using var output = new WasapiOut(NAudio.CoreAudioApi.AudioClientShareMode.Shared, 50);
    output.Init(tone.Take(TimeSpan.FromSeconds(3)));
    output.Play();
    await Task.Delay(3200);
    var clip = ring.Latest(2.5);
    var level = AudioRing.LevelDb(clip);
    var crossings = 0;
    for (var i = 1; i < clip.Length; i++) if ((clip[i - 1] < 0) != (clip[i] < 0)) crossings++;
    var freq = crossings / 2.0 / (clip.Length / 16_000.0);
    Console.WriteLine($"captured {clip.Length / 16_000.0:0.0}s: level {level:0.0} dBFS, pitch ≈ {freq:0} Hz, status {source.Status}");
    source.Stop();
    var ok = level > -50 && Math.Abs(freq - 1000) < 30;
    Console.WriteLine(ok ? "OK: loopback hears what the PC plays" : "FAIL: loopback did not hear the tone (muted? exclusive mode? no output device?)");
    return ok ? 0 : 1;
}

/// <summary>Prints Windows' now-playing hint whenever it changes (Sika uses it to react faster to song changes).</summary>
static async Task<int> Media(string[] a)
{
    var seconds = a.Length > 0 ? double.Parse(a[0]) : 20;
    using var sessions = new WinMediaSessions(pollSeconds: 3600);
    string? last = null;
    var end = DateTime.UtcNow.AddSeconds(seconds);
    do
    {
        var h = await sessions.PollAsync();
        var text = h?.ToString() ?? "no media session";
        if (text != last) Console.WriteLine($"{DateTime.Now:HH:mm:ss}  {text}");
        last = text;
        await Task.Delay(500);
    } while (DateTime.UtcNow < end);
    return last is null ? 1 : 0;
}

static int Devices()
{
    using var source = new WasapiLoopbackSource();
    source.Start(_ => { });
    Thread.Sleep(300);
    var o = source.Output();
    Console.WriteLine(o is null ? $"no capture ({source.Status})" : $"{o.Device}: {o.Format}, muted={o.Muted}, volume={o.Volume:0.00}");
    source.Stop();
    return o is null ? 1 : 0;
}
#endif
