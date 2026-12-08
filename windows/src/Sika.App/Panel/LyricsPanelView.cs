using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Sika.Core.Playback;

namespace Sika.App.Panel;

/// <summary>What the panel's buttons do (wired by AppController).</summary>
public sealed class PanelActions
{
    public Action Reidentify { get; init; } = () => { };
    public Action Earlier { get; init; } = () => { };
    public Action Later { get; init; } = () => { };
    public Action Hide { get; init; } = () => { };
    public Action OpenSoundSettings { get; init; } = () => { };
    public Action OpenSettings { get; init; } = () => { };
    public Action OpenLyricsWindow { get; init; } = () => { };
    public Action FindVersions { get; init; } = () => { };
}

/// <summary>
/// The panel's content (the Mac's LyricsPanelView): background, lyrics / title / status with cross-fades,
/// the karaoke scroll, hover controls and the resize-grip hint. Used by the floating window, the live
/// preview in Settings, and --render-preview.
/// </summary>
public sealed class LyricsPanelView : Grid
{
    public const double CornerRadius = 18;
    private static readonly Duration CrossFade = new(TimeSpan.FromMilliseconds(250));

    private readonly AppSettings _settings;
    private readonly PanelActions _actions;
    private readonly Border _background = new() { CornerRadius = new CornerRadius(CornerRadius) };
    private readonly Grid _contentHost = new() { Margin = new Thickness(24, 12, 24, 12), ClipToBounds = false };
    private readonly StackPanel _controls = new()
    {
        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 10, 0), Opacity = 0, IsHitTestVisible = false,
    };
    private readonly Path _grip;

    private FrameworkElement? _element;
    private ScrollingLyricsView? _scroll;
    private string? _key;
    public PanelContent? Content { get; private set; }
    public bool Hovering { get; private set; }

    public LyricsPanelView(AppSettings settings, PanelActions actions)
    {
        _settings = settings;
        _actions = actions;
        ClipToBounds = true;
        Children.Add(_background);
        Children.Add(_contentHost);

        foreach (var (glyph, tip, action) in new (string, string, Action)[]
        {
            ("", "Re-identify song", () => _actions.Reidentify()),
            ("", "Lyrics later (−0.25 s)", () => _actions.Later()),
            ("", "Lyrics earlier (+0.25 s)", () => _actions.Earlier()),
            ("", "Show all lyrics", () => _actions.OpenLyricsWindow()),
            ("", "Find another version of the lyrics", () => _actions.FindVersions()),
            ("", "Panel appearance…", () => _actions.OpenSettings()),
            ("", "Hide panel", () => _actions.Hide()),
        })
        {
            _controls.Children.Add(ControlButton(glyph, tip, action));
        }
        Children.Add(_controls);

        _grip = new Path
        {
            Data = Geometry.Parse("M 10,0 L 0,10 M 10,4 L 4,10 M 10,8 L 8,10"),
            Stroke = new SolidColorBrush(Color.FromArgb(0xB3, 255, 255, 255)), StrokeThickness = 1.4,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 8, 8), Opacity = 0, IsHitTestVisible = false,
        };
        Children.Add(_grip);
        ApplySettings();
    }

    /// <summary>Re-applies colours, fonts and background (settings changed). Rebuilds the content without animation.</summary>
    public void ApplySettings()
    {
        var o = _settings.PanelBackgroundOpacity;
        var bg = _settings.BackgroundColor;
        _background.Background = _settings.PanelBackground switch
        {
            // The window blurs what's behind it (Native.SetBlurBehind); this tints it.
            PanelBackground.Blur => new SolidColorBrush(Color.FromArgb((byte)(255 * Math.Clamp(0.12 + o * 0.45, 0, 1)), bg.R, bg.G, bg.B)),
            PanelBackground.Solid => new SolidColorBrush(Color.FromArgb((byte)(255 * o), bg.R, bg.G, bg.B)),
            _ => Brushes.Transparent,
        };
        // With little or no background, a shadow keeps text readable on any wallpaper.
        var needsShadow = _settings.PanelBackground == PanelBackground.None || o < 0.25;
        _contentHost.Effect = needsShadow ? new DropShadowEffect { Color = Colors.Black, Opacity = 0.8, BlurRadius = 6, ShadowDepth = 1, Direction = 270 } : null;
        _controls.Opacity = Hovering && _settings.PanelShowControls ? 1 : 0;
        _grip.Opacity = Hovering && _settings.PanelShowControls ? 1 : 0;
        var c = Content;
        Content = null;
        _key = null;
        _contentHost.Children.Clear();
        _element = null;
        _scroll = null;
        SetContent(c, animate: false);
    }

    public void SetHovering(bool on, bool animate = true)
    {
        Hovering = on;
        var visible = on && _settings.PanelShowControls;
        var ms = !animate ? 0 : on ? 150 : 300;
        Fade(_controls, visible ? 1 : 0, ms);
        Fade(_grip, visible ? 1 : 0, ms);
        _controls.IsHitTestVisible = visible;
    }

    /// <summary>True when a click at <paramref name="p"/> (view coordinates) should go to a button, not move the panel.</summary>
    public bool IsOverButton(Point p)
    {
        if (Content?.NeedsAction == true && _element is not null)
        {
            var hit = InputHitTest(p) as DependencyObject;
            while (hit is not null && hit != this) { if (hit is Button) return true; hit = VisualTreeHelper.GetParent(hit); }
        }
        if (!_controls.IsHitTestVisible) return false;
        var r = new Rect(_controls.TranslatePoint(new Point(0, 0), this), _controls.RenderSize);
        r.Inflate(4, 4);
        return r.Contains(p);
    }

    public void SetContent(PanelContent? c, bool animate = true)
    {
        if (Equals(c, Content) && _key is not null) return;
        var old = Content;
        Content = c;
        Fade(this, c?.Dimmed == true ? 0.55 : 1, animate ? 250 : 0);

        if (c is null)
        {
            RemoveElement(animate);
            _key = null;
            return;
        }
        if (c.AnimationKey == _key && c.Style == PanelContent.ContentStyle.Lyric && _scroll is not null)
        {
            _scroll.Update(c.Lines, animate);              // same song: lines scroll
            return;
        }
        if (c.AnimationKey == _key && old is not null && c.Style != PanelContent.ContentStyle.Lyric)
        {
            // Same title/status, other details (e.g. the next line arrived): swap without a cross-fade.
            animate = false;
        }
        RemoveElement(animate);
        _key = c.AnimationKey;
        var el = Build(c);
        _element = el;
        _contentHost.Children.Add(el);
        if (animate)
        {
            el.Opacity = 0;
            var move = new TranslateTransform(0, 8);
            el.RenderTransform = move;
            el.BeginAnimation(OpacityProperty, new DoubleAnimation(1, CrossFade) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, CrossFade) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        }
    }

    private void RemoveElement(bool animate)
    {
        if (_element is not { } el) return;
        _element = null;
        _scroll = null;
        if (!animate) { _contentHost.Children.Remove(el); return; }
        var move = new TranslateTransform(0, 0);
        el.RenderTransform = move;
        var fade = new DoubleAnimation(0, CrossFade);
        fade.Completed += (_, _) => _contentHost.Children.Remove(el);
        el.BeginAnimation(OpacityProperty, fade);
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-8, CrossFade));
    }

    private double Size => _settings.PanelFontSize;
    private HorizontalAlignment HAlign => _settings.PanelAlignment switch
    {
        PanelAlignment.Leading => HorizontalAlignment.Left,
        PanelAlignment.Trailing => HorizontalAlignment.Right,
        _ => HorizontalAlignment.Center,
    };
    private TextAlignment TAlign => _settings.PanelAlignment switch
    {
        PanelAlignment.Leading => TextAlignment.Left,
        PanelAlignment.Trailing => TextAlignment.Right,
        _ => TextAlignment.Center,
    };

    private FrameworkElement Build(PanelContent c)
    {
        switch (c.Style)
        {
            case PanelContent.ContentStyle.Lyric:
                var scroll = new ScrollingLyricsView(_settings);
                scroll.Update(c.Lines, animate: false);
                _scroll = scroll;
                return scroll;

            case PanelContent.ContentStyle.Title:
            {
                var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HAlign };
                stack.Children.Add(Text(c.Primary, Size * 0.85, _settings.PanelBold ? FontWeights.Bold : FontWeights.Medium, _settings.TextColor, 2));
                if (!string.IsNullOrEmpty(c.Secondary))
                    stack.Children.Add(Text(c.Secondary, Size * 0.55, FontWeights.Medium, _settings.SecondaryColor, 2, Size * 0.18));
                if (c.Next is { } n)
                    stack.Children.Add(Text(n, Size * 0.55, FontWeights.Normal, WithAlpha(_settings.SecondaryColor, 0.6), 1, Size * 0.18));
                return stack;
            }

            default:
            {
                var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HAlign };
                var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HAlign };
                row.Children.Add(new TextBlock
                {
                    Text = c.NeedsAction ? "" : "", FontFamily = (FontFamily)Application.Current.FindResource("IconFont"),
                    FontSize = Size * 0.55, Foreground = new SolidColorBrush(WithAlpha(_settings.TextColor, 0.9)),
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, Size * 0.3, 0),
                });
                row.Children.Add(Text(c.Primary, Size * 0.6, FontWeights.SemiBold, WithAlpha(_settings.TextColor, 0.9), 1));
                stack.Children.Add(row);
                if (c.Secondary is { } s)
                {
                    if (c.NeedsAction)
                    {
                        var b = new Button { Content = s, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, Size * 0.25, 0, 0), HorizontalAlignment = HAlign };
                        b.Click += (_, _) => _actions.OpenSoundSettings();
                        stack.Children.Add(b);
                    }
                    else
                    {
                        stack.Children.Add(Text(s, Size * 0.45, FontWeights.Normal, _settings.SecondaryColor, 2, Size * 0.18));
                    }
                }
                return stack;
            }
        }
    }

    private TextBlock Text(string text, double size, FontWeight weight, Color color, int maxLines, double top = 0) => new()
    {
        Text = text,
        FontFamily = _settings.FontFamily,
        FontSize = size,
        FontWeight = weight,
        Foreground = new SolidColorBrush(color),
        TextAlignment = TAlign,
        HorizontalAlignment = HAlign,
        TextWrapping = maxLines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxHeight = size * 1.35 * maxLines,
        Margin = new Thickness(0, top, 0, 0),
    };

    private static Color WithAlpha(Color c, double a) => Color.FromArgb((byte)(c.A * a), c.R, c.G, c.B);

    private static FrameworkElement ControlButton(string glyph, string tip, Action action)
    {
        var b = new Border
        {
            Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Margin = new Thickness(3, 0, 3, 0),
            Background = new SolidColorBrush(Color.FromArgb(0x73, 0, 0, 0)), Cursor = Cursors.Hand, ToolTip = tip,
            Child = new TextBlock
            {
                Text = glyph, FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = 11,
                FontWeight = FontWeights.Bold, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        b.MouseEnter += (_, _) => b.Background = new SolidColorBrush(Color.FromArgb(0xA6, 0, 0, 0));
        b.MouseLeave += (_, _) => b.Background = new SolidColorBrush(Color.FromArgb(0x73, 0, 0, 0));
        b.MouseLeftButtonDown += (_, e) => e.Handled = true;     // a click on a button never moves the panel
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; action(); };
        return b;
    }

    internal static void Fade(UIElement el, double to, int ms)
    {
        if (ms <= 0) { el.BeginAnimation(OpacityProperty, null); el.Opacity = to; return; }
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(to, new Duration(TimeSpan.FromMilliseconds(ms))) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
    }
}

/// <summary>
/// Karaoke-style scrolling (the Mac's ScrollingLyricsView): each line keeps its identity (its index in the song)
/// while its role changes, so on a line change the next line slides up and grows into the current slot, the old
/// line slides up and fades out, and a new next line fades in from below.
/// A line with a pronunciation (romanised Japanese / Korean / Chinese) reads as the pronunciation, large, with the
/// original script small above it, on every line (current and next alike).
/// </summary>
internal sealed class ScrollingLyricsView : Grid
{
    private const double SmallScale = 0.6;
    /// <summary>Original script above a pronunciation, relative to the font size.</summary>
    internal const double ScriptScale = 0.6;
    /// <summary>Line height relative to font size (fixed, so the layout maths matches what is drawn).</summary>
    internal const double LineHeight = 1.24;
    internal const double ScriptGap = 0.04;
    private static readonly Duration Move = new(TimeSpan.FromMilliseconds(500));
    private readonly AppSettings _settings;
    private readonly Dictionary<int, LineElement> _items = new();

    public ScrollingLyricsView(AppSettings settings)
    {
        _settings = settings;
        ClipToBounds = false;
    }

    private double Size => _settings.PanelFontSize;

    /// <summary>Half the full-size height of a line's block (script + pronunciation, or just the line).</summary>
    private double Half(PanelLine? line) => (line?.Pronunciation is null
        ? Size * LineHeight
        : Size * ScriptScale * LineHeight + Size * ScriptGap + Size * LineHeight) / 2;

    public void Update(IReadOnlyList<PanelLine> lines, bool animate)
    {
        var current = lines.FirstOrDefault(l => l.Role == PanelLine.LineRole.Current);
        var next = lines.FirstOrDefault(l => l.Role == PanelLine.LineRole.Next);
        // Vertical layout, relative to the current line's centre:
        var currentHalf = Half(current);
        var gap = Size * 0.28;
        var nextOffset = currentHalf + gap + Half(next) * SmallScale;
        // Centre the visible block (current line [+ next line]) in the panel.
        var bottom = next is not null ? nextOffset + Half(next) * SmallScale : currentHalf;
        var centreShift = (bottom - currentHalf) / 2;

        double Offset(PanelLine l) => (l.Role switch
        {
            PanelLine.LineRole.Previous => -(currentHalf + gap + Half(l) * SmallScale),
            PanelLine.LineRole.Next => nextOffset,
            _ => 0,
        }) - centreShift;

        var keep = lines.Select(l => l.Id).ToHashSet();
        foreach (var (id, gone) in _items.Where(kv => !keep.Contains(kv.Key)).ToList())
        {
            _items.Remove(id);
            if (!animate) { Children.Remove(gone); continue; }
            gone.AnimateTo(gone.CurrentY - nextOffset * 0.6, gone.CurrentScale, 0, Move, () => Children.Remove(gone));   // old line drifts away
        }

        foreach (var line in lines)
        {
            var isCurrent = line.Role == PanelLine.LineRole.Current;
            var targetY = Offset(line);
            var scale = isCurrent ? 1 : SmallScale;
            var opacity = line.Role switch { PanelLine.LineRole.Previous => 0.0, PanelLine.LineRole.Current => 1.0, _ => 0.75 };
            if (!_items.TryGetValue(line.Id, out var el))
            {
                el = new LineElement(_settings, line);
                _items[line.Id] = el;
                Children.Add(el);
                el.Place(animate ? targetY + nextOffset * 0.6 : targetY, scale, animate ? 0 : opacity);   // new next line rises in
            }
            el.SetLine(line);
            el.AnimateTo(targetY, scale, opacity, animate ? Move : new Duration(TimeSpan.Zero), null);
        }
    }

    /// <summary>One lyric line; with a pronunciation, the original script small on top and the pronunciation large below.</summary>
    private sealed class LineElement : StackPanel
    {
        private readonly AppSettings _settings;
        private readonly TextBlock _main;
        private readonly TextBlock? _script;
        private readonly bool _hasPronunciation;
        private readonly ScaleTransform _scale = new(1, 1);
        private readonly TranslateTransform _move = new();
        public double CurrentY => _move.Y;
        public double CurrentScale => _scale.ScaleX;

        public LineElement(AppSettings settings, PanelLine line)
        {
            _settings = settings;
            _hasPronunciation = line.Pronunciation is not null;
            var size = settings.PanelFontSize;
            var align = settings.PanelAlignment switch
            {
                PanelAlignment.Leading => HorizontalAlignment.Left,
                PanelAlignment.Trailing => HorizontalAlignment.Right,
                _ => HorizontalAlignment.Center,
            };
            VerticalAlignment = VerticalAlignment.Center;
            HorizontalAlignment = HorizontalAlignment.Stretch;
            RenderTransformOrigin = new Point(settings.PanelAlignment switch { PanelAlignment.Leading => 0, PanelAlignment.Trailing => 1, _ => 0.5 }, 0.5);
            RenderTransform = new TransformGroup { Children = { _scale, _move } };

            if (_hasPronunciation)
            {
                _script = Line(size * ScriptScale, FontWeights.Medium);
                _script.Foreground = new SolidColorBrush(settings.SecondaryColor);
                Children.Add(Fit(_script, align, new Thickness(0, 0, 0, size * ScriptGap)));
            }
            _main = Line(size, settings.PanelBold ? FontWeights.Bold : FontWeights.Medium);
            Children.Add(Fit(_main, align, new Thickness(0)));
            SetLine(line);
        }

        private TextBlock Line(double fontSize, FontWeight weight) => new()
        {
            FontFamily = _settings.FontFamily, FontSize = fontSize, FontWeight = weight, TextWrapping = TextWrapping.NoWrap,
            LineHeight = fontSize * LineHeight, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
        };

        // Long lines shrink to fit (like SwiftUI's minimumScaleFactor), never grow.
        private static Viewbox Fit(TextBlock t, HorizontalAlignment align, Thickness margin) => new()
        {
            Child = t, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = align, Margin = margin,
        };

        public void SetLine(PanelLine line)
        {
            _main.Text = _hasPronunciation ? line.Pronunciation ?? line.Text : line.Text;
            _main.Foreground = new SolidColorBrush(line.Role == PanelLine.LineRole.Current ? _settings.TextColor : _settings.SecondaryColor);
            if (_script is not null) _script.Text = line.Text;
        }

        public void Place(double y, double scale, double opacity)
        {
            _move.Y = y;
            _scale.ScaleX = _scale.ScaleY = scale;
            Opacity = opacity;
        }

        public void AnimateTo(double y, double scale, double opacity, Duration d, Action? done)
        {
            if (d.TimeSpan == TimeSpan.Zero)
            {
                _move.BeginAnimation(TranslateTransform.YProperty, null);
                _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                BeginAnimation(OpacityProperty, null);
                Place(y, scale, opacity);
                done?.Invoke();
                return;
            }
            IEasingFunction ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var moveAnim = new DoubleAnimation(y, d) { EasingFunction = ease };
            if (done is not null) moveAnim.Completed += (_, _) => done();
            _move.BeginAnimation(TranslateTransform.YProperty, moveAnim);
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(scale, d) { EasingFunction = ease });
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(scale, d) { EasingFunction = ease });
            BeginAnimation(OpacityProperty, new DoubleAnimation(opacity, d) { EasingFunction = ease });
        }
    }
}
