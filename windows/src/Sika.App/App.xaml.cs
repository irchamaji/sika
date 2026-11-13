using System.Windows;
using Sika.Core.Lyrics;
using Sika.Core.Support;
using Sika.Windows;

namespace Sika.App;

public partial class App : Application
{
    private readonly StartupOptions _options;
    private AppController? _controller;

    public App(StartupOptions options) => _options = options;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Romanizer.JapaneseReader = new WinJapaneseReader();
        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Info($"app: unhandled: {ex.Exception}");
            ex.Handled = true;
        };

        if (_options.RenderPreviewDir is { } dir)
        {
            Log.EchoToStdout = false;
            var count = PanelPreview.Render(dir);
            Console.WriteLine($"rendered {count} previews to {dir}");
            Shutdown(0);
            return;
        }

        _controller = new AppController(_options);
        _controller.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _controller?.Dispose();
        base.OnExit(e);
    }
}
