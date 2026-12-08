using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace Sika.App.Windows;

/// <summary>The lyrics window's look (the Mac's StageAppearanceForm): Settings → Lyrics Window, and the Aa popup in
/// the window. Every control writes straight into <see cref="AppSettings"/>, which saves and applies live.</summary>
public sealed class StageAppearanceForm : StackPanel
{
    private readonly AppSettings _settings;
    private readonly TextBlock _backgroundColorLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button? _replay;
    private readonly Func<bool> _canReplay;

    /// <param name="replayIntro">Plays the title card → first line animation again; null hides the Replay button.</param>
    /// <param name="canReplay">Whether Replay shows now (in Settings: only while the window is open).</param>
    public StageAppearanceForm(AppSettings settings, Action? replayIntro, Func<bool>? canReplay = null)
    {
        _settings = settings;
        _canReplay = canReplay ?? (() => true);
        DataContext = settings;
        Margin = new Thickness(4, 0, 8, 12);

        Header("Text");
        Row("Size", Slider(nameof(AppSettings.StageFontSize), 20, 120, snap: true), Value(nameof(AppSettings.StageFontSize), "{0:0} pt"));
        Row("Font", Segments(nameof(AppSettings.StageFontDesign),
            (PanelFontDesign.Rounded, "Rounded"), (PanelFontDesign.Standard, "Default"), (PanelFontDesign.Serif, "Serif"), (PanelFontDesign.Monospaced, "Mono")));
        Check("Bold", nameof(AppSettings.StageBold));
        Row("Alignment", Segments(nameof(AppSettings.StageAlignment),
            (PanelAlignment.Leading, "Left"), (PanelAlignment.Center, "Center"), (PanelAlignment.Trailing, "Right")));
        Row("Line spacing", Slider(nameof(AppSettings.StageLineSpacing), 0.15, 1.5));
        Row("Text colour", Color(nameof(AppSettings.StageTextColor)));
        Check("Pronunciation for Japanese / Korean / Chinese", nameof(AppSettings.StageShowPronunciation));

        Header("Lines");
        Row("Current line", Segments(nameof(AppSettings.StageLinePosition),
            (StageLinePosition.Upper, "Upper third"), (StageLinePosition.Middle, "Middle")));
        Row("Other lines", Slider(nameof(AppSettings.StageInactiveOpacity), 0.1, 0.8), Value(nameof(AppSettings.StageInactiveOpacity), null));
        Check("Blur the other lines", nameof(AppSettings.StageBlurInactive));
        Check("Song title and artwork in the corner", nameof(AppSettings.StageShowHeader));

        Header("Background");
        Row("Style", Segments(nameof(AppSettings.StageBackground),
            (StageBackground.Artwork, "Artwork"), (StageBackground.Gradient, "Gradient"), (StageBackground.Solid, "Solid")));
        Row(_backgroundColorLabel, Color(nameof(AppSettings.StageBackgroundColor)), null);
        Row("Darken", Slider(nameof(AppSettings.StageBackgroundDim), 0, 0.9), Value(nameof(AppSettings.StageBackgroundDim), null));

        Header("Animation");
        Row("Intro", Segments(nameof(AppSettings.StageIntro),
            (StageIntro.Rise, "Rise"), (StageIntro.Fade, "Fade"), (StageIntro.Zoom, "Zoom"), (StageIntro.None, "None")));
        if (replayIntro is not null)
        {
            _replay = new Button { Content = "Replay", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 4) };
            _replay.Click += (_, _) => replayIntro();
            Children.Add(_replay);
        }
        Children.Add(new TextBlock
        {
            Style = (Style)Application.Current.FindResource("Caption"),
            Text = "How the song title turns into the first line of the lyrics. A new choice plays at once in the open lyrics window; with no song playing, sample lyrics show it.",
        });

        var reset = new Button { Content = "Reset Appearance", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 6) };
        reset.Click += (_, _) => settings.ResetStageAppearance();
        Children.Add(reset);

        settings.PropertyChanged += OnSettingsChanged;
        Unloaded += (_, _) => settings.PropertyChanged -= OnSettingsChanged;
        Loaded += (_, _) => { settings.PropertyChanged -= OnSettingsChanged; settings.PropertyChanged += OnSettingsChanged; Sync(); };
        Sync();
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e) => Sync();

    private void Sync()
    {
        _backgroundColorLabel.Text = _settings.StageBackground == StageBackground.Artwork ? "Colour (without artwork)" : "Colour";
        if (_replay is not null)
        {
            _replay.Visibility = _canReplay() ? Visibility.Visible : Visibility.Collapsed;
            _replay.IsEnabled = _settings.StageIntro != StageIntro.None;
        }
    }

    // MARK: Building blocks

    private void Header(string text) =>
        Children.Add(new TextBlock { Style = (Style)Application.Current.FindResource("SectionHeader"), Text = text });

    private void Row(string label, FrameworkElement control, FrameworkElement? trailing = null) =>
        Row(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap }, control, trailing);

    private void Row(TextBlock label, FrameworkElement control, FrameworkElement? trailing)
    {
        var grid = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = trailing is null ? new GridLength(0) : new GridLength(52) });
        grid.Children.Add(label);
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        if (trailing is not null)
        {
            Grid.SetColumn(trailing, 2);
            grid.Children.Add(trailing);
        }
        Children.Add(grid);
    }

    private void Check(string text, string path)
    {
        var box = new CheckBox { Content = text, Margin = new Thickness(0, 4, 0, 4) };
        box.SetBinding(ToggleButton.IsCheckedProperty, new Binding(path));
        Children.Add(box);
    }

    private static Slider Slider(string path, double min, double max, bool snap = false)
    {
        var s = new Slider { Minimum = min, Maximum = max, VerticalAlignment = VerticalAlignment.Center };
        if (snap) { s.TickFrequency = 1; s.IsSnapToTickEnabled = true; }
        s.SetBinding(RangeBase.ValueProperty, new Binding(path));
        return s;
    }

    /// <summary>The slider's value: "{0:0} pt", or a percentage when <paramref name="format"/> is null.</summary>
    private static TextBlock Value(string path, string? format)
    {
        var t = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var b = new Binding(path);
        if (format is null) b.Converter = new PercentConverter(); else b.StringFormat = format;
        t.SetBinding(TextBlock.TextProperty, b);
        return t;
    }

    private static ColorField Color(string path)
    {
        var c = new ColorField();
        c.SetBinding(ColorField.ValueProperty, new Binding(path) { Mode = BindingMode.TwoWay });
        return c;
    }

    private static WrapPanel Segments<T>(string path, params (T Value, string Label)[] items) where T : struct, Enum
    {
        var panel = new WrapPanel();
        var group = Guid.NewGuid().ToString("N");
        foreach (var (value, label) in items)
        {
            var r = new RadioButton { Content = label, GroupName = group, Style = (Style)Application.Current.FindResource("Segment") };
            r.SetBinding(ToggleButton.IsCheckedProperty, new Binding(path) { Converter = new EnumToBoolConverter(), ConverterParameter = value });
            panel.Children.Add(r);
        }
        return panel;
    }
}
