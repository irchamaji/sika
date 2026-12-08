using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Sika.Core.Recognition;

namespace Sika.Core.Lyrics;

/// <summary>LRCLIB (https://lrclib.net): free, open lyrics database. No key needed.</summary>
public sealed partial class LrclibProvider : ILyricsProvider
{
    public sealed record Entry(
        [property: JsonPropertyName("id")] int Id,
        [property: JsonPropertyName("trackName")] string? TrackName,
        [property: JsonPropertyName("artistName")] string? ArtistName,
        [property: JsonPropertyName("albumName")] string? AlbumName,
        [property: JsonPropertyName("duration")] double? Duration,
        [property: JsonPropertyName("instrumental")] bool? Instrumental,
        [property: JsonPropertyName("plainLyrics")] string? PlainLyrics,
        [property: JsonPropertyName("syncedLyrics")] string? SyncedLyrics);

    private static readonly HttpClient SharedClient = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly HttpClient _client;
    private readonly string _userAgent;

    public LrclibProvider(HttpClient? client = null, string? userAgent = null)
    {
        _client = client ?? SharedClient;
        _userAgent = userAgent ?? $"sika-windows/{typeof(LrclibProvider).Assembly.GetName().Version?.ToString(3) ?? "0"}";
    }

    public async Task<Lyrics?> LyricsForAsync(RecognizedTrack track, CancellationToken ct = default)
    {
        string title = CleanTitle(track.Title), artist = PrimaryArtist(track.Artist);
        var entries = await SearchAsync([("track_name", title), ("artist_name", artist)], ct).ConfigureAwait(false);
        if (entries.Count == 0) entries = await SearchAsync([("q", $"{title} {artist}")], ct).ConfigureAwait(false);
        var best = Best(entries, track.Title, track.Artist, track.Duration);
        return best is null ? null : FromEntry(best);
    }

    /// <summary>All candidates for a song, best first (for "choose other lyrics").
    /// <paramref name="query"/> overrides title/artist with free text (e.g. a corrected title).</summary>
    public async Task<List<Entry>> CandidatesAsync(RecognizedTrack track, string? query = null, CancellationToken ct = default)
    {
        string title = CleanTitle(track.Title), artist = PrimaryArtist(track.Artist);
        List<Entry> entries;
        var q = query?.Trim();
        if (!string.IsNullOrEmpty(q))
        {
            entries = await SearchAsync([("q", q)], ct).ConfigureAwait(false);
        }
        else
        {
            entries = await SearchAsync([("track_name", title), ("artist_name", artist)], ct).ConfigureAwait(false);
            if (entries.Count == 0) entries = await SearchAsync([("q", $"{title} {artist}")], ct).ConfigureAwait(false);
        }
        return Ranked(entries, track.Title, track.Artist, track.Duration);
    }

    /// <summary>One entry by id (GET /api/get/{id}).</summary>
    public async Task<Lyrics?> LyricsByIdAsync(int id, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://lrclib.net/api/get/{id}");
        req.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        using var resp = await _client.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode != HttpStatusCode.OK) return null;
        var e = await JsonSerializer.DeserializeAsync<Entry>(await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct).ConfigureAwait(false);
        return e is null ? null : FromEntry(e);
    }

    public static Lyrics FromEntry(Entry e) => new(
        source: $"LRCLIB #{e.Id} ({e.ArtistName ?? "?"} — {e.TrackName ?? "?"})",
        lines: e.SyncedLyrics is { } s ? LrcParser.Parse(s) : [],
        plain: e.PlainLyrics,
        instrumental: e.Instrumental ?? false,
        duration: e.Duration);

    private async Task<List<Entry>> SearchAsync((string Name, string Value)[] items, CancellationToken ct)
    {
        var qs = string.Join("&", items.Select(i => $"{Uri.EscapeDataString(i.Name)}={Uri.EscapeDataString(i.Value)}"));
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://lrclib.net/api/search?{qs}");
        req.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        using var resp = await _client.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync<List<Entry>>(stream, cancellationToken: ct).ConfigureAwait(false) ?? [];
    }

    // MARK: Ranking (pure, unit-tested)

    /// <summary>Best first; ties keep the API order.</summary>
    internal static List<Entry> Ranked(IReadOnlyList<Entry> entries, string title, string artist, double? duration = null) =>
        entries.Select((e, i) => (e, i, s: Score(e, title, artist, duration)))
            .OrderByDescending(x => x.s).ThenBy(x => x.i).Select(x => x.e).ToList();

    internal static Entry? Best(IReadOnlyList<Entry> entries, string title, string artist, double? duration = null) =>
        entries.Count == 0 ? null : Ranked(entries, title, artist, duration)[0];

    /// <summary><paramref name="duration"/> = length of the song being played, when known (Pear Desktop knows it,
    /// Shazam doesn't). LRCLIB often has several versions of a song (radio edit, album, live) timed differently: the
    /// one whose length matches is timed for this recording. Over 15 s off means another version, and plain lyrics of
    /// the right one beat synced lyrics of the wrong one.</summary>
    internal static double Score(Entry e, string title, string artist, double? duration = null)
    {
        var s = 0.0;
        if (!string.IsNullOrEmpty(e.SyncedLyrics)) s += 10;
        if (Norm(e.TrackName ?? "") == Norm(CleanTitle(title))) s += 5;
        if (Norm(e.ArtistName ?? "").Contains(Norm(PrimaryArtist(artist)), StringComparison.Ordinal)) s += 3;
        if (duration is { } want && e.Duration is { } have && have >= Lyrics.MinTrustedDuration)
        {
            var diff = Math.Abs(have - want);
            s += diff <= 2 ? 4 : diff <= 5 ? 2 : diff <= 15 ? 0 : -12;
            s -= Math.Min(diff, 15) / 100;                     // closer wins a tie
        }
        return s;
    }

    /// <summary>Lowercased, accents removed, letters and digits only.</summary>
    public static string Norm(string s)
    {
        var decomposed = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var r in decomposed.EnumerateRunes())
        {
            var cat = Rune.GetUnicodeCategory(r);
            if (cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark) continue;
            if (Rune.IsLetterOrDigit(r)) sb.Append(r.ToString());
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    [GeneratedRegex(@"\s*[\(\[].*?[\)\]]")]
    private static partial Regex Bracketed();

    /// <summary>"Song (feat. X) [Remastered]" → "Song"</summary>
    public static string CleanTitle(string t) => Bracketed().Replace(t, "").Trim(' ', '\t');

    /// <summary>"A &amp; B feat. C" → "A"</summary>
    public static string PrimaryArtist(string a)
    {
        var r = a;
        foreach (var sep in new[] { " feat. ", " ft. ", " & ", ", ", " x ", " X " })
        {
            var i = r.IndexOf(sep, StringComparison.Ordinal);
            if (i >= 0) r = r[..i];
        }
        return r.Trim(' ', '\t');
    }
}

/// <summary>Tries providers in order; the first non-null result wins. Errors from one provider don't stop the chain.</summary>
public sealed class ChainLyricsProvider(IReadOnlyList<ILyricsProvider> providers) : ILyricsProvider
{
    public IReadOnlyList<ILyricsProvider> Providers { get; } = providers;

    public async Task<Lyrics?> LyricsForAsync(RecognizedTrack track, CancellationToken ct = default)
    {
        Exception? last = null;
        foreach (var p in Providers)
        {
            try
            {
                if (await p.LyricsForAsync(track, ct).ConfigureAwait(false) is { } l) return l;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                last = e;
            }
        }
        if (last is not null) throw last;
        return null;
    }
}

/// <summary>Caches another provider's answers per track (including "not found"). Errors are not cached.</summary>
public sealed class CachedLyricsProvider(ILyricsProvider upstream, Store.LyricsCache cache) : ILyricsProvider
{
    public async Task<Lyrics?> LyricsForAsync(RecognizedTrack track, CancellationToken ct = default)
    {
        if (cache.Choice(track) is { } chosen) return chosen;                 // the user's pick wins, under any id
        if (cache.Get(track.Id, DateTime.UtcNow) is { } cached) return cached.Lyrics;
        var fresh = await upstream.LyricsForAsync(track, ct).ConfigureAwait(false);
        cache.Put(track.Id, fresh, DateTime.UtcNow);
        return fresh;
    }
}

/// <summary>Your own .lrc files. A file matches when its name (without extension) equals
/// "Artist - Title" or "Title" (case, accents and punctuation ignored).</summary>
public sealed class LocalLyricsProvider(string directory) : ILyricsProvider
{
    public string Directory { get; } = directory;

    public async Task<Lyrics?> LyricsForAsync(RecognizedTrack track, CancellationToken ct = default)
    {
        if (FileFor(track) is not { } path) return null;
        string text;
        try { text = await File.ReadAllTextAsync(path, Encoding.UTF8, ct).ConfigureAwait(false); }
        catch (IOException) { return null; }
        var lines = LrcParser.Parse(text);
        return new Lyrics($"Local: {Path.GetFileName(path)}", lines, lines.Count == 0 ? text : null);
    }

    internal string? FileFor(RecognizedTrack track)
    {
        if (!System.IO.Directory.Exists(Directory)) return null;
        var files = System.IO.Directory.GetFiles(Directory);
        var title = LrclibProvider.Norm(LrclibProvider.CleanTitle(track.Title));
        string[] wanted =
        [
            LrclibProvider.Norm(track.Artist) + title,
            LrclibProvider.Norm(LrclibProvider.PrimaryArtist(track.Artist)) + title,
            LrclibProvider.Norm(track.Title),
            title,
        ];
        var candidates = files.Where(f => Path.GetExtension(f).ToLowerInvariant() is ".lrc" or ".txt").OrderBy(f => f, StringComparer.Ordinal).ToList();
        foreach (var w in wanted)
        {
            var hit = candidates.FirstOrDefault(f => LrclibProvider.Norm(Path.GetFileNameWithoutExtension(f)) == w);
            if (hit is not null) return hit;
        }
        return null;
    }
}
