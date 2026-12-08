using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Sika.Core.Lyrics;

namespace Sika.App.Stage;

/// <summary>CSS-style cubic-bezier(x1, y1, x2, y2) timing curve (SwiftUI's Animation.timingCurve).</summary>
public sealed class CubicBezierEase : EasingFunctionBase
{
    private readonly double _x1, _y1, _x2, _y2;

    public CubicBezierEase(double x1, double y1, double x2, double y2)
    {
        (_x1, _y1, _x2, _y2) = (x1, y1, x2, y2);
        EasingMode = EasingMode.EaseIn;               // EaseIn = the curve as given
    }

    /// <summary>Line change: a gentle start (a little ease-in) and a long, smooth ease-out, no overshoot.</summary>
    public static CubicBezierEase LineChange => new(0.25, 0, 0.1, 1);
    /// <summary>Stands in for SwiftUI's critically damped springs (no overshoot, long settle).</summary>
    public static CubicBezierEase Spring => new(0.2, 0.85, 0.25, 1);
    public static CubicBezierEase EaseOut => new(0, 0, 0.58, 1);
    public static CubicBezierEase EaseInOut => new(0.42, 0, 0.58, 1);

    private static double Bezier(double s, double p1, double p2) =>
        3 * (1 - s) * (1 - s) * s * p1 + 3 * (1 - s) * s * s * p2 + s * s * s;

    protected override double EaseInCore(double t)
    {
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        double lo = 0, hi = 1, s = t;
        for (var i = 0; i < 30; i++)          // x(s) is monotonic for x1, x2 in [0, 1]
        {
            s = (lo + hi) / 2;
            if (Bezier(s, _x1, _x2) < t) lo = s; else hi = s;
        }
        return Bezier(s, _y1, _y2);
    }

    protected override Freezable CreateInstanceCore() => new CubicBezierEase(_x1, _y1, _x2, _y2);
}

/// <summary>
/// Every line of the song, stacked (the Mac's StageLyricsView); the current line sits at a fixed height (upper third
/// or middle) and the stack scrolls under it. Rows follow one after another (a short stagger), so a line change reads
/// as a wave. When the lyrics first appear, the rows rise / fade / zoom in from the first line down.
/// </summary>
public sealed class StageLyricsView : System.Windows.Controls.Panel
{
    /// <summary><c>--render-preview</c> only: start with the rows in place.</summary>
    public static bool StartRevealed;

    private sealed class Row
    {
        public required Border Outer;
        public required StackPanel Inner;
        public readonly TranslateTransform Move = new();
        public readonly ScaleTransform RevealScale = new(1, 1);
        public readonly TranslateTransform RevealOffset = new();
        public readonly ScaleTransform Scale = new(1, 1);
        public readonly BlurEffect Blur = new() { Radius = 0, RenderingBias = RenderingBias.Performance };
        public double? Y;
    }

    private readonly AppSettings _settings;
    private readonly IReadOnlyList<LyricLine> _lines;
    private readonly List<Row> _rows = [];
    /// <summary>The line being sung; null in the lead-in, while the first line is on screen but not sung yet.</summary>
    private int? _current;
    /// <summary>The line held at the current-line height: the current one, else the first line with words.</summary>
    private int _focus;
    private bool _animateScroll;
    private bool _revealed = StartRevealed;

    private double Size => _settings.StageFontSize;

    public StageLyricsView(IReadOnlyList<LyricLine> lines, int? current, int focus, AppSettings settings)
    {
        _lines = lines;
        _current = current;
        _focus = focus;
        _settings = settings;
        ClipToBounds = true;
        // Lines fade out towards the edges (and under the song title in the corner).
        OpacityMask = new LinearGradientBrush(new GradientStopCollection
        {
            new(Colors.Transparent, 0), new(Colors.Black, 0.16), new(Colors.Black, 0.86), new(Colors.Transparent, 1),
        }, new Point(0, 0), new Point(0, 1));
        Build();
        if (!_revealed && settings.StageIntro == StageIntro.None) _revealed = true;
        if (!_revealed) foreach (var r in _rows) SetRevealStart(r);
        Loaded += (_, _) =>
        {
            // After the first layout: the rows are measured, then they animate in from there.
            if (!_revealed) Dispatcher.BeginInvoke(Reveal, System.Windows.Threading.DispatcherPriority.Loaded);
        };
    }

    /// <summary>A new current line: the stack scrolls (a wave) and the rows change their look.</summary>
    public void SetCurrent(int? current, int focus)
    {
        if (current == _current && focus == _focus) return;
        var focusChanged = focus != _focus;
        _current = current;
        _focus = focus;
        if (focusChanged)
        {
            _animateScroll = true;
            InvalidateArrange();
        }
        ApplyRowStates(animate: true);
    }

    /// <summary>Appearance changed: rebuild the rows in place (no reveal).</summary>
    public void ApplySettings()
    {
        Build();
        InvalidateMeasure();
    }

    // MARK: Rows

    private void Build()
    {
        Children.Clear();
        _rows.Clear();
        var weight = _settings.StageBold ? FontWeights.Bold : FontWeights.SemiBold;
        var family = _settings.StageFontFamily;
        var brush = new SolidColorBrush(_settings.StageText);
        brush.Freeze();
        var (align, textAlign, originX) = Alignment(_settings.StageAlignment);
        for (var i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            var inner = new StackPanel { HorizontalAlignment = align };
            TextBlock Text(string s, double size, FontWeight w) => new()
            {
                Text = s, FontSize = size, FontWeight = w, FontFamily = family, Foreground = brush,
                TextWrapping = TextWrapping.Wrap, TextAlignment = textAlign, HorizontalAlignment = align,
            };
            if (_settings.StageShowPronunciation && line.Pronunciation is { } p)
            {
                var script = Text(line.Text, Size * 0.5, FontWeights.Medium);
                script.Opacity = 0.75;
                script.Margin = new Thickness(0, 0, 0, Size * 0.06);
                inner.Children.Add(script);
                inner.Children.Add(Text(p, Size, weight));
            }
            else
            {
                inner.Children.Add(Text(line.Text.Length == 0 ? "♪" : line.Text, Size, weight));
            }
            var row = new Row { Outer = new Border { Child = inner }, Inner = inner };
            inner.RenderTransform = row.Scale;
            inner.RenderTransformOrigin = new Point(originX, 0.5);
            if (_settings.StageBlurInactive) inner.Effect = row.Blur;
            row.Outer.RenderTransformOrigin = new Point(0.5, 0.5);
            row.Outer.RenderTransform = new TransformGroup { Children = { row.RevealScale, row.RevealOffset, row.Move } };
            _rows.Add(row);
            Children.Add(row.Outer);
        }
        ApplyRowStates(animate: false);
    }

    internal static (HorizontalAlignment, TextAlignment, double) Alignment(PanelAlignment a) => a switch
    {
        PanelAlignment.Center => (HorizontalAlignment.Center, TextAlignment.Center, 0.5),
        PanelAlignment.Trailing => (HorizontalAlignment.Right, TextAlignment.Right, 1.0),
        _ => (HorizontalAlignment.Left, TextAlignment.Left, 0.0),
    };

    private void ApplyRowStates(bool animate)
    {
        var inactive = _settings.StageInactiveOpacity;
        for (var i = 0; i < _rows.Count; i++)
        {
            var r = _rows[i];
            var isCurrent = i == _current;
            var distance = Math.Abs(i - _focus);
            var upcoming = _current is null && i == _focus;            // the first line, about to be sung
            var scale = isCurrent ? 1 : 0.96;
            var opacity = isCurrent ? 1 : upcoming ? Math.Min(1, inactive * 1.8) : inactive * (i < _focus ? 0.8 : 1);
            // WPF's blur radius spans about twice SwiftUI's for the same look.
            var blur = _settings.StageBlurInactive && !isCurrent && !upcoming ? Math.Min(distance, 4) * Math.Max(0.8, Size / 40) * 2 : 0;
            To(r.Scale, ScaleTransform.ScaleXProperty, scale, animate);
            To(r.Scale, ScaleTransform.ScaleYProperty, scale, animate);
            To(r.Inner, OpacityProperty, opacity, animate);
            To(r.Blur, BlurEffect.RadiusProperty, blur, animate);
        }
    }

    private static void To(IAnimatable target, DependencyProperty p, double value, bool animate)
    {
        if (!animate)
        {
            target.BeginAnimation(p, null);
            ((DependencyObject)target).SetValue(p, value);
            return;
        }
        target.BeginAnimation(p, new DoubleAnimation(value, TimeSpan.FromSeconds(0.35)) { EasingFunction = CubicBezierEase.LineChange });
    }

    // MARK: Layout

    private double RowWidth(double available)
    {
        var side = Math.Max(40, Size * 1.4);
        return Math.Max(100, Math.Min(available - side * 2, 1600));
    }

    protected override Size MeasureOverride(Size available)
    {
        var w = double.IsInfinity(available.Width) ? 800 : available.Width;
        var width = RowWidth(w);
        foreach (UIElement c in Children) c.Measure(new Size(width, double.PositiveInfinity));
        return new Size(double.IsInfinity(available.Width) ? 0 : available.Width, double.IsInfinity(available.Height) ? 0 : available.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (_rows.Count == 0) return final;
        var width = RowWidth(final.Width);
        var x = (final.Width - width) / 2;
        var spacing = Size * _settings.StageLineSpacing;
        var tops = new double[_rows.Count];
        var y = 0.0;
        for (var i = 0; i < _rows.Count; i++)
        {
            tops[i] = y;
            y += RowHeight(i) + spacing;
        }
        var focus = Math.Clamp(_focus, 0, _rows.Count - 1);
        var fraction = _settings.StageLinePosition == StageLinePosition.Upper ? 0.36 : 0.5;
        var scroll = final.Height * fraction - (tops[focus] + RowHeight(focus) / 2);
        for (var i = 0; i < _rows.Count; i++)
        {
            var r = _rows[i];
            r.Outer.Arrange(new Rect(x, 0, width, RowHeight(i)));
            var target = scroll + tops[i];
            if (r.Y == target) continue;
            if (_animateScroll && r.Y is not null)
            {
                // Lines from the current one down start moving a little later each: a wave, not a block.
                var delay = Math.Min(Math.Max(i - focus + 1, 0), 8) * 0.035;
                r.Move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(target, TimeSpan.FromSeconds(0.55))
                {
                    BeginTime = TimeSpan.FromSeconds(delay), EasingFunction = CubicBezierEase.LineChange,
                });
            }
            else
            {
                r.Move.BeginAnimation(TranslateTransform.YProperty, null);
                r.Move.Y = target;
            }
            r.Y = target;
        }
        _animateScroll = false;
        return final;
    }

    private double RowHeight(int i) => _rows[i].Outer.DesiredSize.Height is var h && h > 0 ? h : Size * 1.25;

    // MARK: Reveal

    private void SetRevealStart(Row r)
    {
        switch (_settings.StageIntro)
        {
            case StageIntro.Rise: r.Outer.Opacity = 0; r.RevealOffset.Y = Size * 2.2; break;
            case StageIntro.Fade: r.Outer.Opacity = 0; break;
            case StageIntro.Zoom:
                r.Outer.Opacity = 0; r.RevealScale.ScaleX = r.RevealScale.ScaleY = 0.82;
                r.Outer.Effect = new BlurEffect { Radius = 28, RenderingBias = RenderingBias.Performance };
                break;
        }
    }

    /// <summary>Rows from just above the current line downwards follow one another in.</summary>
    private void Reveal()
    {
        _revealed = true;
        var intro = _settings.StageIntro;
        for (var i = 0; i < _rows.Count; i++)
        {
            var r = _rows[i];
            var d = Math.Min(Math.Max(i - _focus + 1, 0), 10) * 0.07;
            var (begin, seconds, ease) = intro switch
            {
                StageIntro.Rise => (0.15 + d, 0.9, (IEasingFunction)CubicBezierEase.Spring),
                StageIntro.Fade => (0.1 + d * 0.7, 0.9, CubicBezierEase.EaseInOut),
                _ => (0.1 + d, 0.8, CubicBezierEase.Spring),
            };
            DoubleAnimation A(double to) => new(to, TimeSpan.FromSeconds(seconds)) { BeginTime = TimeSpan.FromSeconds(begin), EasingFunction = ease };
            r.Outer.BeginAnimation(OpacityProperty, A(1));
            r.RevealOffset.BeginAnimation(TranslateTransform.YProperty, A(0));
            r.RevealScale.BeginAnimation(ScaleTransform.ScaleXProperty, A(1));
            r.RevealScale.BeginAnimation(ScaleTransform.ScaleYProperty, A(1));
            if (r.Outer.Effect is BlurEffect b)
            {
                var blur = A(0);
                var outer = r.Outer;
                blur.Completed += (_, _) => outer.Effect = null;
                b.BeginAnimation(BlurEffect.RadiusProperty, blur);
            }
        }
    }
}
