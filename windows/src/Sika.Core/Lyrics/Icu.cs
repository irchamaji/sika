using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Sika.Core.Lyrics;

/// <summary>
/// ICU transliteration (the same engine behind macOS's CFStringTransform), loaded at runtime:
/// Windows 10 1903+ ships it as <c>icu.dll</c>; macOS as <c>libicucore</c> (so the tests run on the Mac too);
/// Linux as <c>libicui18n</c>. Used for Han-Latin (pinyin), Any-Latin and Fullwidth-Halfwidth.
/// If ICU or a transform is missing, <see cref="Transform"/> returns the input unchanged.
/// </summary>
public static unsafe class Icu
{
    private static readonly Lazy<bool> Loaded = new(Load);
    private static readonly ConcurrentDictionary<string, nint> Cache = new();
    private static readonly object TransLock = new();

    // UTransliterator* utrans_openU(const UChar* id, int32_t idLength, UTransDirection dir,
    //                               const UChar* rules, int32_t rulesLength, UParseError* parseError, UErrorCode* status)
    private static delegate* unmanaged[Cdecl]<char*, int, int, char*, int, void*, int*, nint> s_open;
    // void utrans_transUChars(const UTransliterator* trans, UChar* text, int32_t* textLength, int32_t textCapacity,
    //                         int32_t start, int32_t* limit, UErrorCode* status)
    private static delegate* unmanaged[Cdecl]<nint, char*, int*, int, int, int*, int*, void> s_trans;
    private static delegate* unmanaged[Cdecl]<nint, void> s_close;

    /// <summary>Which ICU library was found (for diagnostics), or null.</summary>
    public static string? LibraryName { get; private set; }

    public static bool IsAvailable => Loaded.Value;

    private static bool Load()
    {
        string[] libs = OperatingSystem.IsWindows() ? ["icu.dll", "icuin.dll"]
            : OperatingSystem.IsMacOS() ? ["/usr/lib/libicucore.dylib", "libicucore.dylib"]
            : ["libicui18n.so", "libicui18n.so.74", "libicui18n.so.72", "libicui18n.so.70"];
        foreach (var lib in libs)
        {
            if (!NativeLibrary.TryLoad(lib, out var handle)) continue;
            foreach (var suffix in Suffixes(handle))
            {
                if (!NativeLibrary.TryGetExport(handle, "utrans_openU" + suffix, out var open)) continue;
                if (!NativeLibrary.TryGetExport(handle, "utrans_transUChars" + suffix, out var trans)) continue;
                if (!NativeLibrary.TryGetExport(handle, "utrans_close" + suffix, out var close)) continue;
                s_open = (delegate* unmanaged[Cdecl]<char*, int, int, char*, int, void*, int*, nint>)open;
                s_trans = (delegate* unmanaged[Cdecl]<nint, char*, int*, int, int, int*, int*, void>)trans;
                s_close = (delegate* unmanaged[Cdecl]<nint, void>)close;
                LibraryName = lib + suffix;
                return true;
            }
        }
        return false;
    }

    /// <summary>System ICU exports plain names; app-local/Linux builds add a version suffix ("_74").</summary>
    private static IEnumerable<string> Suffixes(nint handle)
    {
        yield return "";
        for (var v = 80; v >= 50; v--) yield return "_" + v;
    }

    private static nint Open(string id)
    {
        return Cache.GetOrAdd(id, static key =>
        {
            int status = 0;
            nint t;
            fixed (char* p = key) t = s_open(p, key.Length, 0 /* UTRANS_FORWARD */, null, 0, null, &status);
            return status > 0 ? 0 : t;    // U_FAILURE(status) ⇔ status > 0
        });
    }

    /// <summary>True when ICU is present and knows the transform <paramref name="id"/>.</summary>
    public static bool Supports(string id) => IsAvailable && Open(id) != 0;

    /// <summary>Applies an ICU transform such as "Han-Latin", "Any-Latin" or "Fullwidth-Halfwidth".</summary>
    public static string Transform(string text, string id)
    {
        if (string.IsNullOrEmpty(text) || !IsAvailable) return text;
        var t = Open(id);
        if (t == 0) return text;
        var capacity = Math.Max(64, text.Length * 8 + 16);
        while (true)
        {
            var buf = new char[capacity];
            text.CopyTo(0, buf, 0, text.Length);
            int length = text.Length, limit = text.Length, status = 0;
            lock (TransLock)    // a UTransliterator isn't safe for concurrent use
            {
                fixed (char* p = buf) s_trans(t, p, &length, capacity, 0, &limit, &status);
            }
            if (status == 15 /* U_BUFFER_OVERFLOW_ERROR */ && capacity < 1 << 20) { capacity *= 4; continue; }
            if (status > 0) return text;
            return new string(buf, 0, Math.Min(length, capacity));
        }
    }
}
