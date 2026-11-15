using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Sika.App;

/// <summary>Tray icons drawn at runtime, in the taskbar's colour (white on a dark taskbar, black on a light one):
/// a music note, and a pulsing waveform while identifying (the Mac's SF Symbols "music.note" / "waveform").</summary>
internal static class TrayIcons
{
    private const int Px = 32;
    private static readonly Dictionary<string, byte[]> Cache = new();

    public static System.Drawing.Icon Note(bool dimmed)
    {
        var key = $"note|{dimmed}|{Native.TaskbarIsLight()}";
        if (!Cache.TryGetValue(key, out var ico)) ico = Cache[key] = Render(dc =>
        {
            var text = new FormattedText("", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface((FontFamily)Application.Current.FindResource("IconFont"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                26, Ink(dimmed ? 0.5 : 1), 2.0);
            dc.DrawText(text, new Point((Px - text.Width) / 2, (Px - text.Height) / 2));
        });
        return ToIcon(ico);
    }

    /// <summary>The note crossed out: listening paused by the user (the Mac's "music.note.slash").</summary>
    public static System.Drawing.Icon NoteSlash()
    {
        var key = $"noteslash|{Native.TaskbarIsLight()}";
        if (!Cache.TryGetValue(key, out var ico)) ico = Cache[key] = Render(dc =>
        {
            var text = new FormattedText("", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,   // the same note glyph as Note()
                new Typeface((FontFamily)Application.Current.FindResource("IconFont"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                26, Ink(1), 2.0);
            Point a = new(5, 5), b = new(Px - 5, Px - 5);
            // A gap around the slash, so it reads as a cut through the note.
            var gap = new LineGeometry(a, b).GetWidenedPathGeometry(new Pen(Brushes.Black, 7));
            dc.PushClip(Geometry.Combine(new RectangleGeometry(new Rect(0, 0, Px, Px)), gap, GeometryCombineMode.Exclude, null));
            dc.DrawText(text, new Point((Px - text.Width) / 2, (Px - text.Height) / 2));
            dc.Pop();
            dc.DrawLine(new Pen(Ink(1), 2.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, a, b);
        });
        return ToIcon(ico);
    }

    private static readonly double[] Heights = [0.35, 0.7, 1.0, 0.7, 0.35];

    /// <summary>Waveform with bars lit up to <paramref name="v"/> (0…1), like SF Symbols' variable value.</summary>
    public static System.Drawing.Icon Wave(double v)
    {
        var key = $"wave|{v:0.0}|{Native.TaskbarIsLight()}";
        if (!Cache.TryGetValue(key, out var ico)) ico = Cache[key] = Render(dc =>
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
        return ToIcon(ico);
    }

    public static void ClearCache() => Cache.Clear();

    /// <summary>A fresh Icon every time: H.NotifyIcon disposes the previous one when the icon changes.</summary>
    private static System.Drawing.Icon ToIcon(byte[] ico) => new(new MemoryStream(ico));

    private static Brush Ink(double opacity)
    {
        var c = Native.TaskbarIsLight() ? Colors.Black : Colors.White;
        var b = new SolidColorBrush(Color.FromArgb((byte)(255 * opacity), c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    private static byte[] Render(Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) draw(dc);
        var bmp = new RenderTargetBitmap(Px, Px, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        // H.NotifyIcon's IconSource only loads images from a URI (RenderTargetBitmap throws), so build the
        // System.Drawing.Icon ourselves: a one-image .ico whose image is the PNG.
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var png = new MemoryStream();
        encoder.Save(png);
        var ico = new MemoryStream();
        using (var w = new BinaryWriter(ico, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)1);       // ICONDIR: reserved, type icon, 1 image
            w.Write((byte)Px); w.Write((byte)Px); w.Write((byte)0); w.Write((byte)0);
            w.Write((short)1); w.Write((short)32);                         // planes, bits per pixel
            w.Write((int)png.Length); w.Write(6 + 16);                     // size, offset of the image
            png.WriteTo(w.BaseStream);
        }
        return ico.ToArray();
    }
}
