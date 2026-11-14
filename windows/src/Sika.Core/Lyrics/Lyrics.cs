using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Sika.Core.Recognition;

namespace Sika.Core.Lyrics;

public sealed record LyricLine(double Time, string Text, string? Pronunciation = null);

public sealed record Lyrics
{
    /// <summary>Human-readable source, e.g. "LRCLIB #4147944".</summary>
    public string Source { get; init; }
    /// <summary>Synced lines, sorted by time. Empty when only plain lyrics exist.</summary>
    public IReadOnlyList<LyricLine> Lines { get; init; }
    public string? Plain { get; init; }
    public bool Instrumental { get; init; }
    /// <summary>Song length these lyrics were timed for, when the source knows it (LRCLIB does).</summary>
    public double? Duration { get; init; }

    [JsonConstructor]
    public Lyrics(string source, IReadOnlyList<LyricLine> lines, string? plain, bool instrumental = false, double? duration = null)
    {
        Source = source; Lines = lines; Plain = plain; Instrumental = instrumental; Duration = duration;
    }

    [JsonIgnore] public bool IsSynced => Lines.Count > 0;

    /// <summary><see cref="Duration"/> when it can be right: LRCLIB entries sometimes carry a bogus length (3 s, 4 s)
    /// that would make the song "end" at once and loop recognitions. Not shorter than the last timed line, and at least 30 s.</summary>
    [JsonIgnore]
    public double? TrustedDuration =>
        Duration is { } d && d >= MinTrustedDuration && (Lines.Count == 0 || d >= Lines[^1].Time) ? d : null;

    public const double MinTrustedDuration = 30;

    /// <summary>Index of the line being sung at time <paramref name="t"/> (null before the first line).</summary>
    public int? LineIndex(double t)
    {
        if (Lines.Count == 0 || t < Lines[0].Time) return null;
        int lo = 0, hi = Lines.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (Lines[mid].Time <= t) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    // Records compare lists by reference; compare lines by value instead.
    public bool Equals(Lyrics? o) =>
        o is not null && Source == o.Source && Plain == o.Plain && Instrumental == o.Instrumental
        && Duration == o.Duration && Lines.SequenceEqual(o.Lines);

    public override int GetHashCode() => HashCode.Combine(Source, Lines.Count, Plain, Instrumental, Duration);
}

public static partial class LrcParser
{
    [GeneratedRegex(@"\[(\d+):(\d+(?:\.\d+)?)\]")]
    private static partial Regex TimeTag();

    /// <summary>Parses <c>[mm:ss.xx]text</c>. Several time tags on one line are allowed;
    /// metadata tags like <c>[ar:Artist]</c> and untimed lines are skipped.</summary>
    public static List<LyricLine> Parse(string lrc)
    {
        var out_ = new List<(LyricLine Line, int Order)>();
        foreach (var line in lrc.Split(['\n', '\r', '\u2028', '\u2029', '\u0085', '\v', '\f'], StringSplitOptions.RemoveEmptyEntries))
        {
            // Tags must be at the start of the line, back to back.
            var cursor = 0;
            var leading = new List<Match>();
            foreach (Match m in TimeTag().Matches(line))
            {
                if (m.Index != cursor) continue;
                leading.Add(m);
                cursor = m.Index + m.Length;
            }
            if (leading.Count == 0) continue;
            var text = line[cursor..].Trim(' ', '\t');
            foreach (var m in leading)
            {
                var mm = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                var ss = double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                out_.Add((new LyricLine(mm * 60 + ss, text), out_.Count));
            }
        }
        // Stable sort keeps the original order for equal timestamps.
        return out_.OrderBy(x => x.Line.Time).ThenBy(x => x.Order).Select(x => x.Line).ToList();
    }
}

/// <summary>Finds lyrics for a recognised track.</summary>
public interface ILyricsProvider
{
    Task<Lyrics?> LyricsForAsync(RecognizedTrack track, CancellationToken ct = default);
}

/// <summary>Timing helpers for the offset editor and click-to-sync. Pure.</summary>
public static class LyricsTiming
{
    /// <summary>Offsets are kept to 0.05 s steps (finer is below what anyone can see).</summary>
    public static double Rounded(double seconds) =>
        Math.Round(Math.Round(seconds * 20, MidpointRounding.AwayFromZero) / 20 * 100, MidpointRounding.AwayFromZero) / 100;

    /// <summary>Offset that makes a line starting at <paramref name="lineTime"/> the current line when the song is at
    /// <paramref name="position"/>. A small lead (0.1 s) makes the clicked line show immediately.</summary>
    public static double OffsetToShow(double lineTime, double position) => Rounded(lineTime - position + 0.1);

    /// <summary>"1:23" style.</summary>
    public static string Clock(double seconds)
    {
        var s = Math.Max(0, (int)Math.Floor(seconds));
        return $"{s / 60}:{s % 60:00}";
    }
}
