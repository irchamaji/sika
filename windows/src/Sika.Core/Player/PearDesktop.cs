using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Sika.Core.Support;

namespace Sika.Core.Player;

// Pear Desktop (https://github.com/pear-devs/pear-desktop), the YouTube Music desktop app, has an "API Server" plugin:
// REST + a WebSocket on port 26538 that pushes the song and its position. Sika asks for a token once (Pear Desktop
// shows an Allow/Deny dialog), then follows the WebSocket. Port of PearDesktop.swift.

/// <summary>One WebSocket message from Pear Desktop's API server (<c>/api/v1/ws</c>).</summary>
public abstract record PearEvent
{
    /// <summary>Sent on connect (and sometimes on a song change): the current state. Its position is the video
    /// element's time, like <see cref="State"/>'s: not trusted.</summary>
    public sealed record Info(PearSong? Song, bool IsPlaying, double Position) : PearEvent;
    /// <summary>A new song started (position 0).</summary>
    public sealed record VideoChanged(PearSong Song) : PearEvent;
    /// <summary>Play or pause, with the position rounded down to the second. That position is the YouTube Music video
    /// element's time, which can run on past earlier songs: not trusted.</summary>
    public sealed record State(bool IsPlaying, double Position) : PearEvent;
    /// <summary>Whole seconds while playing (the progress bar: song time). Fractional after a seek (the video
    /// element's time again: not trusted).</summary>
    public sealed record PositionChanged(double Position) : PearEvent;

    public static PearEvent? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type)
                || type.ValueKind != JsonValueKind.String) return null;
            // Like Swift's Decodable: a field of the wrong type (or a song without its required fields) fails the message.
            var song = OptionalSong(root);
            var isPlaying = OptionalBool(root, "isPlaying");
            var position = OptionalDouble(root, "position");
            return type.GetString() switch
            {
                "PLAYER_INFO" => new Info(song, isPlaying ?? false, position ?? 0),
                "VIDEO_CHANGED" => song is null ? null : new VideoChanged(song),
                "PLAYER_STATE_CHANGED" => isPlaying is { } p ? new State(p, position ?? 0) : null,
                "POSITION_CHANGED" => position is { } pos ? new PositionChanged(pos) : null,
                _ => null,                                  // volume, repeat, shuffle
            };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static PearSong? OptionalSong(JsonElement root)
    {
        if (!root.TryGetProperty("song", out var s) || s.ValueKind == JsonValueKind.Null) return null;
        if (s.ValueKind != JsonValueKind.Object) throw new FormatException("song");
        return new PearSong(RequiredString(s, "title"), RequiredString(s, "artist"), OptionalString(s, "album"),
                            OptionalDouble(s, "songDuration"), RequiredString(s, "videoId"), OptionalString(s, "imageSrc"),
                            OptionalBool(s, "isPaused"));
    }

    private static string RequiredString(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : throw new FormatException(name);

    private static string? OptionalString(JsonElement o, string name) =>
        !o.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null ? null : v.GetString();   // throws on non-string

    private static double? OptionalDouble(JsonElement o, string name) =>
        !o.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null ? null : v.GetDouble();

    private static bool? OptionalBool(JsonElement o, string name) =>
        !o.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null ? null : v.GetBoolean();
}

/// <summary>Pear Desktop's <c>SongInfo</c> (only the fields Sika uses).</summary>
public sealed record PearSong(string Title, string Artist, string? Album = null, double? SongDuration = null, string VideoId = "",
                              string? ImageSrc = null, bool? IsPaused = null)
{
    public PlayerSong PlayerSong => new($"yt:{VideoId}", Title, Artist, Album,
                                        SongDuration is > 0 ? SongDuration : null,
                                        Uri.TryCreate(ImageSrc, UriKind.Absolute, out _) ? ImageSrc : null);
}

/// <summary>
/// What Pear Desktop is playing, built from its events.
///
/// Only the whole-second ticks are song time. Seek and play/pause reports carry the YouTube Music video element's
/// <c>currentTime</c>, which can keep counting across songs (measured: 266.6 s into a 195 s song, 135.6 s = the length
/// of the song before). So those only say <em>that</em> something happened; the next tick (within a second) says where.
/// </summary>
public sealed class PearDesktopModel
{
    /// <summary>Playing, but no position for this long → Pear Desktop isn't sending positions (needs a restart).</summary>
    public double StaleAfter { get; set; } = 4;

    public PearSong? Song { get; private set; }
    public TickLock Clock { get; private set; } = new();
    private DateTime? _lastReport;

    public void Apply(PearEvent e, DateTime date)
    {
        switch (e)
        {
            case PearEvent.Info info:
                if (info.Song is not { } s) { Song = null; Clock = new TickLock(); return; }
                if (s.VideoId != Song?.VideoId) Clock.NewSong(info.IsPlaying);
                Song = s;
                // Its position is video-element time too (seen: 822.1 s into a 245 s song after a song change),
                // so it only says playing or paused; the next tick (within a second) says where.
                Clock.SetPlaying(info.IsPlaying, null, date);
                _lastReport = date;
                break;
            case PearEvent.VideoChanged vc:
                Song = vc.Song;
                // Pear Desktop sends "position 0" before the song really starts: wait for the first tick.
                Clock.NewSong(!(vc.Song.IsPaused ?? false));
                _lastReport = date;
                break;
            case PearEvent.State st:
                if (Song is null) return;
                Clock.SetPlaying(st.IsPlaying, null, date);
                _lastReport = date;
                break;
            case PearEvent.PositionChanged pc:
                if (Song is null) return;
                if (pc.Position == Math.Round(pc.Position)) Clock.Report(pc.Position, date);   // a tick; fractional = seek in video time
                _lastReport = date;
                break;
        }
    }

    /// <summary>Playing, yet no position has come for a while.</summary>
    public bool PositionsMissing(DateTime now) =>
        Song is not null && Clock.IsPlaying && _lastReport is { } last && (now - last).TotalSeconds > StaleAfter;

    public PlayerSnapshot Snapshot(PlayerLinkStatus status, DateTime now)
    {
        var s = status == PlayerLinkStatus.Connected && PositionsMissing(now) ? PlayerLinkStatus.NeedsRestart : status;
        return new PlayerSnapshot(s, Song?.PlayerSong, Clock.IsPlaying, Clock.Position(now));
    }
}

/// <summary>Connects to Pear Desktop's API server and keeps a <see cref="PearDesktopModel"/> up to date.</summary>
public sealed class PearDesktopLink : IPlayerLink
{
    public const int DefaultPort = 26538;
    public string Label => "Pear Desktop";

    private static readonly HttpClient SharedClient = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly string _host;
    private readonly int _port;
    private readonly string _clientId;
    private readonly string _tokenFile;
    private readonly HttpClient _client;
    private readonly double _retryDelay;

    private readonly object _lock = new();
    private PearDesktopModel _model = new();
    private PlayerLinkStatus _status = PlayerLinkStatus.Connecting;
    private CancellationTokenSource? _cts;
    private ClientWebSocket? _socket;

    public PearDesktopLink(string tokenFile, string host = "127.0.0.1", int port = DefaultPort, string clientId = "sika",
                           HttpClient? client = null, double retryDelay = 5)
    {
        _host = host; _port = port; _clientId = clientId; _tokenFile = tokenFile;
        _client = client ?? SharedClient; _retryDelay = retryDelay;
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_cts is not null) return;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            Task.Run(() => RunAsync(ct), ct);
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            _cts?.Cancel(); _cts = null;
            _socket?.Abort(); _socket = null;
            _model = new PearDesktopModel();
            _status = PlayerLinkStatus.Connecting;
        }
    }

    public PlayerSnapshot Snapshot(DateTime now)
    {
        lock (_lock) return _model.Snapshot(_status, now);
    }

    // MARK: Connection loop

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var ended = await ConnectOnceAsync(ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;
            lock (_lock) _model = new PearDesktopModel();
            SetStatus(ended);
            if (ended == PlayerLinkStatus.Denied) return;                  // don't ask again until restarted
            if (ended == PlayerLinkStatus.Connecting) continue;            // token was refused: ask for a new one now
            try { await Task.Delay(TimeSpan.FromSeconds(_retryDelay), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>One connection, from token to closed socket. Returns the status to show afterwards.</summary>
    private async Task<PlayerLinkStatus> ConnectOnceAsync(CancellationToken ct)
    {
        try
        {
            var token = LoadToken();
            if (token is not null && !await TokenWorksAsync(token, ct).ConfigureAwait(false))
            {
                Log.Info("player: Pear Desktop no longer accepts Sika's token");
                token = null;
            }
            if (token is null)
            {
                Log.Info("player: asking Pear Desktop for access");
                // An app it already knows gets a token at once; only a slow answer means a dialog is up.
                using var hint = CancellationTokenSource.CreateLinkedTokenSource(ct);
                _ = Task.Delay(1000, hint.Token).ContinueWith(t =>
                {
                    if (!t.IsCanceled) SetStatus(PlayerLinkStatus.WaitingForApproval);
                }, TaskScheduler.Default);
                string? fresh;
                try { fresh = await RequestTokenAsync(ct).ConfigureAwait(false); }
                finally { hint.Cancel(); }
                if (fresh is null)
                {
                    Log.Info("player: Pear Desktop denied access");
                    return PlayerLinkStatus.Denied;
                }
                SaveToken(fresh);
                token = fresh;
            }
            return await ListenAsync(token, ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return PlayerLinkStatus.NotRunning;
        }
    }

    private Uri Url(string path) => new($"http://{_host}:{_port}{path}");

    /// <summary>401 = bad token; anything else from the server means it works.</summary>
    private async Task<bool> TokenWorksAsync(string token, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var req = new HttpRequestMessage(HttpMethod.Get, Url("/api/v1/song"));
        req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
        using var resp = await _client.SendAsync(req, timeout.Token).ConfigureAwait(false);
        return resp.StatusCode != HttpStatusCode.Unauthorized;
    }

    /// <summary>Pear Desktop shows an Allow/Deny dialog and answers when the user clicks. Null = denied.</summary>
    private async Task<string?> RequestTokenAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(600));
        using var req = new HttpRequestMessage(HttpMethod.Post, Url($"/auth/{_clientId}"));
        using var resp = await _client.SendAsync(req, timeout.Token).ConfigureAwait(false);
        switch (resp.StatusCode)
        {
            case HttpStatusCode.OK:
                using (var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false)))
                    return doc.RootElement.GetProperty("accessToken").GetString() ?? throw new FormatException("accessToken");
            case HttpStatusCode.Forbidden:
                return null;
            default:
                throw new HttpRequestException($"Pear Desktop answered {(int)resp.StatusCode}");
        }
    }

    private async Task<PlayerLinkStatus> ListenAsync(string token, CancellationToken ct)
    {
        var ws = new ClientWebSocket();
        lock (_lock) _socket = ws;
        try
        {
            await ws.ConnectAsync(new Uri($"ws://{_host}:{_port}/api/v1/ws?token={Uri.EscapeDataString(token)}"), ct).ConfigureAwait(false);
            var first = true;
            var buffer = new byte[16 * 1024];
            var message = new MemoryStream();
            while (!ct.IsCancellationRequested)
            {
                WebSocketReceiveResult r;
                try
                {
                    r = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    Log.Info("player: Pear Desktop disconnected");
                    return PlayerLinkStatus.NotRunning;
                }
                if (r.MessageType == WebSocketMessageType.Close)
                {
                    if (r.CloseStatus == WebSocketCloseStatus.PolicyViolation)   // 1008 = token refused
                    {
                        Log.Info("player: Pear Desktop refused the token");
                        RemoveToken();
                        return PlayerLinkStatus.Connecting;
                    }
                    Log.Info("player: Pear Desktop disconnected");
                    return PlayerLinkStatus.NotRunning;
                }
                message.Write(buffer, 0, r.Count);
                if (!r.EndOfMessage) continue;
                var text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                message.SetLength(0);
                if (PearEvent.Parse(text) is not { } e) continue;
                var now = DateTime.UtcNow;
                lock (_lock) _model.Apply(e, now);
                if (first)
                {
                    first = false;
                    SetStatus(PlayerLinkStatus.Connected);
                    Log.Info("player: connected to Pear Desktop");
                }
            }
            return PlayerLinkStatus.Connecting;
        }
        finally
        {
            ws.Abort();
            ws.Dispose();
            lock (_lock) if (_socket == ws) _socket = null;
        }
    }

    private void SetStatus(PlayerLinkStatus s) { lock (_lock) _status = s; }

    // MARK: Token (a file in the user's own %APPDATA%\Sika)

    private string? LoadToken()
    {
        try { return File.Exists(_tokenFile) ? File.ReadAllText(_tokenFile, Encoding.UTF8).Trim() is { Length: > 0 } t ? t : null : null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private void SaveToken(string token)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_tokenFile)!);
            var tmp = _tokenFile + ".tmp";
            File.WriteAllText(tmp, token, new UTF8Encoding(false));
            File.Move(tmp, _tokenFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Info($"player: couldn't save the Pear Desktop token: {e.Message}");
        }
    }

    private void RemoveToken()
    {
        try { File.Delete(_tokenFile); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
