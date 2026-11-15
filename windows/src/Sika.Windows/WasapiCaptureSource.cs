using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using Sika.Core.Audio;
using Sika.Core.Support;

namespace Sika.Windows;

/// <summary>
/// WASAPI capture on the default device of one direction: <see cref="WasapiLoopbackSource"/> (what the PC plays) or
/// <see cref="WasapiMicrophoneSource"/> (what the microphone hears). Handles the Windows-specific quirks:
/// - loopback delivers <em>no packets</em> while nothing plays, so gaps are filled with silence (the engine's
///   pause detection needs a steady stream, like the Mac tap gives);
/// - the default device can change (headphones, Bluetooth, HDMI, a USB mic): capture re-opens on the new one;
/// - a device that disappears mid-capture is retried every few seconds.
/// </summary>
public abstract class WasapiCaptureSource : IAudioSource, IDisposable
{
    public sealed record OutputInfo(string Device, bool Muted, float Volume, string Format);

    private readonly object _lock = new();
    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly DeviceNotifications _notifications;
    private WasapiCapture? _capture;
    private MMDevice? _device;
    private To16kMono? _converter;
    private bool _isFloat;
    private Action<short[]>? _handler;
    private Timer? _gapTimer;
    private Timer? _retryTimer;
    private DateTime _fedUntil = DateTime.UtcNow;
    private bool _running;
    private volatile CaptureStatus _status = CaptureStatus.Unknown;

    protected WasapiCaptureSource() => _notifications = new DeviceNotifications(this);

    /// <summary>Render = loopback of the output device, Capture = the microphone.</summary>
    protected abstract DataFlow Flow { get; }
    /// <summary>"system audio" / "microphone", for the label and the log.</summary>
    protected abstract string Kind { get; }
    protected abstract WasapiCapture CreateCapture(MMDevice device);

    public abstract AudioInput Input { get; }

    public string Label { get { lock (_lock) return _device is { } d ? $"{Kind} ({d.FriendlyName})" : Kind; } }

    public virtual CaptureStatus Status => _status;

    public void Start(Action<short[]> handler)
    {
        lock (_lock)
        {
            _handler = handler;
            _running = true;
        }
        try { _enumerator.RegisterEndpointNotificationCallback(_notifications); }
        catch (COMException e) { Log.Info($"audio: device notifications unavailable: {e.Message}"); }
        Open();
        _gapTimer = new Timer(_ => FillGap(), null, 100, 100);
    }

    public void Stop()
    {
        lock (_lock) _running = false;
        _gapTimer?.Dispose();
        _retryTimer?.Dispose();
        try { _enumerator.UnregisterEndpointNotificationCallback(_notifications); } catch (COMException) { }
        Close();
    }

    public void Dispose()
    {
        Stop();
        _enumerator.Dispose();
    }

    /// <summary>The device in use, its mute state and mix format (for Troubleshooting / diagnostics).</summary>
    public OutputInfo? Output()
    {
        lock (_lock)
        {
            if (_device is not { } d || _capture is not { } c) return null;
            try
            {
                var v = d.AudioEndpointVolume;
                return new OutputInfo(d.FriendlyName, v.Mute, v.MasterVolumeLevelScalar,
                                      $"{c.WaveFormat.SampleRate} Hz, {c.WaveFormat.Channels} ch, {c.WaveFormat.BitsPerSample}-bit");
            }
            catch (COMException) { return null; }
        }
    }

    private void Open()
    {
        lock (_lock)
        {
            if (!_running) return;
            CloseLocked();
            try
            {
                _device = _enumerator.GetDefaultAudioEndpoint(Flow, Role.Multimedia);
                var capture = CreateCapture(_device);
                var fmt = capture.WaveFormat;
                _isFloat = fmt.BitsPerSample == 32 && (fmt.Encoding == WaveFormatEncoding.IeeeFloat
                    || fmt is WaveFormatExtensible ext && ext.SubFormat == NAudio.Dmo.AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT);
                if (!_isFloat && fmt.BitsPerSample != 16)
                    throw new NotSupportedException($"unsupported mix format: {fmt}");
                _converter = new To16kMono(fmt.SampleRate, fmt.Channels);
                capture.DataAvailable += OnData;
                capture.RecordingStopped += OnStopped;
                capture.StartRecording();
                _capture = capture;
                _fedUntil = DateTime.UtcNow;
                _status = CaptureStatus.Working;
                Log.Info($"audio: capturing {Kind} from {_device.FriendlyName} ({fmt.SampleRate} Hz, {fmt.Channels} ch, {(_isFloat ? "float" : "16-bit")})");
            }
            catch (Exception e) when (e is COMException or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                _status = CaptureStatus.Failed;
                Log.Info($"audio: capture failed: {e.Message}; retrying in 5 s");
                CloseLocked();
                ScheduleRetry(5000);
            }
        }
    }

    private void Close()
    {
        lock (_lock) CloseLocked();
    }

    private void CloseLocked()
    {
        if (_capture is { } c)
        {
            c.DataAvailable -= OnData;
            c.RecordingStopped -= OnStopped;
            try { c.StopRecording(); } catch (Exception) { }
            c.Dispose();
        }
        _capture = null;
        _device?.Dispose();
        _device = null;
    }

    private void ScheduleRetry(int ms)
    {
        _retryTimer?.Dispose();
        _retryTimer = new Timer(_ => Open(), null, ms, Timeout.Infinite);
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        short[] samples;
        Action<short[]>? handler;
        lock (_lock)
        {
            if (sender != _capture || _converter is null || e.BytesRecorded == 0) return;
            var bytes = e.Buffer.AsSpan(0, e.BytesRecorded);
            samples = _isFloat ? _converter.Convert(MemoryMarshal.Cast<byte, float>(bytes))
                               : _converter.Convert(MemoryMarshal.Cast<byte, short>(bytes));
            _fedUntil = DateTime.UtcNow;
            handler = _handler;
        }
        if (samples.Length > 0) handler?.Invoke(samples);
    }

    private void OnStopped(object? sender, StoppedEventArgs e)
    {
        if (sender != _capture) return;
        if (e.Exception is { } ex)
        {
            _status = CaptureStatus.Failed;
            Log.Info($"audio: capture stopped: {ex.Message}; re-opening");
            ScheduleRetry(1000);
        }
    }

    /// <summary>Loopback sends nothing while the PC is silent: feed zeros for gaps longer than 0.2 s.</summary>
    private void FillGap()
    {
        Action<short[]>? handler;
        int n;
        lock (_lock)
        {
            if (!_running) return;
            var now = DateTime.UtcNow;
            var gap = (now - _fedUntil).TotalSeconds;
            if (gap < 0.2) return;
            n = (int)(Math.Min(gap, 2.0) * AudioRing.SampleRate);
            _fedUntil = now;
            handler = _handler;
        }
        if (n > 0) handler?.Invoke(new short[n]);
    }

    private void DefaultDeviceChanged()
    {
        Log.Info($"audio: default {(Flow == DataFlow.Render ? "output" : "input")} device changed");
        ScheduleRetry(500);       // let Windows settle, then re-open on the new device
    }

    /// <summary>IMMNotificationClient: tells us when the default device changes.</summary>
    private sealed class DeviceNotifications(WasapiCaptureSource owner) : IMMNotificationClient
    {
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow == owner.Flow && role == Role.Multimedia) owner.DefaultDeviceChanged();
        }

        public void OnDeviceStateChanged(string deviceId, DeviceState newState) { }
        public void OnDeviceAdded(string pwstrDeviceId) { }
        public void OnDeviceRemoved(string deviceId) { }
        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
    }
}

/// <summary>
/// Hears what the PC plays: WASAPI loopback on the default output device (the Mac app's SystemAudioTap).
/// No microphone and no permission prompt.
/// </summary>
public sealed class WasapiLoopbackSource : WasapiCaptureSource
{
    protected override DataFlow Flow => DataFlow.Render;
    protected override string Kind => "system audio";
    protected override WasapiCapture CreateCapture(MMDevice device) => new WasapiLoopbackCapture(device);
    public override AudioInput Input => AudioInput.SystemAudio;
}

/// <summary>
/// Hears the room through the default recording device (music in a café, an office, from a TV): the Mac app's
/// MicrophoneSource. When Windows' microphone privacy setting blocks desktop apps, WASAPI still opens but delivers
/// silence, so <see cref="Status"/> reads that setting and reports <see cref="CaptureStatus.Failed"/> instead.
/// </summary>
public sealed class WasapiMicrophoneSource : WasapiCaptureSource
{
    protected override DataFlow Flow => DataFlow.Capture;
    protected override string Kind => "microphone";
    protected override WasapiCapture CreateCapture(MMDevice device)
    {
        var capture = new WasapiCapture(device);
        // Laptop microphone arrays clean up speech: noise suppression gates music out and cuts everything above
        // ~4 kHz (measured on an Acer TravelMate with Intel Smart Sound: gaps of digital silence mid-song and
        // −20…−40 dB above 4 kHz, so Shazam never matched). Raw mode skips that processing, like the Mac's
        // microphone input, which has no voice processing either.
        if (RawCapture.TryEnable(capture, device)) Log.Info("audio: microphone in raw mode (no voice processing)");
        return capture;
    }

    public override AudioInput Input => AudioInput.Microphone;

    public override CaptureStatus Status => MicrophoneAccess.IsBlocked() ? CaptureStatus.Failed : base.Status;
}

/// <summary>Windows' "Microphone access" privacy switches (Settings → Privacy &amp; security → Microphone).</summary>
public static class MicrophoneAccess
{
    private const string Store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";

    /// <summary>True when microphone access is off for this device, for this user, or for desktop apps.</summary>
    public static bool IsBlocked()
    {
        try
        {
            return Denied(Microsoft.Win32.Registry.LocalMachine, Store)
                || Denied(Microsoft.Win32.Registry.CurrentUser, Store)
                || Denied(Microsoft.Win32.Registry.CurrentUser, Store + @"\NonPackaged");
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    private static bool Denied(Microsoft.Win32.RegistryKey root, string path)
    {
        using var key = root.OpenSubKey(path);
        return key?.GetValue("Value") is string v && v.Equals("Deny", StringComparison.OrdinalIgnoreCase);
    }
}
