using System.Reflection;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using Sika.Core.Support;

namespace Sika.Windows;

/// <summary>
/// Asks Windows for a "raw" capture stream: no audio processing objects (noise suppression, automatic gain, echo
/// cancellation, the speech band-pass). NAudio 2.2 has no <c>IAudioClient2::SetClientProperties</c>, so this calls it
/// on NAudio's COM object, before <see cref="WasapiCapture.StartRecording"/> initialises the stream.
/// </summary>
internal static class RawCapture
{
    /// <summary>PKEY_Devices_AudioDevice_RawProcessingSupported.</summary>
    private static readonly PropertyKey RawSupported = new(new Guid("8943b373-388c-4395-b557-bc6dbaffafdb"), 2);

    public static bool TryEnable(WasapiCapture capture, MMDevice device)
    {
        try
        {
            if (!Supported(device)) return false;
            var audioClient = typeof(WasapiCapture).GetField("audioClient", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(capture) as AudioClient;
            var com = typeof(AudioClient).GetField("audioClientInterface", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(audioClient);
            if (com is not IAudioClient2 client2) return false;
            var props = new AudioClientProperties2
            {
                cbSize = (uint)Marshal.SizeOf<AudioClientProperties2>(),
                bIsOffload = 0,
                eCategory = 0,                      // AudioCategory_Other
                Options = 1,                        // AUDCLNT_STREAMOPTIONS_RAW
            };
            Marshal.ThrowExceptionForHR(client2.SetClientProperties(ref props));
            return true;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException)
        {
            Log.Info($"audio: raw mode not available: {e.Message}");
            return false;
        }
    }

    private static bool Supported(MMDevice device)
    {
        var store = device.Properties;
        return store.Contains(RawSupported) && store[RawSupported].Value is true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioClientProperties2
    {
        public uint cbSize;
        public int bIsOffload;
        public int eCategory;
        public int Options;
    }

    /// <summary>IAudioClient2: IAudioClient's methods first (only their slots matter here), then the new ones.</summary>
    [ComImport, Guid("726778CD-F60A-4eda-82DE-E47610CD78AA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient2
    {
        void Initialize(); void GetBufferSize(); void GetStreamLatency(); void GetCurrentPadding(); void IsFormatSupported();
        void GetMixFormat(); void GetDevicePeriod(); void Start(); void Stop(); void Reset(); void SetEventHandle(); void GetService();
        [PreserveSig] int IsOffloadCapable(int category, out int offloadCapable);
        [PreserveSig] int SetClientProperties(ref AudioClientProperties2 properties);
    }
}
