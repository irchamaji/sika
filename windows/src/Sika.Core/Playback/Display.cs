using Sika.Core.Audio;
using Sika.Core.Lyrics;
using Sika.Core.Recognition;

namespace Sika.Core.Playback;

/// <summary>Song position estimated from recognition offsets. It runs in real time and freezes during silence.</summary>
public struct PlaybackClock
{
    private double _base;
    private DateTime _baseDate;
    public bool Running { get; private set; }

    public readonly double Position(DateTime now) => Running ? _base + (now - _baseDate).TotalSeconds : _base;
    public readonly double Position() => Position(DateTime.UtcNow);

    /// <summary>Position <paramref name="pos"/> was true at <paramref name="date"/>; keep running from there.</summary>
    public void Set(double pos, DateTime date) { _base = pos; _baseDate = date; Running = true; }

    /// <summary>Freeze at the position reached at <paramref name="date"/>.</summary>
    public void Pause(DateTime date)
    {
        if (!Running) return;
        _base = Position(date);
        Running = false;
    }

    public void Resume(DateTime date)
    {
        if (Running) return;
        _baseDate = date;
        Running = true;
    }
}

public enum PlaybackStatus
{
    Idle,        // engine not started
    Searching,   // audio present, no song identified yet
    Tracking,    // song identified, clock running
    Uncertain,   // song identified earlier, but recent matches failed
    Paused,      // silence
}

/// <summary>What Sika currently believes is playing.</summary>
public sealed record NowPlaying
{
    public PlaybackStatus Status { get; init; } = PlaybackStatus.Idle;
    public RecognizedTrack? Track { get; init; }
    public Lyrics.Lyrics? Lyrics { get; init; }
    public int? LineIndex { get; init; }
    /// <summary>Seconds added to the song position when picking the line (per song, saved). Positive = earlier.</summary>
    public double LyricsOffset { get; init; }
    /// <summary>The user marked this song instrumental, or the lyrics source says so.</summary>
    public bool IsInstrumental { get; init; }
    /// <summary>Song position when this snapshot was taken.</summary>
    public double Position { get; init; }
    /// <summary>Last captured audio level (dBFS). Not part of change notifications.</summary>
    public double LevelDb { get; init; } = -120;
    /// <summary>Capture isn't working (no output device, or capture failed).</summary>
    public bool AudioLooksBlocked { get; init; }
    /// <summary>Where the audio comes from right now (decides the "can't hear" wording).</summary>
    public AudioInput Input { get; init; } = AudioInput.SystemAudio;
    /// <summary>Sika is working out <em>which</em> song this is: nothing identified yet, a possible new song is being
    /// confirmed, or the user asked to re-identify. Routine re-checks of a known song don't count. Drives the tray animation.</summary>
    public bool IsIdentifying { get; init; }
    /// <summary>Connection to the music app Sika can follow (null = not using one).</summary>
    public global::Sika.Core.Player.PlayerLinkStatus? Player { get; init; }
    /// <summary>The song and position come from that app right now, not from Shazam.</summary>
    public bool FollowingPlayer { get; init; }

    public LyricLine? CurrentLine => LineIndex is { } i && Lyrics is { } l && i < l.Lines.Count ? l.Lines[i] : null;

    public LyricLine? NextLine
    {
        get
        {
            if (Lyrics is not { IsSynced: true } l) return null;
            var next = (LineIndex ?? -1) + 1;
            return next < l.Lines.Count ? l.Lines[next] : null;
        }
    }

    /// <summary>Equality ignoring fast-changing fields; used to decide when to notify.</summary>
    public bool SameDisplay(NowPlaying o) =>
        Status == o.Status && Track == o.Track && Equals(Lyrics, o.Lyrics) && LineIndex == o.LineIndex
        && LyricsOffset == o.LyricsOffset && IsInstrumental == o.IsInstrumental
        && AudioLooksBlocked == o.AudioLooksBlocked && IsIdentifying == o.IsIdentifying && Input == o.Input
        && Player == o.Player && FollowingPlayer == o.FollowingPlayer;
}

/// <summary>
/// The one-line text for the tray tooltip (the Mac app's menu bar). Pure (unit-tested).
/// A lyric being sung always wins over the title; "♪ Title — Artist" before the first lyric;
/// identified during an instrumental break → the title for up to TitleSeconds, then "♪";
/// instrumental songs keep the title; nothing while searching, paused, or idle.
/// </summary>
public static class MenuBarText
{
    public const double TitleSeconds = 5;

    public static string Text(NowPlaying np, DateTime? songShownAt, DateTime now, int maxChars = 48, bool pronunciation = false)
    {
        if (np.Track is not { } track || (np.Status != PlaybackStatus.Tracking && np.Status != PlaybackStatus.Uncertain)) return "";
        var hint = np.Lyrics?.RomanizationHint() ?? Romanizer.Hint.None;
        string Say(string s) => pronunciation ? Romanizer.Romanize(s, hint) ?? s : s;
        var title = $"♪ {Say(track.Title)} — {Say(track.Artist)}";
        var inTitleWindow = songShownAt is { } shown && (now - shown).TotalSeconds < TitleSeconds;

        string text;
        if (np.IsInstrumental) text = title;
        else if (np.CurrentLine is { Text.Length: > 0 } line) text = pronunciation ? line.Pronunciation ?? line.Text : line.Text;
        else if (np.CurrentLine is not null) text = inTitleWindow ? title : "♪";    // instrumental break
        else text = title;                                                           // before the first lyric
        return Truncate(text, maxChars);
    }

    /// <summary>Counts user-perceived characters, like Swift's String.count.</summary>
    internal static string Truncate(string s, int maxChars)
    {
        var info = new System.Globalization.StringInfo(s);
        return info.LengthInTextElements > maxChars ? info.SubstringByTextElements(0, maxChars - 1) + "…" : s;
    }
}

/// <summary>One line in the scrolling lyrics view. Id is the line's index in the song, so the same line keeps its
/// identity while its role changes (next → current → previous) and can be animated between slots.</summary>
public sealed record PanelLine(int Id, string Text, string? Pronunciation, PanelLine.LineRole Role)
{
    public enum LineRole { Previous, Current, Next }
}

/// <summary>What the floating lyrics panel shows. Pure (unit-tested); the app only draws it.</summary>
public sealed record PanelContent
{
    public enum ContentStyle
    {
        Lyric,    // a lyric line (primary = line, secondary = pronunciation)
        Title,    // song title (primary = title, secondary = artist)
        Status,   // e.g. "Identifying song…" or the can't-hear hint
    }

    public ContentStyle Style { get; init; }
    public string Primary { get; init; } = "";
    /// <summary>Pronunciation for a lyric, artist for a title, detail for a status.</summary>
    public string? Secondary { get; init; }
    /// <summary>Upcoming line, shown dimmed.</summary>
    public string? Next { get; init; }
    /// <summary>Panel should look inactive (paused / unsure).</summary>
    public bool Dimmed { get; init; }
    /// <summary>The status has an action ("Open sound settings" for the can't-hear hint).</summary>
    public bool NeedsAction { get; init; }
    /// <summary>Lyric style: previous / current / next lines with stable ids, for the scrolling animation.</summary>
    public IReadOnlyList<PanelLine> Lines { get; init; } = [];
    /// <summary>Song these lines belong to.</summary>
    public string? TrackId { get; init; }

    /// <summary>Identity of the view: lyric lines of one song share a key (lines scroll inside it);
    /// titles and statuses change key with their text (they cross-fade).</summary>
    public string AnimationKey => Style == ContentStyle.Lyric ? $"lyric|{TrackId ?? ""}" : $"{Style}|{Primary}";

    public bool Equals(PanelContent? o) =>
        o is not null && Style == o.Style && Primary == o.Primary && Secondary == o.Secondary && Next == o.Next
        && Dimmed == o.Dimmed && NeedsAction == o.NeedsAction && TrackId == o.TrackId && Lines.SequenceEqual(o.Lines);

    public override int GetHashCode() => HashCode.Combine(Style, Primary, Secondary, Next, Dimmed, TrackId, Lines.Count);

    public sealed class Options
    {
        public bool ShowNextLine { get; set; } = true;
        public bool ShowPronunciation { get; set; } = true;
    }

    public const string CantHearTitle = "Sika can’t hear your PC";
    public const string CantHearDetail = "Open sound settings";
    public const string CantHearMicTitle = "Sika can’t hear the microphone";
    public const string CantHearMicDetail = "Open microphone settings";

    /// <summary>null = hide the panel content.</summary>
    public static PanelContent? Make(NowPlaying np, Options? options = null, DateTime? songShownAt = null, DateTime? now = null)
    {
        options ??= new Options();
        var t = now ?? DateTime.UtcNow;
        if (np.AudioLooksBlocked)
            return np.Input == AudioInput.Microphone
                ? new PanelContent { Style = ContentStyle.Status, Primary = CantHearMicTitle, Secondary = CantHearMicDetail, NeedsAction = true }
                : new PanelContent { Style = ContentStyle.Status, Primary = CantHearTitle, Secondary = CantHearDetail, NeedsAction = true };
        switch (np.Status)
        {
            case PlaybackStatus.Idle:
                return null;
            case PlaybackStatus.Searching:
                return np.IsIdentifying ? new PanelContent { Style = ContentStyle.Status, Primary = "Identifying song…" } : null;
        }
        if (np.Track is not { } track) return null;
        var dimmed = np.Status != PlaybackStatus.Tracking;
        var hint = np.Lyrics?.RomanizationHint() ?? Romanizer.Hint.None;
        string? Say(string s) => options.ShowPronunciation ? Romanizer.Romanize(s, hint) : null;

        var secondary = string.Join(" · ", new[] { Say(track.Title), track.Artist }.Where(x => x is not null));
        var titleCard = new PanelContent { Style = ContentStyle.Title, Primary = track.Title, Secondary = secondary, Dimmed = dimmed };
        if (np.IsInstrumental) return titleCard;

        var inTitleWindow = songShownAt is { } shown && (t - shown).TotalSeconds < MenuBarText.TitleSeconds;
        var upcoming = options.ShowNextLine ? NextLyric(np.LineIndex, np.Lyrics) : null;

        if (np.LineIndex is { } index && np.CurrentLine is { } line && (line.Text.Length > 0 || !inTitleWindow))
        {
            return new PanelContent
            {
                Style = ContentStyle.Lyric,
                Primary = line.Text.Length == 0 ? "♪" : line.Text,
                Secondary = options.ShowPronunciation ? line.Pronunciation : null,
                Next = upcoming,
                Dimmed = dimmed,
                TrackId = track.Id,
                Lines = ScrollLines(index, np.Lyrics!, options),
            };
        }
        // intro / loading / no synced lyrics
        return np.Lyrics is null || np.Lyrics.IsSynced ? titleCard with { Next = upcoming } : titleCard;
    }

    /// <summary>previous (the line that just finished, so it can slide away), current, and next (with words).</summary>
    internal static List<PanelLine> ScrollLines(int index, Lyrics.Lyrics lyrics, Options options)
    {
        PanelLine Make(int i, PanelLine.LineRole role)
        {
            var l = lyrics.Lines[i];
            return new PanelLine(i, l.Text.Length == 0 ? "♪" : l.Text, options.ShowPronunciation ? l.Pronunciation : null, role);
        }
        var out_ = new List<PanelLine>();
        if (index > 0) out_.Add(Make(index - 1, PanelLine.LineRole.Previous));
        out_.Add(Make(index, PanelLine.LineRole.Current));
        if (options.ShowNextLine && NextLyricIndex(index, lyrics) is { } n) out_.Add(Make(n, PanelLine.LineRole.Next));
        return out_;
    }

    internal static int? NextLyricIndex(int? index, Lyrics.Lyrics lyrics)
    {
        for (var i = (index ?? -1) + 1; i < lyrics.Lines.Count; i++)
            if (lyrics.Lines[i].Text.Length > 0) return i;
        return null;
    }

    /// <summary>The next line that has words (skips instrumental markers).</summary>
    internal static string? NextLyric(int? index, Lyrics.Lyrics? lyrics)
    {
        if (lyrics is not { IsSynced: true }) return null;
        return NextLyricIndex(index, lyrics) is { } i ? lyrics.Lines[i].Text : null;
    }
}

/// <summary>When to show "Sika can't hear your PC". Windows needs no permission for loopback capture, so this
/// is about the capture itself (no output device, capture failed). Same rule as the Mac's permission check.</summary>
public static class CaptureHealth
{
    /// <param name="silentFor">how long capture has been pure digital silence (seconds).</param>
    /// <param name="heardSound">capture has delivered real (non-zero) audio at some point since launch.</param>
    public static bool LooksBlocked(CaptureStatus s, double silentFor, bool heardSound, double failedAfter = 3, double unknownAfter = 60) =>
        s switch
        {
            CaptureStatus.Working => false,                                   // silence = nothing is playing
            CaptureStatus.Failed => silentFor >= failedAfter,
            _ => !heardSound && silentFor >= unknownAfter,                    // never heard anything at all
        };
}

/// <summary>
/// When the lyrics window shows the song's title card instead of the lines. Pure (unit-tested).
/// Before the first line with words: the title, until LeadIn seconds before that line, so the
/// reader sees the first line coming. A song that starts singing at once shows its lines at once.
/// A song recognised during an instrumental break keeps its title for MenuBarText.TitleSeconds.
/// </summary>
public static class LyricsLeadIn
{
    /// <summary>Seconds the first line is on screen (not yet lit) before it is sung.</summary>
    public const double LeadIn = 1;

    /// <summary>Index of the first line with words (null = no synced words at all).</summary>
    public static int? FirstWords(Lyrics.Lyrics? lyrics)
    {
        if (lyrics is null) return null;
        for (var i = 0; i < lyrics.Lines.Count; i++) if (lyrics.Lines[i].Text.Length > 0) return i;
        return null;
    }

    /// <summary><paramref name="position"/> = song position now (the snapshot's own when null).</summary>
    public static bool ShowsTitle(NowPlaying np, double? position, DateTime? songShownAt, DateTime now)
    {
        if (np.Track is null || np.Lyrics is not { IsSynced: true } lyrics || np.IsInstrumental
            || FirstWords(lyrics) is not { } first) return true;
        if ((np.LineIndex ?? -1) < first)
        {
            var untilFirst = lyrics.Lines[first].Time - ((position ?? np.Position) + np.LyricsOffset);
            return untilFirst > LeadIn;
        }
        var inTitleWindow = songShownAt is { } shown && (now - shown).TotalSeconds < MenuBarText.TitleSeconds;
        return np.CurrentLine is { Text.Length: 0 } && inTitleWindow;
    }

    /// <summary>The line that is lit: null while the first line with words is still coming (lead-in).</summary>
    public static int? LitLine(NowPlaying np) =>
        np.LineIndex is { } i && FirstWords(np.Lyrics) is { } first && i >= first ? i : null;
}
