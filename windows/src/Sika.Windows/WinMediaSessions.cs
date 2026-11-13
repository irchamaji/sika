using Sika.Core.Playback;
using Sika.Core.Support;
using Windows.Media.Control;

namespace Sika.Windows;

/// <summary>
/// Reads Windows' "now playing" sessions (the media flyout: Spotify, browsers, media players) and keeps the most
/// relevant one as a <see cref="MediaHint"/>. Polled once a second on a background thread; <see cref="Current"/>
/// can be read from any thread.
/// </summary>
public sealed class WinMediaSessions : IDisposable
{
    private readonly Timer _timer;
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private int _busy;
    private bool _warned;
    private volatile MediaHint? _current;

    /// <summary>The session that's playing (the system's current one if several are), else the current paused
    /// one; null when no app has a media session or the API isn't available.</summary>
    public MediaHint? Current => _current;

    public WinMediaSessions(double pollSeconds = 1)
    {
        _timer = new Timer(_ => _ = PollAsync(), null, TimeSpan.Zero, TimeSpan.FromSeconds(pollSeconds));
    }

    /// <summary>Reads the sessions once (also used by the poll timer).</summary>
    public async Task<MediaHint?> PollAsync()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return _current;
        try
        {
            _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var sessions = _manager.GetSessions();
            var current = _manager.GetCurrentSession();
            GlobalSystemMediaTransportControlsSession? pick = null;
            foreach (var s in sessions)
            {
                if (!IsPlaying(s)) continue;
                if (pick is null || s.SourceAppUserModelId == current?.SourceAppUserModelId) pick = s;
            }
            pick ??= current;
            if (pick is null) return _current = null;
            var props = await pick.TryGetMediaPropertiesAsync();
            return _current = new MediaHint(AppName(pick.SourceAppUserModelId), Clean(props?.Title), Clean(props?.Artist), IsPlaying(pick));
        }
        catch (Exception e)
        {
            if (!_warned) { _warned = true; Log.Info($"media: can't read Windows media sessions: {e.Message}"); }
            return _current = null;
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
    }

    private static bool IsPlaying(GlobalSystemMediaTransportControlsSession s)
    {
        try { return s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing; }
        catch { return false; }
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>"Chrome", "chrome.exe" or a packaged app id ("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify") → a short name.</summary>
    internal static string AppName(string? id)
    {
        if (string.IsNullOrEmpty(id)) return "?";
        var bang = id.LastIndexOf('!');
        return bang >= 0 && bang < id.Length - 1 ? id[(bang + 1)..] : id;
    }

    public void Dispose() => _timer.Dispose();
}
