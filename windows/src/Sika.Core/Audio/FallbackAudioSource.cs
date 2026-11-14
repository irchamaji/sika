using Sika.Core.Support;

namespace Sika.Core.Audio;

/// <summary>
/// Decides which input to use while both run: what the PC plays wins whenever it is audible; the microphone takes
/// over once the PC has been quiet for <see cref="Hold"/> seconds. The hold is longer than the engine's silence hold
/// (1.5 s), so a switch to the microphone always comes after a short silence, which the engine treats as a song
/// boundary (pause, then a fresh match). Port of InputArbiter in FallbackAudioSource.swift; unit-tested with explicit times.
/// </summary>
public sealed class InputArbiter
{
    public double ThresholdDb { get; init; } = -50;
    public double Hold { get; init; } = 3;
    /// <summary>When the PC was last audible.</summary>
    public DateTime? SystemHeardAt { get; private set; }

    /// <summary>A chunk of system audio arrived with this level.</summary>
    public void SystemAudio(double levelDb, DateTime now)
    {
        if (levelDb > ThresholdDb) SystemHeardAt = now;
    }

    public AudioInput Active(DateTime now) =>
        SystemHeardAt is { } t && (now - t).TotalSeconds < Hold ? AudioInput.SystemAudio : AudioInput.Microphone;
}

/// <summary>
/// Runs the loopback capture and the microphone together and passes on one of them (see <see cref="InputArbiter"/>):
/// the PC while it plays, otherwise the microphone. The engine sees one steady stream.
/// </summary>
public sealed class FallbackAudioSource : IAudioSource, IDisposable
{
    private readonly object _lock = new();
    private readonly InputArbiter _arbiter;
    private readonly Func<DateTime> _now;
    private AudioInput? _lastActive;
    private DateTime _fallbackDeliveredAt = DateTime.MinValue;

    public IAudioSource Primary { get; }
    public IAudioSource Fallback { get; }

    public FallbackAudioSource(IAudioSource primary, IAudioSource fallback, InputArbiter? arbiter = null, Func<DateTime>? now = null)
    {
        Primary = primary;
        Fallback = fallback;
        _arbiter = arbiter ?? new InputArbiter();
        _now = now ?? (() => DateTime.UtcNow);
    }

    public string Label => $"{Primary.Label}, else {Fallback.Label}";

    /// <summary>The input in use right now.</summary>
    public AudioInput Input { get { lock (_lock) return _arbiter.Active(_now()); } }

    /// <summary>Health of the input in use (a broken loopback doesn't matter while the microphone covers).</summary>
    public CaptureStatus Status => Input == AudioInput.SystemAudio ? Primary.Status : Fallback.Status;

    public void Start(Action<short[]> handler)
    {
        Primary.Start(s => Receive(s, AudioInput.SystemAudio, handler));
        Fallback.Start(s => Receive(s, AudioInput.Microphone, handler));
    }

    public void Stop()
    {
        Primary.Stop();
        Fallback.Stop();
    }

    public void Dispose()
    {
        (Primary as IDisposable)?.Dispose();
        (Fallback as IDisposable)?.Dispose();
    }

    private void Receive(short[] samples, AudioInput source, Action<short[]> handler)
    {
        if (samples.Length == 0) return;
        lock (_lock)
        {
            var t = _now();
            if (source == AudioInput.SystemAudio) _arbiter.SystemAudio(AudioRing.LevelDb(samples), t);
            else _fallbackDeliveredAt = t;
            var active = _arbiter.Active(t);
            if (active != _lastActive)
            {
                if (_lastActive is not null) Log.Info($"audio: now listening to {(active == AudioInput.SystemAudio ? "the PC" : "the microphone")}");
                _lastActive = active;
            }
            if (active == source) handler(samples);
            else if (active == AudioInput.Microphone && (t - _fallbackDeliveredAt).TotalSeconds > 0.5)
                // The microphone delivers nothing (no device, capture failed): keep the stream going with digital
                // silence, so the engine pauses and can show its "can't hear the microphone" hint.
                handler(new short[samples.Length]);
        }
    }
}
