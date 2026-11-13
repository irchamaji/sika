using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Sika.App;

/// <summary>Tray icons drawn at runtime, in the taskbar's colour (white on a dark taskbar, black on a light one):
/// a music note, and a pulsing waveform while identifying (the Mac's SF Symbols "music.note" / "waveform").</summary>
internal static class TrayIcons
{
    private const int Px = 32;
    private static readonly Dictionary<string, ImageSource> Cache = new();

    public static ImageSource Note(bool dimmed)
    {
        var key = $"note|{dimmed}|{Native.TaskbarIsLight()}";
        if (Cache.TryGetValue(key, out var img)) return img;
        img = Render(dc =>
        {
            var text = new FormattedText("", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface((FontFamily)Application.Current.FindResource("IconFont"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                26, Ink(dimmed ? 0.5 : 1), 2.0);
            dc.DrawText(text, new Point((Px - text.Width) / 2, (Px - text.Height) / 2));
        });
        return Cache[key] = img;
    }

    private static readonly double[] Heights = [0.35, 0.7, 1.0, 0.7, 0.35];

    /// <summary>Waveform with bars lit up to <paramref name="v"/> (0…1), like SF Symbols' variable value.</summary>
    public static ImageSource Wave(double v)
    {
        var key = $"wave|{v:0.0}|{Native.TaskbarIsLight()}";
        if (Cache.TryGetValue(key, out var img)) return img;
        img = Render(dc =>
        {
            const double barW = 4, gap = 2.2;
            var total = Heights.Length * barW + (Heights.Length - 1) * gap;
            var x = (Px - total) / 2;
            for (var i = 0; i < Heights.Length; i++)
            {
                var lit = (i + 0.5) / Heights.Length <= v + 0.1;
                var h = Heights[i] * 24;
                dc.DrawRoundedRectangle(Ink(lit ? 1 : 0.4), null, new Rect(x, (Px - h) / 2, barW, h), 2, 2);
                x += barW + gap;
            }
        });
        return Cache[key] = img;
    }

    public static void ClearCache() => Cache.Clear();

    private static Brush Ink(double opacity)
    {
        var c = Native.TaskbarIsLight() ? Colors.Black : Colors.White;
        var b = new SolidColorBrush(Color.FromArgb((byte)(255 * opacity), c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    private static ImageSource Render(Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) draw(dc);
        var bmp = new RenderTargetBitmap(Px, Px, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }
}
