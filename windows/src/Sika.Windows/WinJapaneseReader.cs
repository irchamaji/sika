using Sika.Core.Lyrics;
using Sika.Core.Support;
using Windows.Globalization;

namespace Sika.Windows;

/// <summary>
/// Japanese word readings from Windows' built-in <c>JapanesePhoneticAnalyzer</c> (WinRT), the counterpart of the
/// Mac's CFStringTokenizer: 今日は → 今日/きょう + は/は. Readings come from Microsoft's dictionary, so a few words
/// read differently from the Mac.
/// </summary>
public sealed class WinJapaneseReader : IJapaneseReader
{
    /// <summary>The analyzer is reported to return nothing for inputs of 100+ characters; lyric lines are short,
    /// but split long ones anyway.</summary>
    private const int MaxChunk = 90;
    private static bool _warned;

    public IReadOnlyList<JapaneseWord> Words(string text)
    {
        var words = new List<JapaneseWord>();
        try
        {
            foreach (var chunk in Chunks(text))
                foreach (var p in JapanesePhoneticAnalyzer.GetWords(chunk))
                    words.Add(new JapaneseWord(p.DisplayText, p.YomiText));
        }
        catch (Exception e)
        {
            if (!_warned) { _warned = true; Log.Info($"romanizer: Japanese analyzer failed: {e.Message}"); }
            return [];
        }
        return words;
    }

    internal static IEnumerable<string> Chunks(string text)
    {
        var start = 0;
        while (text.Length - start > MaxChunk)
        {
            var cut = start + MaxChunk;
            for (var i = cut; i > start + MaxChunk / 2; i--)
            {
                if (char.IsWhiteSpace(text[i - 1]) || "。、！？!?,.".Contains(text[i - 1])) { cut = i; break; }
            }
            if (char.IsHighSurrogate(text[cut - 1])) cut--;
            yield return text[start..cut];
            start = cut;
        }
        if (start < text.Length) yield return text[start..];
    }
}
