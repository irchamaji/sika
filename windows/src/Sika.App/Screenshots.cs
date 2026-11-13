using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sika.App.Panel;
using Sika.Core.Playback;
using Sika.Core.Support;

namespace Sika.App;

/// <summary>
/// <c>--screenshot &lt;dir&gt;</c>: captures the real screen (all monitors) and a crop around the panel as PNGs, plus a
/// JSON note of what Sika believed at that moment, then quits. Shows what only the live desktop shows: the real
/// blur, position, DPI and stacking. Must run in the logged-in desktop session (see docs/windows-port.md §6).
/// </summary>
internal static class Screenshots
{
    public static async Task RunAsync(string dir, StartupOptions o, LyricsPanelWindow panel, Func<NowPlaying?> state)
    {
        Directory.CreateDirectory(dir);
        await Task.Delay(TimeSpan.FromSeconds(o.ScreenshotAfter));
        var notes = new List<object>();
        for (var i = 1; i <= o.ScreenshotCount; i++)
        {
            if (i > 1) await Task.Delay(TimeSpan.FromSeconds(o.ScreenshotEvery));
            try
            {
                var (image, left, top) = Native.CaptureScreen();
                Save(image, Path.Combine(dir, $"screen-{i:00}.png"));
                Rect? panelRect = null;
                if (panel.IsVisible)
                {
                    var dpi = VisualTreeHelper.GetDpi(panel);
                    var r = new Int32Rect(
                        (int)(panel.Left * dpi.DpiScaleX) - left - 40, (int)(panel.Top * dpi.DpiScaleY) - top - 40,
                        (int)(panel.ActualWidth * dpi.DpiScaleX) + 80, (int)(panel.ActualHeight * dpi.DpiScaleY) + 80);
                    r = Clamp(r, image.PixelWidth, image.PixelHeight);
                    if (r.Width > 0 && r.Height > 0) Save(new CroppedBitmap(image, r), Path.Combine(dir, $"panel-{i:00}.png"));
                    panelRect = new Rect(panel.Left, panel.Top, panel.ActualWidth, panel.ActualHeight);
                }
                var s = state();
                notes.Add(new
                {
                    shot = i, time = DateTime.Now.ToString("HH:mm:ss.fff"), panelVisible = panel.IsVisible, panel = panelRect?.ToString(),
                    status = s?.Status.ToString(), track = s?.Track is { } t ? $"{t.Title} — {t.Artist}" : null,
                    line = s?.CurrentLine?.Text, pronunciation = s?.CurrentLine?.Pronunciation, position = s?.Position,
                    level = s?.LevelDb, panelContent = panel.View.Content?.Primary,
                });
            }
            catch (Exception e)
            {
                Log.Info($"screenshot: failed: {e.Message}");
                notes.Add(new { shot = i, error = e.Message });
            }
        }
        await File.WriteAllTextAsync(Path.Combine(dir, "screenshots.json"), JsonSerializer.Serialize(notes, new JsonSerializerOptions { WriteIndented = true }));
        Log.Info($"screenshot: {o.ScreenshotCount} shot(s) saved to {dir}");
        Application.Current.Shutdown(0);
    }

    private static Int32Rect Clamp(Int32Rect r, int w, int h)
    {
        var x = Math.Clamp(r.X, 0, w);
        var y = Math.Clamp(r.Y, 0, h);
        return new Int32Rect(x, y, Math.Clamp(r.X + r.Width, 0, w) - x, Math.Clamp(r.Y + r.Height, 0, h) - y);
    }

    public static void Save(BitmapSource image, string path)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(image));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
