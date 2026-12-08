using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sika.App.Panel;
using Sika.Core.Lyrics;
using Sika.Core.Playback;
using Sika.Core.Recognition;

namespace Sika.App;

/// <summary><c>Sika.exe --render-preview &lt;dir&gt;</c>: renders the lyrics panel with sample content to PNGs (the Mac's
/// PanelPreview). No audio, no screen capture. The blur background can't render off-screen (it's done by the window
/// compositor), so those images show the tint over the backdrop only.</summary>
internal static class PanelPreview
{
    public static NowPlaying SampleState(int? line = 0, PlaybackStatus status = PlaybackStatus.Tracking) => new()
    {
        Status = status,
        Track = new RecognizedTrack("preview", "夜に光る", "Sika Demo", null, null, null, 0),
        Lyrics = new Sika.Core.Lyrics.Lyrics("preview",
            LrcParser.Parse("[00:01]夜空に光る星のように\n[00:09]次の行がここに来る\n[00:14]Every line slides up like this"), null).WithPronunciation(),
        LineIndex = line,
    };

    public static int Render(string dir)
    {
        Directory.CreateDirectory(dir);
        var baseSettings = new AppSettings();
        var variants = new List<(string Name, Action<AppSettings> Change, PanelContent? Content)>
        {
            ("default", _ => { }, PanelContent.Make(SampleState())),
            ("solid", s => { s.PanelBackground = PanelBackground.Solid; s.PanelBackgroundOpacity = 0.8; }, PanelContent.Make(SampleState())),
            ("none", s => s.PanelBackground = PanelBackground.None, PanelContent.Make(SampleState())),
            ("left-serif", s => { s.PanelAlignment = PanelAlignment.Leading; s.PanelFontDesign = PanelFontDesign.Serif; }, PanelContent.Make(SampleState())),
            ("mono-colours", s => { s.PanelFontDesign = PanelFontDesign.Monospaced; s.PanelTextColor = "#FFFFD54F"; s.PanelSecondaryColor = "#FF80DEEA"; }, PanelContent.Make(SampleState())),
            ("large", s => s.PanelFontSize = 40, PanelContent.Make(SampleState())),
            ("line-2", _ => { }, PanelContent.Make(SampleState(2))),
            ("title", _ => { }, PanelContent.Make(SampleState(null))),
            ("paused", _ => { }, PanelContent.Make(SampleState(0, PlaybackStatus.Paused))),
            ("identifying", _ => { }, PanelContent.Make(new NowPlaying { Status = PlaybackStatus.Searching, IsIdentifying = true })),
            ("cant-hear", _ => { }, PanelContent.Make(new NowPlaying { Status = PlaybackStatus.Searching, AudioLooksBlocked = true })),
            ("hover", _ => { }, PanelContent.Make(SampleState())),
        };
        foreach (var (name, change, content) in variants)
        {
            var s = baseSettings.Detached();
            change(s);
            var view = new LyricsPanelView(s, new PanelActions());
            view.SetContent(content, animate: false);
            if (name == "hover") view.SetHovering(true, animate: false);
            Save(Backdrop(view, s), Path.Combine(dir, $"panel-{name}.png"));
        }
        // Tray icons, in the current taskbar colour.
        foreach (var (name, icon) in new[] { ("note", TrayIcons.Note(false)), ("note-dimmed", TrayIcons.Note(true)), ("note-slash", TrayIcons.NoteSlash()) })
            using (icon) using (var bmp = icon.ToBitmap()) bmp.Save(Path.Combine(dir, $"tray-{name}.png"), System.Drawing.Imaging.ImageFormat.Png);
        return variants.Count + 3 + RenderStage(dir);
    }

    /// <summary>The lyrics window (stage): title card, lyrics, Japanese centred, identifying, lead-in (the Mac's stage-*.png).</summary>
    private static int RenderStage(string dir)
    {
        const string viva = "[00:13]I used to rule the world\n[00:17]Seas would rise when I gave the word\n[00:22]Now in the morning I sleep alone\n"
            + "[00:27]Sweep the streets I used to own\n[00:32]I used to roll the dice";
        static NowPlaying Np(string title, string artist, string lrc, int? line) => new()
        {
            Status = PlaybackStatus.Tracking,
            Track = new RecognizedTrack("stage-" + title, title, artist, "Preview", null, null, 0),
            Lyrics = new Sika.Core.Lyrics.Lyrics("preview", LrcParser.Parse(lrc), null).WithPronunciation(),
            LineIndex = line,
        };
        var samples = new (string Name, NowPlaying State, bool Intro, PanelAlignment Align)[]
        {
            ("stage-1-intro", Np("Viva La Vida", "Coldplay", viva, null), true, PanelAlignment.Leading),
            ("stage-2-lyrics", Np("Viva La Vida", "Coldplay", viva, 2), false, PanelAlignment.Leading),
            ("stage-3-japanese-center", Np("夜に駆ける", "YOASOBI", "[00:01]沈むように溶けてゆくように\n[00:06]二人だけの空が広がる夜に\n[00:12]「さよなら」だけだった\n[00:16]その一言で全てが分かった", 1), false, PanelAlignment.Center),
            ("stage-4-identifying", new NowPlaying { Status = PlaybackStatus.Searching, IsIdentifying = true }, true, PanelAlignment.Leading),
            ("stage-5-lead-in", Np("Viva La Vida", "Coldplay", "[00:00]\n" + viva, 0), false, PanelAlignment.Leading),
        };
        foreach (var (name, state, intro, align) in samples)
        {
            var s = new AppSettings().Detached();
            s.StageBackground = StageBackground.Gradient;
            s.StageAlignment = align;
            Save(Stage.LyricsStageWindow.Preview(s, state, intro, 960, 600), Path.Combine(dir, $"{name}.png"));
        }
        return samples.Length;
    }

    /// <summary>The panel over a colourful gradient, so transparency is visible.</summary>
    public static FrameworkElement Backdrop(LyricsPanelView view, AppSettings s)
    {
        var height = Math.Max(150, s.PanelFontSize * 6.2);
        var grid = new Grid
        {
            Width = 820, Height = height + 40,
            Background = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromRgb(0xFF, 0x95, 0x00), 0), new(Color.FromRgb(0xFF, 0x2D, 0x55), 0.35),
                new(Color.FromRgb(0xAF, 0x52, 0xDE), 0.7), new(Color.FromRgb(0x30, 0xB0, 0xC7), 1),
            }, new Point(0, 0), new Point(1, 1)),
        };
        view.Width = 760;
        view.Height = height;
        grid.Children.Add(view);
        return grid;
    }

    private static void Save(FrameworkElement el, string path)
    {
        el.Measure(new Size(el.Width, el.Height));
        el.Arrange(new Rect(0, 0, el.Width, el.Height));
        el.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)(el.Width * 2), (int)(el.Height * 2), 192, 192, PixelFormats.Pbgra32);
        bmp.Render(el);
        Screenshots.Save(bmp, path);
    }
}
