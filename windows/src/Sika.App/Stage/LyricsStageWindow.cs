using System.Windows.Interop;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Shapes;
using System.Windows.Threading;
using Sika.App.Windows;
using Sika.Core.Audio;
using Sika.Core.Lyrics;
using Sika.Core.Playback;
using Sika.Core.Recognition;
using Sika.Core.Support;

namespace Sika.App.Stage;

public sealed class StageActions
{
    public Action OpenFixSettings { get; init; } = () => { };
    /// <summary>Lyrics earlier / later by 0.25 s (the same as the menu and the panel buttons).</summary>
    public Action Earlier { get; init; } = () => { };
    public Action Later { get; init; } = () => { };
    public Action<Sika.Core.Lyrics.Lyrics> UseLyrics { get; init; } = _ => { };
    /// <summary>The window's ✕, Ctrl+W, Alt+F4: turns Show Lyrics Window off.</summary>
    public Action Close { get; init; } = () => { };
}

/// <summary>
/// The lyrics window (the Mac's LyricsStage): every line of the song, large, Apple Music style. Turned on and off
/// from the tray menu (Show Lyrics Window); not the "Show All Lyrics…" window, which is the timing editor.
/// No title bar: drag the background to move it, any edge to resize it. Full screen with the bar button,
/// double-click, F or F11; Esc leaves it. The window covers its screen (the taskbar hides while it's in front).
/// Before the first line it shows the song's title card, which then animates into the first line.
/// </summary>
public sealed class LyricsStageWindow : Window
{
    private enum Screen { Status, Intro, Lyrics, Plain, Instrumental, NoLyrics }

    private readonly AppSettings _settings;
    private readonly StageActions _actions;
    /// <summary>Live song position (the snapshot's position is only as fresh as the last change).</summary>
    private readonly Func<double> _position;

    // Model (the Mac's StageModel)
    private NowPlaying _state = new();
    private DateTime? _songShownAt;
    /// <summary>The song's title card instead of the lines: before the first line, or a moment after a new song.</summary>
    private bool _showsIntro = true;
    /// <summary>"Replay": shows the title card briefly so the intro animation plays again.</summary>
    private bool _forcedIntro;
    /// <summary>Sample lyrics shown while replaying the intro when no song with synced lyrics is on screen.</summary>
    private NowPlaying? _sample;
    private int _replayGeneration;
    private bool _listeningPaused;
    private BitmapSource? _artwork, _artworkBackdrop;
    private string? _artworkUrl;
    private CancellationTokenSource? _artworkLoad;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private NowPlaying Np => _sample ?? _state;
    private BitmapSource? ShownArtwork => _sample is null ? _artwork : null;
    private double Size => _settings.StageFontSize;
    private double SidePadding => Math.Max(40, Size * 1.4);

    // Views
    private readonly Grid _root = new() { Background = Brushes.Black };
    private readonly Grid _background = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly Grid _gradient = new();
    private readonly Rectangle _gradientLinear = new(), _gradientRadial = new(), _solid = new(), _dim = new() { Fill = Brushes.Black };
    private readonly Grid _artworkLayer = new();
    private readonly Grid _screenHost = new() { ClipToBounds = true };
    private readonly Grid _header = new() { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(28, 26, 28, 0) };
    private readonly Border _bar = new();
    private readonly StackPanel _barItems = new() { Orientation = Orientation.Horizontal };
    private readonly Rectangle _fadeOverlay = new() { Fill = Brushes.Black, Opacity = 0, IsHitTestVisible = false };
    private FrameworkElement? _screenElement;
    private Screen? _screen;
    private string _screenKey = "";
    private string? _screenTrackId;
    private string _headerKey = "";
    private double _headerOpacity = 1;

    // Controls bar
    private FrameworkElement _laterButton = null!, _earlierButton = null!, _versionsButton = null!, _fullScreenButton = null!;
    private readonly TextBlock _offsetText = new()
    {
        FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, MinWidth = 52, TextAlignment = TextAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, ToolTip = "Lyrics timing for this song", Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
    };
    private readonly Rectangle _divider = new() { Width = 1, Height = 18, Fill = new SolidColorBrush(Color.FromArgb(0x33, 255, 255, 255)), Margin = new Thickness(4, 0, 4, 0) };
    private readonly Popup _appearancePopup = new(), _versionsPopup = new();
    private LyricsVersionsView? _versions;
    private bool _controlsVisible = true;
    private bool _overBar;
    private readonly DispatcherTimer _hideControls = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private Point? _lastPointer;

    // Lead-in: the title gives way to the lines LyricsLeadIn.LeadIn s before the first words, a moment the engine
    // doesn't announce (no line changes then), so check often while the window is open.
    private readonly DispatcherTimer _leadInTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };

    // Full screen
    public bool IsStageFullScreen { get; private set; }
    private Rect _windowedBounds;
    private readonly WindowChrome _chrome = new() { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false };

    public LyricsStageWindow(AppSettings settings, StageActions actions, Func<double> position)
    {
        _settings = settings;
        _actions = actions;
        _position = position;
        Title = "Sika Lyrics";
        Width = 960; Height = 680; MinWidth = 480; MinHeight = 360;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        Background = Brushes.Black;
        ThemeMode = ThemeMode.Dark;
        WindowChrome.SetWindowChrome(this, _chrome);
        RestoreBounds_();

        BuildBackground();
        _root.Children.Add(_background);
        _root.Children.Add(_screenHost);
        _root.Children.Add(_header);
        BuildBar();
        _root.Children.Add(_bar);
        _root.Children.Add(_fadeOverlay);
        Content = _root;
        TextElement.SetForeground(_root, new SolidColorBrush(_settings.StageText));

        _root.MouseLeftButtonDown += Root_MouseLeftButtonDown;
        MouseMove += (_, e) =>
        {
            var p = PointToScreen(e.GetPosition(this));
            if (_lastPointer == p) return;                 // content moving under a still pointer isn't activity
            _lastPointer = p;
            Poke();
        };
        PreviewMouseDown += (_, _) => Poke();
        KeyDown += OnKey;
        // Nothing in the window takes the keyboard by itself; the window does, so F, F11, Esc and Ctrl+W work.
        Focusable = true;
        Activated += (_, _) => { if (Keyboard.FocusedElement is null || !IsKeyboardFocusWithin) Keyboard.Focus(this); };
        _hideControls.Tick += (_, _) => HideControls();
        _leadInTimer.Tick += (_, _) => RefreshIntro();
        LocationChanged += (_, _) => SaveBounds();
        SizeChanged += (_, _) => { SaveBounds(); UpdateRadial(); };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { _leadInTimer.Start(); LoadArtwork(_state.Track?.ArtworkUrl); Poke(); }
            else _leadInTimer.Stop();
        };
        Render(force: true);
    }

    // MARK: Model

    public void Update(NowPlaying np, DateTime? songShownAt, bool paused)
    {
        _state = np;
        _songShownAt = songShownAt;
        _listeningPaused = paused;
        RefreshIntro(render: false);
        if (IsVisible) LoadArtwork(np.Track?.ArtworkUrl);
        Render();
    }

    private void RefreshIntro(bool render = true)
    {
        var intro = LyricsLeadIn.ShowsTitle(_state, _position(), _songShownAt, DateTime.UtcNow);
        if (intro == _showsIntro) return;
        _showsIntro = intro;
        if (render) Render();
    }

    /// <summary>Plays the intro again: the title card for a moment, then the lines come in with the chosen animation.
    /// With no song's lyrics on screen, sample lyrics play it and leave after a few seconds. Only while open.</summary>
    public void ReplayIntro()
    {
        if (!IsVisible) return;
        var generation = ++_replayGeneration;
        var lyricsOnScreen = _state.Track is not null && _state.Lyrics?.IsSynced == true && _state.LineIndex is not null
            && !_state.IsInstrumental && !_state.AudioLooksBlocked && !_listeningPaused && !_showsIntro;
        var useSample = !lyricsOnScreen;
        if (useSample) _sample = SampleState;
        _forcedIntro = true;
        Render();
        After(1.4, () => { if (_replayGeneration != generation) return; _forcedIntro = false; Render(); });
        if (useSample) After(6.5, () => { if (_replayGeneration != generation) return; _sample = null; Render(); });
    }

    private void After(double seconds, Action action)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        t.Tick += (_, _) => { t.Stop(); action(); };
        t.Start();
    }

    public static readonly NowPlaying SampleState = new()
    {
        Status = PlaybackStatus.Tracking,
        Track = new RecognizedTrack("sika-sample", "Sample Song", "Sika", "Lyrics preview", null, null, 0),
        Lyrics = new Sika.Core.Lyrics.Lyrics("sample", LrcParser.Parse(
            "[00:01]This is how the lyrics come in\n[00:04]Line by line, as the song goes on\n[00:07]The current line stays bright\n" +
            "[00:10]The others wait their turn\n[00:13]Pick Rise, Fade or Zoom"), null),
        LineIndex = 0,
    };

    private Screen CurrentScreen()
    {
        var np = Np;
        if (_sample is null && _listeningPaused) return Screen.Status;
        if (np.AudioLooksBlocked || np.Track is null) return Screen.Status;
        if (np.IsInstrumental) return Screen.Instrumental;
        if (np.Lyrics is not { } lyrics) return Screen.Intro;                  // loading (or none found)
        if (lyrics.IsSynced) return (_sample is null && _showsIntro) || _forcedIntro ? Screen.Intro : Screen.Lyrics;
        if (!string.IsNullOrEmpty(lyrics.Plain)) return Screen.Plain;
        return Screen.NoLyrics;
    }

    // MARK: Rendering

    /// <summary>Settings → Lyrics Window or the Aa popup changed the look: redraw in place.</summary>
    public void ApplySettings()
    {
        TextElement.SetForeground(_root, new SolidColorBrush(_settings.StageText));
        ApplyBackground();
        if (_screenElement is StageLyricsView v) v.ApplySettings();
        Render(force: true);
    }

    private void Render(bool force = false)
    {
        var np = Np;
        var screen = CurrentScreen();
        var trackId = np.Track?.Id;
        var key = ScreenKey(screen, np);
        if (screen == Screen.Lyrics && _screenElement is StageLyricsView lyricsView && key == _screenKey)
        {
            var lit = LyricsLeadIn.LitLine(np);
            lyricsView.SetCurrent(lit, lit ?? LyricsLeadIn.FirstWords(np.Lyrics) ?? 0);
        }
        else if (key != _screenKey || (force && screen != Screen.Lyrics))
        {
            var next = MakeScreen(screen, np);
            if (key == _screenKey) Replace(next);         // same screen, new look: no transition
            else Swap(next, screen, screenChanged: screen != _screen, trackChanged: trackId != _screenTrackId);
            _screen = screen;
            _screenKey = key;
            _screenTrackId = trackId;
        }
        RenderHeader(np, screen, force);
        RenderBar(np);
        SetBackdropArtwork(_sample is null ? _artworkBackdrop : null, animate: true);
    }

    private string ScreenKey(Screen screen, NowPlaying np) => screen switch
    {
        Screen.Status => $"status|{StatusTitle(np).Title}",
        Screen.Lyrics => $"lyrics|{np.Track?.Id}|{np.Lyrics?.Source}|{_sample is not null}",
        _ => $"{screen}|{np.Track?.Id}|{np.Lyrics?.Source}|{_sample is not null}|{ShownArtwork?.GetHashCode()}",
    };

    private FrameworkElement MakeScreen(Screen screen, NowPlaying np) => screen switch
    {
        Screen.Status => StatusView(np),
        Screen.Intro => TitleCard(np, null),
        Screen.Lyrics when np.Lyrics is { } l && LyricsLeadIn.FirstWords(l) is { } first =>
            new StageLyricsView(l.Lines, LyricsLeadIn.LitLine(np), LyricsLeadIn.LitLine(np) ?? first, _settings),
        Screen.Lyrics => TitleCard(np, null),
        Screen.Plain => PlainView(np),
        Screen.Instrumental => TitleCard(np, "♪ Instrumental"),
        _ => TitleCard(np, "No lyrics found"),
    };

    private void Replace(FrameworkElement next)
    {
        if (_screenElement is not null) _screenHost.Children.Remove(_screenElement);
        _screenHost.Children.Add(next);
        _screenElement = next;
    }

    /// <summary>The old screen leaves and the new one comes in. The title card leaves with the chosen intro
    /// animation (the lines rise in on their own); everything else cross-fades.</summary>
    private void Swap(FrameworkElement next, Screen screen, bool screenChanged, bool trackChanged)
    {
        var old = _screenElement;
        var oldScreen = _screen;
        var intro = _settings.StageIntro;
        double seconds = screenChanged ? intro switch { StageIntro.Rise => 0.7, StageIntro.Fade => 0.7, StageIntro.Zoom => 0.6, _ => 0 }
            : trackChanged ? 0.4 : 0;
        if (screenChanged && intro == StageIntro.None && trackChanged) seconds = 0.4;
        if (Instant) seconds = 0;
        IEasingFunction ease = screenChanged && intro == StageIntro.Rise ? CubicBezierEase.Spring
            : screenChanged && intro == StageIntro.Zoom ? CubicBezierEase.EaseOut : CubicBezierEase.EaseInOut;

        _screenHost.Children.Add(next);
        _screenElement = next;
        if (seconds > 0 && screen != Screen.Lyrics)
        {
            next.Opacity = 0;
            next.BeginAnimation(OpacityProperty, Anim(1, seconds, ease));
        }
        if (old is null) return;
        if (seconds <= 0 || (oldScreen == Screen.Intro && screenChanged && intro == StageIntro.None))
        {
            _screenHost.Children.Remove(old);
            return;
        }
        old.IsHitTestVisible = false;
        var fade = Anim(0, seconds, ease);
        fade.Completed += (_, _) => _screenHost.Children.Remove(old);
        if (oldScreen == Screen.Intro && screenChanged)
        {
            var origin = new Point(0.5, 0.5);
            switch (intro)
            {
                case StageIntro.Rise:
                    var move = new TranslateTransform();
                    old.RenderTransform = move;
                    move.BeginAnimation(TranslateTransform.YProperty, Anim(-Size * 2, seconds, ease));
                    break;
                case StageIntro.Zoom:
                    var scale = new ScaleTransform(1, 1);
                    old.RenderTransformOrigin = origin;
                    old.RenderTransform = scale;
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty, Anim(1.12, seconds, ease));
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, Anim(1.12, seconds, ease));
                    var blur = new BlurEffect { Radius = 0, RenderingBias = RenderingBias.Performance };
                    old.Effect = blur;
                    blur.BeginAnimation(BlurEffect.RadiusProperty, Anim(36, seconds, ease));
                    break;
            }
        }
        old.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary><c>--render-preview</c>: no transitions, everything in its final place.</summary>
    internal static bool Instant;

    /// <summary><c>--render-preview</c>: the window's content for a state, laid out at a size, without showing the window.</summary>
    internal static FrameworkElement Preview(AppSettings settings, NowPlaying np, bool intro, double width, double height)
    {
        Instant = true;
        StageLyricsView.StartRevealed = true;
        var w = new LyricsStageWindow(settings, new StageActions(), () => np.Position) { _state = np, _showsIntro = intro };
        w.Render(force: true);
        var root = w._root;
        w.Content = null;
        root.Width = width;
        root.Height = height;
        return root;
    }

    private static DoubleAnimation Anim(double to, double seconds, IEasingFunction ease) =>
        new(to, TimeSpan.FromSeconds(seconds)) { EasingFunction = ease };

    // MARK: Screens

    private TextBlock Text(string s, double scale, FontWeight weight, double opacity = 1, int maxLines = 3)
    {
        var (_, textAlign, _) = StageLyricsView.Alignment(_settings.StageAlignment);
        return new TextBlock
        {
            Text = s, FontSize = Size * scale, FontWeight = weight, FontFamily = _settings.StageFontFamily, Opacity = opacity,
            TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = textAlign,
            MaxHeight = maxLines > 0 ? Size * scale * 1.4 * maxLines : double.PositiveInfinity,
        };
    }

    private static Image Artwork(BitmapSource art, double side, double radius) => new()
    {
        Source = art, Width = side, Height = side, Stretch = Stretch.UniformToFill,
        Clip = new RectangleGeometry(new Rect(0, 0, side, side), radius, radius),
    };

    /// <summary>Big title, artist and artwork: shown before the lyrics start, then it gives way to the first line.</summary>
    private FrameworkElement TitleCard(NowPlaying np, string? caption)
    {
        var (align, _, _) = StageLyricsView.Alignment(_settings.StageAlignment);
        var stack = new StackPanel { HorizontalAlignment = align, VerticalAlignment = VerticalAlignment.Center };
        var gap = Size * 0.22;
        if (ShownArtwork is { } art)
        {
            var side = Size * 4;
            var frame = new Border
            {
                Child = Artwork(art, side, Size * 0.3), HorizontalAlignment = align, Margin = new Thickness(0, 0, 0, Size * 0.2 + gap),
                Effect = new DropShadowEffect { Color = Colors.Black, Opacity = 0.45, BlurRadius = 48, ShadowDepth = 10, Direction = 270 },
            };
            stack.Children.Add(frame);
        }
        stack.Children.Add(Text(np.Track?.Title ?? "", 1.15, _settings.StageBold ? FontWeights.Bold : FontWeights.SemiBold));
        var hint = np.Lyrics?.RomanizationHint() ?? Romanizer.Hint.None;
        if (_settings.StageShowPronunciation && np.Track?.Title is { } t && Romanizer.Romanize(t, hint) is { } r)
            stack.Children.Add(Spaced(Text(r, 0.6, FontWeights.Medium, 0.75), gap));
        var byline = string.Join(" · ", new[] { np.Track?.Artist, np.Track?.Album }.Where(x => !string.IsNullOrEmpty(x)));
        stack.Children.Add(Spaced(Text(byline, 0.55, FontWeights.Medium, 0.65), gap));
        if (caption is not null) stack.Children.Add(Spaced(Text(caption, 0.5, FontWeights.SemiBold, 0.5), gap + Size * 0.3));
        foreach (FrameworkElement c in stack.Children) c.HorizontalAlignment = align;
        return new Grid { Children = { stack }, Margin = new Thickness(SidePadding, 0, SidePadding, 0) };
    }

    private static FrameworkElement Spaced(FrameworkElement e, double top)
    {
        e.Margin = new Thickness(0, top, 0, 0);
        return e;
    }

    private (string Title, string Glyph, bool Blocked) StatusTitle(NowPlaying np)
    {
        var blocked = np.AudioLooksBlocked && !_listeningPaused;
        var mic = np.Input == AudioInput.Microphone;
        return _listeningPaused ? ("Listening paused", "", false)
            : blocked ? (mic ? PanelContent.CantHearMicTitle : PanelContent.CantHearTitle, "", true)
            : np.Status == PlaybackStatus.Idle ? ("Not listening", "", false)
            : np.IsIdentifying ? ("Identifying song…", "", false) : ("Waiting for music", "", false);
    }

    private FrameworkElement StatusView(NowPlaying np)
    {
        var (title, glyph, blocked) = StatusTitle(np);
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(SidePadding) };
        var icon = new TextBlock
        {
            Text = glyph, FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = Size * 1.1,
            HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.8, Margin = new Thickness(0, 0, 0, Size * 0.35),
        };
        if (np.IsIdentifying && !_listeningPaused)
            icon.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 0.9, TimeSpan.FromSeconds(0.8)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        stack.Children.Add(icon);
        var heading = new TextBlock { Text = title, FontSize = Size * 0.7, FontWeight = FontWeights.SemiBold, FontFamily = _settings.StageFontFamily, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
        stack.Children.Add(heading);
        if (blocked)
        {
            var button = new Button
            {
                Content = np.Input == AudioInput.Microphone ? "Open Microphone Settings…" : "Open Sound Settings…",
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, Size * 0.35, 0, 0), Padding = new Thickness(16, 6, 16, 6), FontSize = 14,
            };
            button.Click += (_, _) => _actions.OpenFixSettings();
            stack.Children.Add(button);
        }
        else if (!_listeningPaused)
        {
            stack.Children.Add(new TextBlock
            {
                Text = "Play some music. Sika recognises it with Shazam.", FontSize = Size * 0.4, Opacity = 0.55, FontFamily = _settings.StageFontFamily,
                TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, Size * 0.35, 0, 0),
            });
        }
        return stack;
    }

    private FrameworkElement PlainView(NowPlaying np)
    {
        var (align, _, _) = StageLyricsView.Alignment(_settings.StageAlignment);
        var stack = new StackPanel { HorizontalAlignment = align, Margin = new Thickness(SidePadding, 110, SidePadding, 110) };
        var note = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = align, Opacity = 0.55 };
        note.Children.Add(new TextBlock { Text = "", FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = Size * 0.4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, Size * 0.15, 0) });
        note.Children.Add(new TextBlock { Text = "These lyrics aren’t synced", FontSize = Size * 0.4, FontWeight = FontWeights.Medium, FontFamily = _settings.StageFontFamily });
        stack.Children.Add(note);
        var body = Text(np.Lyrics?.Plain ?? "", 0.7, _settings.StageBold ? FontWeights.SemiBold : FontWeights.Normal, maxLines: 0);
        body.TextTrimming = TextTrimming.None;
        body.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        body.LineHeight = Size * 0.7 * 1.33 + Size * 0.25;
        body.HorizontalAlignment = align;
        body.Margin = new Thickness(0, Size * 0.5, 0, 0);
        stack.Children.Add(body);
        return new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    /// <summary>Small title, artist and artwork in the corner while the lyrics play.</summary>
    private void RenderHeader(NowPlaying np, Screen screen, bool force)
    {
        var show = _settings.StageShowHeader && np.Track is not null && screen != Screen.Intro && screen != Screen.Status;
        var key = show ? $"{np.Track!.Id}|{np.Track.Title}|{np.Track.Artist}|{ShownArtwork?.GetHashCode()}|{_settings.StageFontDesign}" : "";
        var opacity = !show ? 0 : np.Status == PlaybackStatus.Tracking ? 1 : 0.55;
        if (key != _headerKey || force)
        {
            _headerKey = key;
            if (show)
            {
                _header.Children.Clear();
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                if (ShownArtwork is { } art) row.Children.Add(new Border { Child = Artwork(art, 46, 8), Margin = new Thickness(0, 0, 12, 0) });
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 420 };
                text.Children.Add(new TextBlock { Text = np.Track!.Title, FontSize = 15, FontWeight = FontWeights.Bold, FontFamily = _settings.StageFontFamily, TextTrimming = TextTrimming.CharacterEllipsis });
                text.Children.Add(new TextBlock { Text = np.Track.Artist, FontSize = 13, FontWeight = FontWeights.Medium, FontFamily = _settings.StageFontFamily, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
                row.Children.Add(text);
                _header.Children.Add(row);
            }
        }
        if (opacity != _headerOpacity)
        {
            _headerOpacity = opacity;
            if (Instant) _header.Opacity = opacity;
            else _header.BeginAnimation(OpacityProperty, Anim(opacity, 0.35, CubicBezierEase.EaseInOut));
        }
    }

    // MARK: Background

    /// <summary>Blurred cover art, a gradient or a plain colour, darkened so the text stays readable.</summary>
    private void BuildBackground()
    {
        _background.Children.Add(new Rectangle { Fill = Brushes.Black });
        _gradient.Children.Add(_gradientLinear);
        _gradient.Children.Add(_gradientRadial);
        _background.Children.Add(_gradient);
        _background.Children.Add(_artworkLayer);
        _background.Children.Add(_solid);
        _background.Children.Add(_dim);
        ApplyBackground();
    }

    private void ApplyBackground()
    {
        var c = _settings.StageBackdrop;
        _gradientLinear.Fill = new LinearGradientBrush(c, Color.FromArgb((byte)(c.A * 0.35), c.R, c.G, c.B), new Point(0, 0), new Point(1, 1));
        _gradientRadial.Fill = new RadialGradientBrush(Color.FromArgb((byte)(c.A * 0.9), c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B))
        {
            Center = new Point(0.85, 0.15), GradientOrigin = new Point(0.85, 0.15),
        };
        UpdateRadial();
        _solid.Fill = new SolidColorBrush(c);
        var style = _settings.StageBackground;
        _gradient.Visibility = style == StageBackground.Solid ? Visibility.Collapsed : Visibility.Visible;
        _artworkLayer.Visibility = style == StageBackground.Artwork ? Visibility.Visible : Visibility.Collapsed;
        _solid.Visibility = style == StageBackground.Solid ? Visibility.Visible : Visibility.Collapsed;
        _dim.Opacity = _settings.StageBackgroundDim;
        SetBackdropArtwork(_sample is null ? _artworkBackdrop : null, animate: false);
    }

    /// <summary>The radial glow reaches 700 px from the top-right whatever the window size.</summary>
    private void UpdateRadial()
    {
        if (_gradientRadial.Fill is RadialGradientBrush b && ActualWidth > 0 && ActualHeight > 0)
        {
            b.RadiusX = 700 / ActualWidth;
            b.RadiusY = 700 / ActualHeight;
        }
    }

    private BitmapSource? _shownBackdrop;
    private bool _backdropSet;

    private void SetBackdropArtwork(BitmapSource? art, bool animate)
    {
        if (_backdropSet && ReferenceEquals(art, _shownBackdrop)) return;
        _backdropSet = true;
        _shownBackdrop = art;
        foreach (UIElement old in _artworkLayer.Children.Cast<UIElement>().ToList())
        {
            if (!animate) { _artworkLayer.Children.Remove(old); continue; }
            var fade = Anim(0, 0.8, CubicBezierEase.EaseInOut);
            fade.Completed += (_, _) => _artworkLayer.Children.Remove(old);
            old.BeginAnimation(OpacityProperty, fade);
        }
        if (art is null) return;
        var image = new Image
        {
            Source = art, Stretch = Stretch.UniformToFill, RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1.35, 1.35),
            Effect = new BlurEffect { Radius = 140, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance },
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.LowQuality);
        _artworkLayer.Children.Add(image);
        if (animate)
        {
            image.Opacity = 0;
            image.BeginAnimation(OpacityProperty, Anim(1, 0.8, CubicBezierEase.EaseInOut));
        }
    }

    /// <summary>Cover art for the background and the header, fetched only while the window is open.</summary>
    private async void LoadArtwork(string? url)
    {
        if (url == _artworkUrl) return;
        _artworkUrl = url;
        _artworkLoad?.Cancel();
        if (url is null)
        {
            SetArtwork(null, null);
            return;
        }
        var cts = _artworkLoad = new CancellationTokenSource();
        try
        {
            var bytes = await Http.GetByteArrayAsync(url, cts.Token);
            if (cts.IsCancellationRequested || _artworkUrl != url) return;
            SetArtwork(Decode(bytes, 600), Saturated(Decode(bytes, 160), 1.4));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or NotSupportedException or IOException or ArgumentException or InvalidOperationException)
        {
            if (!cts.IsCancellationRequested) Log.Info($"stage: artwork failed: {e.Message}");
            if (_artworkUrl == url) SetArtwork(null, null);
        }
    }

    private void SetArtwork(BitmapSource? art, BitmapSource? backdrop)
    {
        _artwork = art;
        _artworkBackdrop = backdrop;
        if (_sample is null) SetBackdropArtwork(backdrop, animate: true);
        Render();
    }

    private static BitmapSource Decode(byte[] bytes, int width)
    {
        var b = new BitmapImage();
        b.BeginInit();
        b.CacheOption = BitmapCacheOption.OnLoad;
        b.DecodePixelWidth = width;
        b.StreamSource = new MemoryStream(bytes);
        b.EndInit();
        b.Freeze();
        return b;
    }

    /// <summary>The backdrop's colours, livelier (the Mac's saturation 1.4); it's blurred anyway, so a small copy does.</summary>
    private static BitmapSource Saturated(BitmapSource source, double amount)
    {
        var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        bgra.CopyPixels(px, stride, 0);
        for (var i = 0; i < px.Length; i += 4)
        {
            double b = px[i], g = px[i + 1], r = px[i + 2];
            var grey = 0.2126 * r + 0.7152 * g + 0.0722 * b;
            px[i] = (byte)Math.Clamp(grey + (b - grey) * amount, 0, 255);
            px[i + 1] = (byte)Math.Clamp(grey + (g - grey) * amount, 0, 255);
            px[i + 2] = (byte)Math.Clamp(grey + (r - grey) * amount, 0, 255);
        }
        var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
        result.Freeze();
        return result;
    }

    // MARK: Controls bar

    /// <summary>Timing, versions, appearance, full screen and close in a bar at the bottom centre; it fades out
    /// (with the pointer, in full screen) when the mouse is still.</summary>
    private void BuildBar()
    {
        _laterButton = ControlButton("", "Lyrics later (−0.25 s)", () => _actions.Later());
        _earlierButton = ControlButton("", "Lyrics earlier (+0.25 s)", () => _actions.Earlier());
        _versionsButton = ControlButton("", "Find another version of the lyrics", () => TogglePopup(_versionsPopup, _versionsButton));
        var appearance = ControlButton("", "Appearance", () => TogglePopup(_appearancePopup, _appearanceButton!));
        _appearanceButton = appearance;
        _fullScreenButton = ControlButton("", "Full Screen (F)", ToggleFullScreen);
        var close = ControlButton("", "Close the lyrics window (Ctrl+W)", () => _actions.Close());
        foreach (var e in new[] { _laterButton, _offsetText, _earlierButton, _divider, _versionsButton, appearance, _fullScreenButton, close })
            _barItems.Children.Add(e);

        _bar.Child = _barItems;
        _bar.Padding = new Thickness(10, 7, 10, 7);
        _bar.CornerRadius = new CornerRadius(22);
        _bar.Background = new SolidColorBrush(Color.FromArgb(0xA6, 0x18, 0x18, 0x1C));
        _bar.BorderBrush = new SolidColorBrush(Color.FromArgb(0x1A, 255, 255, 255));
        _bar.BorderThickness = new Thickness(1);
        _bar.HorizontalAlignment = HorizontalAlignment.Center;
        _bar.VerticalAlignment = VerticalAlignment.Bottom;
        _bar.Margin = new Thickness(0, 0, 0, 24);
        _bar.MouseEnter += (_, _) => { _overBar = true; Poke(); };
        _bar.MouseLeave += (_, _) => { _overBar = false; Poke(); };
        _bar.MouseLeftButtonDown += (_, e) => e.Handled = true;       // a click on the bar never moves the window

        SetUpPopup(_versionsPopup, _versionsButton, 560, 520);
        SetUpPopup(_appearancePopup, appearance, 380, 560);
        _appearancePopup.Child = PopupFrame(new ScrollViewer
        {
            Content = new StageAppearanceForm(_settings, ReplayIntro) { Margin = new Thickness(16, 4, 16, 12) },
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        }, 380, 560);
    }

    private FrameworkElement? _appearanceButton;

    private void RenderBar(NowPlaying np)
    {
        var song = _sample is null && np.Track is not null;
        foreach (var e in new[] { _laterButton, _offsetText, _earlierButton, _divider, _versionsButton })
            e.Visibility = song ? Visibility.Visible : Visibility.Collapsed;
        _offsetText.Text = $"{np.LyricsOffset:+0.00;-0.00;+0.00} s";
        _offsetText.Opacity = np.LyricsOffset == 0 ? 0.5 : 1;
        if (!song && _versionsPopup.IsOpen) _versionsPopup.IsOpen = false;
        if (_versionsPopup.IsOpen && np.Track is { } t) _versions?.Update(t, np.Lyrics?.Source);
    }

    private FrameworkElement ControlButton(string glyph, string tip, Action action)
    {
        var normal = new SolidColorBrush(Color.FromArgb(0x24, 255, 255, 255));
        var hover = new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255));
        var b = new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Margin = new Thickness(4, 0, 4, 0), Background = normal,
            Cursor = Cursors.Hand, ToolTip = tip,
            Child = new TextBlock
            {
                Text = glyph, FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = 13, FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        b.MouseEnter += (_, _) => b.Background = hover;
        b.MouseLeave += (_, _) => b.Background = normal;
        b.MouseLeftButtonDown += (_, e) => e.Handled = true;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; Poke(); action(); };   // a click counts as activity
        return b;
    }

    private static void SetGlyph(FrameworkElement button, string glyph, string tip)
    {
        if (button is Border { Child: TextBlock t }) t.Text = glyph;
        button.ToolTip = tip;
    }

    private readonly Dictionary<Popup, DateTime> _popupClosedAt = [];

    private void SetUpPopup(Popup popup, FrameworkElement target, double width, double height)
    {
        popup.PlacementTarget = target;
        popup.Placement = PlacementMode.Custom;
        popup.AllowsTransparency = true;
        popup.StaysOpen = false;
        popup.PopupAnimation = PopupAnimation.Fade;
        // Centred above the button, like the Mac's popover with its arrow at the top edge of the bar.
        popup.CustomPopupPlacementCallback = (size, targetSize, _) =>
            [new CustomPopupPlacement(new Point((targetSize.Width - size.Width) / 2, -size.Height - 14), PopupPrimaryAxis.Horizontal)];
        popup.Closed += (_, _) => { _popupClosedAt[popup] = DateTime.UtcNow; Poke(); };   // closed: count the pause from now
        popup.Opened += (_, _) => Poke();
        _root.Children.Add(popup);
    }

    private static Border PopupFrame(UIElement content, double width, double height) => new()
    {
        Child = content, Width = width, Height = height, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
        Background = new SolidColorBrush(Color.FromArgb(0xF5, 0x26, 0x26, 0x2A)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 255, 255, 255)),
        Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Direction = 270, Opacity = 0.5 },
        Margin = new Thickness(0, 0, 0, 0),
    };

    private void TogglePopup(Popup popup, FrameworkElement button)
    {
        // A click on the button while its popup is open first closes it (StaysOpen = false); don't reopen it.
        if (_popupClosedAt.TryGetValue(popup, out var closed) && (DateTime.UtcNow - closed).TotalMilliseconds < 250) return;
        if (!popup.IsOpen && popup == _versionsPopup) FillVersions();
        popup.IsOpen = !popup.IsOpen;
    }

    /// <summary><c>--show stage-appearance / stage-versions</c> (screenshots): opens a popup once the window is laid out.</summary>
    internal void OpenPopup(bool versions) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (versions && Np.Track is null) { After(1, () => OpenPopup(true)); return; }   // no song yet: no versions
            if (versions) FillVersions();
            var p = versions ? _versionsPopup : _appearancePopup;
            p.StaysOpen = true;                 // the screenshot run never activates the window
            p.IsOpen = true;
        }, DispatcherPriority.ApplicationIdle);

    private void FillVersions()
    {
        if (Np.Track is not { } track) return;
        if (_versions is null)
        {
            _versions = new LyricsVersionsView(track, Np.Lyrics?.Source, _actions.UseLyrics, () => _versionsPopup.IsOpen = false);
            _versionsPopup.Child = PopupFrame(_versions, 560, 520);
        }
        else
        {
            _versions.Update(track, Np.Lyrics?.Source);
        }
    }

    /// <summary>The pointer moved: show the controls, hide them (and the pointer, in full screen) after a pause.</summary>
    private void Poke()
    {
        if (Cursor == Cursors.None) Cursor = null;
        if (!_controlsVisible)
        {
            _controlsVisible = true;
            _bar.BeginAnimation(OpacityProperty, Anim(1, 0.3, CubicBezierEase.EaseOut));
            _bar.IsHitTestVisible = true;
        }
        _hideControls.Stop();
        _hideControls.Start();
    }

    private void HideControls()
    {
        _hideControls.Stop();
        if (_appearancePopup.IsOpen || _versionsPopup.IsOpen || _overBar) return;   // not under the pointer
        _controlsVisible = false;
        _bar.BeginAnimation(OpacityProperty, Anim(0, 0.3, CubicBezierEase.EaseOut));
        _bar.IsHitTestVisible = false;
        if (IsStageFullScreen) Cursor = Cursors.None;
    }

    // MARK: Window: move, full screen, keys

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Keyboard.Focus(this);
        if (e.ClickCount == 2) { ToggleFullScreen(); e.Handled = true; return; }
        if (!IsStageFullScreen && e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch (InvalidOperationException) { }   // dragging the background moves a window only
        }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase) return;   // typing in the versions search
        var mods = Keyboard.Modifiers;
        if (e.Key == Key.Escape && IsStageFullScreen) { SetFullScreen(false); e.Handled = true; }
        else if ((e.Key == Key.F && mods == ModifierKeys.None) || e.Key == Key.F11) { ToggleFullScreen(); e.Handled = true; }
        else if (e.Key == Key.W && mods == ModifierKeys.Control) { _actions.Close(); e.Handled = true; }
    }

    public void ToggleFullScreen() => SetFullScreen(!IsStageFullScreen);

    /// <summary>Sika's own full screen: the window drops its resize border and covers its screen. Windows hides the
    /// taskbar while such a window is in front.</summary>
    public void SetFullScreen(bool on, bool animated = true)
    {
        if (on == IsStageFullScreen) return;
        void Apply()
        {
            if (on)
            {
                if (Native.MonitorBounds(this) is not { } screen) return;
                _windowedBounds = new Rect(Left, Top, Width, Height);
                IsStageFullScreen = true;                       // first, so the full-screen frame isn't saved
                if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
                _chrome.ResizeBorderThickness = new Thickness(0);
                ResizeMode = ResizeMode.NoResize;
                MinWidth = 0; MinHeight = 0;
                Left = screen.Left; Top = screen.Top; Width = screen.Width; Height = screen.Height;
            }
            else
            {
                ResizeMode = ResizeMode.CanResize;
                _chrome.ResizeBorderThickness = new Thickness(6);
                MinWidth = 480; MinHeight = 360;
                Left = _windowedBounds.Left; Top = _windowedBounds.Top; Width = _windowedBounds.Width; Height = _windowedBounds.Height;
                Cursor = null;
                IsStageFullScreen = false;
                SaveBounds();
            }
            Log.Info($"stage: full screen {(on ? "on" : "off")}");
            SetGlyph(_fullScreenButton, on ? "" : "", on ? "Exit Full Screen (Esc)" : "Full Screen (F)");
            Activate();
        }
        if (!animated || !IsVisible) { Apply(); return; }
        var dark = Anim(1, 0.15, CubicBezierEase.EaseInOut);
        dark.Completed += (_, _) =>
        {
            Apply();
            _fadeOverlay.BeginAnimation(OpacityProperty, Anim(0, 0.25, CubicBezierEase.EaseInOut));
        };
        _fadeOverlay.BeginAnimation(OpacityProperty, dark);
    }

    /// <summary>Hidden in a window, so it opens in one next time.</summary>
    public void HideStage()
    {
        _appearancePopup.IsOpen = false;
        _versionsPopup.IsOpen = false;
        SetFullScreen(false, animated: false);
        Hide();
    }

    /// <summary>Alt+F4 and the taskbar's Close window: turn the setting off (which hides the window) instead of
    /// closing it. Any other close is Sika quitting: the window closes and the setting stays as it was.</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook((nint hwnd, int msg, nint wParam, nint lParam, ref bool handled) =>
        {
            const int WM_SYSCOMMAND = 0x0112, SC_CLOSE = 0xF060;
            if (msg == WM_SYSCOMMAND && (wParam.ToInt64() & 0xFFF0) == SC_CLOSE)
            {
                handled = true;
                _actions.Close();
            }
            return 0;
        });
    }

    // MARK: Position

    private void RestoreBounds_()
    {
        if (_settings.StageBounds is { Length: 4 } b
            && new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight)
                .IntersectsWith(new Rect(b[0], b[1], b[2], b[3])))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = b[0]; Top = b[1]; Width = Math.Max(480, b[2]); Height = Math.Max(360, b[3]);
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    /// <summary>Only the windowed frame is remembered, never the full-screen one.</summary>
    private void SaveBounds()
    {
        if (!IsLoaded || IsStageFullScreen || WindowState != WindowState.Normal) return;
        _settings.StageBounds = [Math.Round(Left), Math.Round(Top), Math.Round(Width), Math.Round(Height)];
        _settings.SaveBounds();
    }
}
