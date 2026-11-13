using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using Sika.Core.Audio;
using Sika.Core.Support;

namespace Sika.Windows;

/// <summary>
/// Hears what the PC plays: WASAPI loopback on the default output device (the Mac app's SystemAudioTap).
/// No microphone and no permission prompt. Handles the Windows-specific quirks:
/// - loopback delivers <em>no packets</em> while nothing plays, so gaps are filled with silence (the engine's
///   pause detection needs a steady stream, like the Mac tap gives);
/// - the default device can change (headphones, Bluetooth, HDMI): capture re-opens on the new one;
/// - a device that disappears mid-capture is retried every few seconds.
/// </summary>
public sealed class WasapiLoopbackSource : IAudioSource, IDisposable
{
    public sealed record OutputInfo(string Device, bool Muted, float Volume, string Format);

    private readonly object _lock = new();
    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly DeviceNotifications _notifications;
    private WasapiLoopbackCapture? _capture;
    private MMDevice? _device;
    private To16kMono? _converter;
    private bool _isFloat;
    private Action<short[]>? _handler;
    private Timer? _gapTimer;
    private Timer? _retryTimer;
    private DateTime _fedUntil = DateTime.UtcNow;
    private bool _running;
    private volatile CaptureStatus _status = CaptureStatus.Unknown;

    public WasapiLoopbackSource() => _notifications = new DeviceNotifications(this);

    public string Label { get { lock (_lock) return _device is { } d ? $"system audio ({d.FriendlyName})" : "system audio"; } }

    public CaptureStatus Status => _status;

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

    /// <summary>Default output device, mute state and mix format (for Troubleshooting / diagnostics).</summary>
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
                _device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var capture = new WasapiLoopbackCapture(_device);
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
                Log.Info($"audio: capturing {_device.FriendlyName} ({fmt.SampleRate} Hz, {fmt.Channels} ch, {(_isFloat ? "float" : "16-bit")})");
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
        Log.Info("audio: default output device changed");
        ScheduleRetry(500);       // let Windows settle, then re-open on the new device
    }

    /// <summary>IMMNotificationClient: tells us when the default output device changes.</summary>
    private sealed class DeviceNotifications(WasapiLoopbackSource owner) : IMMNotificationClient
    {
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow == DataFlow.Render && role == Role.Multimedia) owner.DefaultDeviceChanged();
        }

        public void OnDeviceStateChanged(string deviceId, DeviceState newState) { }
        public void OnDeviceAdded(string pwstrDeviceId) { }
        public void OnDeviceRemoved(string deviceId) { }
        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
    }
}
