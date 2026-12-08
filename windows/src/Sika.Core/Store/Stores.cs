using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sika.Core.Recognition;
using Sika.Core.Support;

namespace Sika.Core.Store;

/// <summary>Where Sika keeps its data. Defaults to %APPDATA%\Sika; tests pass a temp dir.</summary>
public sealed class AppPaths(string? root = null)
{
    public string Root { get; } = root ?? DefaultRoot();

    public static string DefaultRoot() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Sika");

    public string LyricsCache => Path.Combine(Root, "lyrics-cache");
    public string TrackPrefs => Path.Combine(Root, "track-prefs.json");
    public string History => Path.Combine(Root, "history.json");
    public string Settings => Path.Combine(Root, "settings.json");
    /// <summary>Drop your own .lrc files here ("Artist - Title.lrc" or "Title.lrc"); they win over online lyrics.</summary>
    public string LocalLyrics => Path.Combine(Root, "Lyrics");
    /// <summary>Access token Pear Desktop gave Sika.</summary>
    public string PearDesktopToken => Path.Combine(Root, "pear-desktop-token");
}

public static class JsonFile
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static T? Load<T>(string path)
    {
        try
        {
            if (!File.Exists(path)) return default;
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path, Encoding.UTF8), Options);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Info($"store: failed to read {Path.GetFileName(path)}: {e.Message}");
            return default;
        }
    }

    /// <summary>Atomic write (temp file + rename).</summary>
    public static void Save<T>(T value, string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options), Encoding.UTF8);
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Info($"store: failed to write {Path.GetFileName(path)}: {e.Message}");
        }
    }
}

// MARK: - Per-song preferences

public sealed record TrackPrefs
{
    /// <summary>Added to the song position when picking the lyric line. Positive = lyrics show earlier.</summary>
    public double LyricsOffset { get; set; }
    /// <summary>User says this song has no lyrics.</summary>
    public bool Instrumental { get; set; }

    [JsonIgnore] public bool IsDefault => LyricsOffset == 0 && !Instrumental;
}

public sealed class TrackPrefsStore
{
    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, TrackPrefs> _prefs;

    public TrackPrefsStore(AppPaths paths)
    {
        _path = paths.TrackPrefs;
        _prefs = JsonFile.Load<Dictionary<string, TrackPrefs>>(_path) ?? new();
    }

    public TrackPrefs this[string trackId]
    {
        get { lock (_lock) return _prefs.TryGetValue(trackId, out var p) ? p with { } : new TrackPrefs(); }
    }

    /// <summary>The same song under any id: a Shazam match, another YouTube video, another upload.
    /// "song:&lt;primary artist&gt;|&lt;title without (feat.) / - Remastered&gt;", normalised.</summary>
    public static string SongKey(RecognizedTrack track) =>
        "song:" + Lyrics.LrclibProvider.Norm(Lyrics.LrclibProvider.PrimaryArtist(track.Artist)) + "|"
        + Lyrics.LrclibProvider.Norm(Lyrics.LrclibProvider.CleanTitle(track.Title));

    /// <summary>This exact track's prefs, else what was last set for the same song under another id.</summary>
    public TrackPrefs PrefsFor(RecognizedTrack track)
    {
        lock (_lock)
        {
            if (_prefs.TryGetValue(track.Id, out var own)) return own with { };
            if (_prefs.TryGetValue(SongKey(track), out var song)) return song with { };
            return new TrackPrefs();
        }
    }

    /// <summary>Changes the prefs shown for <paramref name="track"/> (see PrefsFor) and saves them under its id and its song key.</summary>
    public void Update(RecognizedTrack track, Action<TrackPrefs> change)
    {
        var key = SongKey(track);
        Dictionary<string, TrackPrefs> snapshot;
        lock (_lock)
        {
            var p = _prefs.TryGetValue(track.Id, out var own) ? own with { }
                : _prefs.TryGetValue(key, out var song) ? song with { } : new TrackPrefs();
            change(p);
            if (p.IsDefault) { _prefs.Remove(track.Id); _prefs.Remove(key); }   // don't store defaults
            else { _prefs[track.Id] = p; _prefs[key] = p with { }; }
            snapshot = new Dictionary<string, TrackPrefs>(_prefs);
        }
        JsonFile.Save(snapshot, _path);
    }

    public void Update(string trackId, Action<TrackPrefs> change)
    {
        Dictionary<string, TrackPrefs> snapshot;
        lock (_lock)
        {
            var p = _prefs.TryGetValue(trackId, out var existing) ? existing with { } : new TrackPrefs();
            change(p);
            if (p.IsDefault) _prefs.Remove(trackId); else _prefs[trackId] = p;   // don't store defaults
            snapshot = new Dictionary<string, TrackPrefs>(_prefs);
        }
        JsonFile.Save(snapshot, _path);
    }
}

// MARK: - History

public sealed record HistoryEntry(RecognizedTrack Track, DateTime Date);

public sealed class HistoryStore
{
    public const int Limit = 200;
    private readonly string _path;
    private readonly object _lock = new();
    private readonly List<HistoryEntry> _entries;

    public HistoryStore(AppPaths paths)
    {
        _path = paths.History;
        _entries = JsonFile.Load<List<HistoryEntry>>(_path) ?? [];
    }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<HistoryEntry> All { get { lock (_lock) return _entries.ToList(); } }

    public void Record(RecognizedTrack track) => Record(track, DateTime.UtcNow);

    public void Record(RecognizedTrack track, DateTime date)
    {
        List<HistoryEntry>? snapshot = null;
        lock (_lock)
        {
            if (_entries.Count > 0 && _entries[0].Track.Id == track.Id) return;   // same song again (e.g. after a pause)
            _entries.Insert(0, new HistoryEntry(track, date));
            if (_entries.Count > Limit) _entries.RemoveRange(Limit, _entries.Count - Limit);
            snapshot = _entries.ToList();
        }
        JsonFile.Save(snapshot, _path);
    }
}

// MARK: - Lyrics cache

public sealed class LyricsCache(AppPaths paths)
{
    /// <summary>Lyrics = null: the provider found nothing (re-checked after MissRetry).</summary>
    public sealed record Entry(Lyrics.Lyrics? Lyrics, DateTime FetchedAt);

    public static readonly TimeSpan MissRetry = TimeSpan.FromDays(3);
    private readonly string _dir = paths.LyricsCache;

    private string PathFor(string trackId)
    {
        var safe = new StringBuilder();
        foreach (var r in trackId.EnumerateRunes())
            safe.Append(Rune.IsLetterOrDigit(r) || r.Value == '-' ? r.ToString() : "_");
        return Path.Combine(_dir, safe + ".json");
    }

    /// <summary>An entry whose Lyrics may be null = cached "not found"; null = not cached (or the miss expired).</summary>
    public Entry? Get(string trackId, DateTime now)
    {
        var e = JsonFile.Load<Entry>(PathFor(trackId));
        if (e is null) return null;
        if (e.Lyrics is null && now - e.FetchedAt > MissRetry) return null;
        return e;
    }

    public void Put(string trackId, Lyrics.Lyrics? lyrics, DateTime now) => JsonFile.Save(new Entry(lyrics, now), PathFor(trackId));

    public void Remove(string trackId)
    {
        try { File.Delete(PathFor(trackId)); } catch (IOException) { }
    }

    // The lyrics the user picked for a song ("Find Another Version"). Kept per song (any id), never expire.

    public void PutChoice(Lyrics.Lyrics lyrics, RecognizedTrack track, DateTime now) => Put(TrackPrefsStore.SongKey(track), lyrics, now);

    public Lyrics.Lyrics? Choice(RecognizedTrack track) => Get(TrackPrefsStore.SongKey(track), DateTime.UtcNow)?.Lyrics;

    public void RemoveChoice(RecognizedTrack track) => Remove(TrackPrefsStore.SongKey(track));
}
