using System.Text;
using System.Text.RegularExpressions;

namespace Sika.Core.Lyrics;

/// <summary>A Japanese word with its reading in kana, as a morphological analyser returns it.</summary>
public readonly record struct JapaneseWord(string Display, string Reading);

/// <summary>Splits Japanese text into words with readings. On Windows: WinRT's JapanesePhoneticAnalyzer
/// (set by the app). The Mac app uses CFStringTokenizer for the same job.</summary>
public interface IJapaneseReader
{
    IReadOnlyList<JapaneseWord> Words(string text);
}

/// <summary>
/// Shows non-Latin lyrics as <em>pronunciation</em> in Latin letters (not translation). On-device, no network.
/// Port of the Mac app's Romanizer.swift:
/// - Japanese: word readings from <see cref="JapaneseReader"/> (今日 → きょう → kyou), particles fixed (は→wa, へ→e, を→o).
/// - Chinese: ICU Han-Latin (pinyin with tone marks).
/// - Korean: own Revised Romanization converter (사랑해 → saranghae), because ICU's gives "salanghae".
/// - Other scripts (Cyrillic, Greek, Thai, …): ICU Any-Latin.
/// Latin words inside a line are kept as they are.
/// </summary>
public static partial class Romanizer
{
    public enum Hint
    {
        None,
        Japanese,   // the song has kana, so kanji-only lines are Japanese too
        Chinese,
    }

    /// <summary>Japanese word readings. Null = none available (kanji then fall back to ICU, i.e. Chinese readings).</summary>
    public static IJapaneseReader? JapaneseReader { get; set; }

    [Flags]
    internal enum Scripts { None = 0, Kana = 1, Han = 2, Hangul = 4, OtherNonLatin = 8 }

    internal static Scripts ScriptsIn(string s)
    {
        var r = Scripts.None;
        foreach (var u in s.EnumerateRunes())
        {
            var v = u.Value;
            if (v is >= 0x3040 and <= 0x30FF or >= 0x31F0 and <= 0x31FF or >= 0xFF66 and <= 0xFF9F) r |= Scripts.Kana;
            else if (v is >= 0x4E00 and <= 0x9FFF or >= 0x3400 and <= 0x4DBF or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x2FA1F) r |= Scripts.Han;
            else if (v is >= 0xAC00 and <= 0xD7A3 or >= 0x1100 and <= 0x11FF or >= 0x3130 and <= 0x318F) r |= Scripts.Hangul;
            else if (Rune.IsLetter(u) && !IsLatinish(v)) r |= Scripts.OtherNonLatin;
        }
        return r;
    }

    // ASCII, Latin-1 Supplement, Latin Extended A/B/Additional, IPA, combining marks, fullwidth ASCII
    private static bool IsLatinish(int v) =>
        v is >= 0x0000 and <= 0x024F or >= 0x0250 and <= 0x02FF or >= 0x0300 and <= 0x036F or >= 0x1E00 and <= 0x1EFF or >= 0xFF01 and <= 0xFF5E;

    /// <summary>True if the text has letters that aren't Latin.</summary>
    public static bool NeedsRomanization(string s) => ScriptsIn(s) != Scripts.None;

    /// <summary>Song-level hint: any kana anywhere → Japanese; else Han → Chinese.</summary>
    public static Hint HintFor(IEnumerable<string> texts)
    {
        var all = Scripts.None;
        foreach (var t in texts) all |= ScriptsIn(t);
        if (all.HasFlag(Scripts.Kana)) return Hint.Japanese;
        if (all.HasFlag(Scripts.Han)) return Hint.Chinese;
        return Hint.None;
    }

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"\s+([,.!?;:)\]」』])")] private static partial Regex SpaceBeforePunct();

    /// <summary>Pronunciation in Latin letters, or null when the text is already Latin.</summary>
    public static string? Romanize(string text, Hint hint = Hint.None)
    {
        var sc = ScriptsIn(text);
        if (sc == Scripts.None) return null;
        string out_;
        if (sc.HasFlag(Scripts.Kana) || (sc.HasFlag(Scripts.Han) && hint == Hint.Japanese))
        {
            out_ = Japanese(text);
        }
        else if (sc.HasFlag(Scripts.Hangul))
        {
            out_ = Korean(text);
            if (sc.HasFlag(Scripts.Han)) out_ = Icu.Transform(out_, "Han-Latin");
        }
        else if (sc.HasFlag(Scripts.Han))
        {
            out_ = Icu.Transform(text, "Han-Latin");
        }
        else
        {
            out_ = Icu.Transform(text, "Any-Latin");
        }
        out_ = AsciiPunctuation(out_);
        out_ = Spaces().Replace(out_, " ");
        out_ = SpaceBeforePunct().Replace(out_, "$1").Trim();
        return out_.Length == 0 || out_ == text ? null : out_;
    }

    // MARK: - Japanese

    private static readonly Dictionary<string, string> Particles = new() { ["は"] = "wa", ["へ"] = "e", ["を"] = "o" };
    private static readonly HashSet<char> Openers = ['「', '『', '（', '(', '【', '"'];

    internal static string Japanese(string text)
    {
        var words = JapaneseReader?.Words(text);
        if (words is null || words.Count == 0) return FixSmallTsu(Icu.Transform(text, "Any-Latin"));

        var out_ = new StringBuilder();
        var cursor = 0;
        var sokuon = false;                       // a lone っ/ッ: double the next consonant

        char? Last() => out_.Length > 0 ? out_[^1] : null;

        void Gap(string gap)                      // spaces / punctuation between words
        {
            if (gap.Length == 0) return;
            if (Openers.Contains(gap[0]) && Last() is { } l && !char.IsWhiteSpace(l)) out_.Append(' ');   // space before an opening quote
            out_.Append(gap);
        }

        foreach (var w in words)
        {
            if (string.IsNullOrEmpty(w.Display)) continue;
            var at = text.IndexOf(w.Display, cursor, StringComparison.Ordinal);
            if (at < 0) continue;
            if (at > cursor) Gap(text[cursor..at]);
            cursor = at + w.Display.Length;
            var token = w.Display;

            if (token is "っ" or "ッ") { sokuon = true; continue; }
            if (!NeedsRomanization(token) && !token.Any(char.IsLetterOrDigit)) { Gap(token); continue; }   // punctuation, spaces

            string reading;
            if (Particles.TryGetValue(token, out var p)) reading = p;
            else if (!NeedsRomanization(token)) reading = token;                                   // Latin word: keep as-is
            else if (ScriptsIn(token) == Scripts.Kana) reading = Icu.Transform(token, "Any-Latin");  // kana: spelled as written
            else if (!string.IsNullOrEmpty(w.Reading)) reading = Icu.Transform(w.Reading, "Any-Latin");
            else reading = Icu.Transform(token, "Any-Latin");                                      // fallback

            if (sokuon)
            {
                // だ + っ + た → "datta": attach to the previous word and double the consonant.
                sokuon = false;
                if (reading.Length > 0 && char.IsLetter(reading[0]) && !"aeiou".Contains(reading[0]))
                    reading = (reading[0] == 'c' ? "t" : reading[0].ToString()) + reading;      // っち → "tchi"
            }
            else if (Last() is { } l && !char.IsWhiteSpace(l) && !Openers.Contains(l))
            {
                out_.Append(' ');
            }
            out_.Append(reading);
        }
        if (cursor < text.Length) out_.Append(text[cursor..]);
        var s = out_.ToString();
        // Any kana/kanji the reader skipped.
        if (NeedsRomanization(s)) s = Icu.Transform(s, "Any-Latin");
        return FixSmallTsu(s);
    }

    [GeneratedRegex(@"~tsu\s*ch")] private static partial Regex TsuCh();
    [GeneratedRegex(@"~tsu\s*([bdfghjkmnpqrstvwz])")] private static partial Regex TsuConsonant();

    /// <summary>ICU writes a lone small っ as "~tsu" ("da~tsu ta"). Make it a doubled consonant joined to the next
    /// syllable ("datta"); っち → "tchi"; a trailing っ (e.g. あっ) is dropped.</summary>
    internal static string FixSmallTsu(string s)
    {
        var out_ = TsuCh().Replace(s, "tch");
        out_ = TsuConsonant().Replace(out_, "$1$1");
        return out_.Replace("~tsu", "");
    }

    // MARK: - Korean (Revised Romanization, simplified)

    private static readonly string[] Initials = ["g", "kk", "n", "d", "tt", "r", "m", "b", "pp", "s", "ss", "", "j", "jj", "ch", "k", "t", "p", "h"];
    private static readonly string[] Medials = ["a", "ae", "ya", "yae", "eo", "e", "yeo", "ye", "o", "wa", "wae", "oe", "yo", "u", "wo", "we", "wi", "yu", "eu", "ui", "i"];

    /// <summary>Final consonant (jongseong) index → (sound at end of syllable, initial index it becomes before ㅇ).</summary>
    private static readonly (string Sound, int? Moves)[] Finals =
    [
        ("", null), ("k", 0), ("k", 1), ("k", 0), ("n", 2), ("n", 2), ("n", 2), ("t", 3), ("l", 5), ("k", 0),
        ("m", 6), ("l", 7), ("l", 9), ("l", 16), ("p", 17), ("l", 5), ("m", 6), ("p", 7), ("p", 9), ("t", 9),
        ("t", 10), ("ng", null), ("t", 12), ("t", 14), ("k", 15), ("t", 16), ("p", 17), ("t", null),
    ];

    private static readonly Dictionary<int, int> Aspirated = new() { [0] = 15, [3] = 16, [12] = 14 };   // ㄱ→ㅋ, ㄷ→ㅌ, ㅈ→ㅊ
    private static readonly Dictionary<string, int> AspiratedBeforeH = new() { ["k"] = 15, ["t"] = 16, ["p"] = 17 };

    private readonly record struct Piece(bool IsSyllable, int I, int M, int F, string Other);

    internal static string Korean(string text)
    {
        // Decompose syllables first so sound changes can look at the next syllable.
        var pieces = new List<Piece>();
        foreach (var r in text.EnumerateRunes())
        {
            if (r.Value is >= 0xAC00 and <= 0xD7A3)
            {
                var v = r.Value - 0xAC00;
                pieces.Add(new Piece(true, v / (21 * 28), v % (21 * 28) / 28, v % 28, ""));
            }
            else
            {
                pieces.Add(new Piece(false, 0, 0, 0, r.ToString()));
            }
        }

        var out_ = new StringBuilder();
        int? carriedInitial = null;            // final consonant moved onto this syllable (liaison)
        for (var idx = 0; idx < pieces.Count; idx++)
        {
            var piece = pieces[idx];
            if (!piece.IsSyllable)
            {
                out_.Append(piece.Other);
                carriedInitial = null;
                continue;
            }
            int i = piece.I, m = piece.M, f = piece.F;
            if (carriedInitial is { } c) { i = c; carriedInitial = null; }

            int? nextInitial = idx + 1 < pieces.Count && pieces[idx + 1].IsSyllable ? pieces[idx + 1].I : null;

            var finalSound = Finals[f].Sound;
            if (nextInitial is { } ni)
            {
                if (ni == 11 && f != 0 && f != 21)                // next starts with silent ㅇ → liaison
                {
                    if (f == 27) { f = 0; finalSound = ""; }      // ㅎ disappears (좋아 → joa)
                    else if (Finals[f].Moves is { } moved) { carriedInitial = moved; finalSound = ""; }
                }
                else if ((f == 27 || f == 6 || f == 15) && Aspirated.TryGetValue(ni, out var asp))
                {
                    // ㅎ + ㄱ/ㄷ/ㅈ → k/t/ch (이렇게 → ireoke, 좋다 → jota, 많다 → manta)
                    carriedInitial = asp;
                    finalSound = f == 6 ? "n" : f == 15 ? "l" : "";
                }
                else if (ni == 18 && AspiratedBeforeH.TryGetValue(finalSound, out var asp2))
                {
                    // ㄱ/ㄷ/ㅂ + ㅎ → k/t/p (야속한 → yasokan, 축하 → chuka)
                    carriedInitial = asp2;
                    finalSound = "";
                }
                else if (ni == 2 || ni == 6)                       // before ㄴ/ㅁ: nasalisation
                {
                    finalSound = finalSound switch { "k" => "ng", "t" => "n", "p" => "m", _ => finalSound };
                }
                else if (ni == 5 && finalSound == "n")              // ㄴ+ㄹ → ll (신라 → silla)
                {
                    finalSound = "l";
                }
            }
            var initial = Initials[i];
            // ㄹ or ㄴ right after a final "l" is "l" (빨리 ppalli, 신라 silla, 설날 seollal)
            if ((i == 5 || i == 2) && CarriedFromPrevious(out_) && out_[^1] == 'l') initial = "l";
            out_.Append(initial).Append(Medials[m]).Append(finalSound);
        }
        return out_.ToString();
    }

    /// <summary>The previous character came from a Hangul syllable we just wrote (not from Latin text).</summary>
    private static bool CarriedFromPrevious(StringBuilder out_) =>
        out_.Length > 0 && char.IsLetter(out_[^1]) && out_[^1] < 128;

    // MARK: - Helpers

    private static readonly Dictionary<char, string> Punctuation = new()
    {
        ['。'] = ".", ['、'] = ",", ['，'] = ",", ['．'] = ".", ['！'] = "!", ['？'] = "?", ['：'] = ":", ['；'] = ";",
        ['「'] = "\"", ['」'] = "\"", ['『'] = "\"", ['』'] = "\"", ['（'] = "(", ['）'] = ")", ['【'] = "[", ['】'] = "]",
        ['〜'] = "~", ['～'] = "~", ['…'] = "…", ['・'] = " ", ['　'] = " ", ['ー'] = "-",
    };

    internal static string AsciiPunctuation(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s) sb.Append(Punctuation.TryGetValue(ch, out var r) ? r : ch.ToString());
        return Icu.Transform(sb.ToString(), "Fullwidth-Halfwidth");
    }
}

public static class LyricsPronunciation
{
    /// <summary>A copy with Pronunciation filled for non-Latin lines (null for lines that are already Latin).</summary>
    public static Lyrics WithPronunciation(this Lyrics lyrics)
    {
        var hint = lyrics.RomanizationHint();
        if (hint == Romanizer.Hint.None && !lyrics.Lines.Any(l => Romanizer.NeedsRomanization(l.Text))) return lyrics;
        var romanized = lyrics.Lines.Select(l => l with { Pronunciation = Romanizer.Romanize(l.Text, hint) }).ToList();
        return lyrics with { Lines = romanized };
    }

    /// <summary>Script hint for this song's lyrics (used for titles too).</summary>
    public static Romanizer.Hint RomanizationHint(this Lyrics lyrics) =>
        Romanizer.HintFor(lyrics.Lines.Select(l => l.Text).Concat(lyrics.Plain is { } p ? [p] : []));
}
