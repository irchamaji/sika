using System.Globalization;
using Velopack;

namespace Sika.App;

/// <summary>
/// Entry point. Velopack must run first (it handles install/update hooks and may exit).
/// Debug switches (like the Mac app's):
///   --render-preview &lt;dir&gt;     render the lyrics panel with sample content to PNGs, then exit
///   --demo                       fake song and lyrics, no audio or network needed (for screenshots and UI checks)
///   --screenshot &lt;dir&gt; [--after N] [--count K] [--every S]   capture the screen (and the panel) as PNGs, then exit
///   --show settings,lyrics       open these windows at start (also: stage = the lyrics window, stage-full-screen, stage-appearance, stage-versions, settings-stage, versions)
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        VelopackApp.Build().Run();
        // Numbers look the same as on the Mac ("+0.25 s", "−9.0 dB"), whatever the Windows region format.
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

        var options = StartupOptions.Parse(args);
        if (options.RenderPreviewDir is null && !options.AllowSecondInstance && !SingleInstance.TryAcquire())
            return 0;   // already running: the tray icon is there

        var app = new App(options);
        app.InitializeComponent();
        return app.Run();
    }
}

public sealed class StartupOptions
{
    public string? RenderPreviewDir { get; private set; }
    public bool Demo { get; private set; }
    public string? ScreenshotDir { get; private set; }
    public double ScreenshotAfter { get; private set; } = 8;
    public int ScreenshotCount { get; private set; } = 1;
    public double ScreenshotEvery { get; private set; } = 3;
    /// <summary>Windows to open at start (--show settings,lyrics), e.g. for screenshots.</summary>
    public IReadOnlyList<string> Show { get; private set; } = [];
    /// <summary>Demo and screenshot runs may start next to a normal running copy.</summary>
    public bool AllowSecondInstance => Demo || ScreenshotDir is not null;

    public static StartupOptions Parse(string[] args)
    {
        var o = new StartupOptions();
        for (var i = 0; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (args[i])
            {
                case "--render-preview": o.RenderPreviewDir = Next(); break;
                case "--demo": o.Demo = true; break;
                case "--screenshot": o.ScreenshotDir = Next(); break;
                case "--after": o.ScreenshotAfter = double.Parse(Next() ?? "8", CultureInfo.InvariantCulture); break;
                case "--count": o.ScreenshotCount = int.Parse(Next() ?? "1", CultureInfo.InvariantCulture); break;
                case "--every": o.ScreenshotEvery = double.Parse(Next() ?? "3", CultureInfo.InvariantCulture); break;
                case "--show": o.Show = (Next() ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); break;
            }
        }
        return o;
    }
}

internal static class SingleInstance
{
    private static Mutex? _mutex;

    public static bool TryAcquire()
    {
        _mutex = new Mutex(true, @"Local\Sika.SingleInstance", out var created);
        return created;
    }
}
