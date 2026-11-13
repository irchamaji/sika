using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Sika.Core.Playback;

namespace Sika.App.Panel;

/// <summary>
/// The floating lyrics panel (the Mac's NSPanel): borderless, always on top, never takes focus, no taskbar button,
/// not in Alt-Tab. Drag anywhere to move, drag an edge or the bottom-right corner to resize; position and size are
/// remembered. Optional click-through. Fades in and out; hides while music is paused (setting).
/// </summary>
public sealed class LyricsPanelWindow : Window
{
    private const double Band = 7;        // resize edge thickness
    private const double Corner = 22;     // bigger target at the bottom-right grip
    private const double DefaultWidth = 760, DefaultHeight = 150;

    [Flags] private enum Edges { None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8 }

    private readonly AppSettings _settings;
    public LyricsPanelView View { get; }
    private bool _shown;
    private Edges _drag;
    private Rect _startRect;
    private Point _startMouse;

    public LyricsPanelWindow(AppSettings settings, PanelActions actions)
    {
        _settings = settings;
        Title = "Sika Lyrics";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        MinWidth = 280;
        MinHeight = 64;
        View = new LyricsPanelView(settings, actions);
        Content = View;
        RestoreBounds_();

        SourceInitialized += (_, _) => ApplyWindowStyles();
        SizeChanged += (_, _) => { if (_settings.PanelBackground == PanelBackground.Blur) Native.SetRoundedRegion(this, LyricsPanelView.CornerRadius, true); };
        MouseEnter += (_, _) => View.SetHovering(true);
        MouseLeave += (_, _) => { View.SetHovering(false); if (_drag == Edges.None) Cursor = null; };
    }

    public void ApplySettings()
    {
        ApplyWindowStyles();
        View.ApplySettings();
        RefreshVisibility();
    }

    public void Update(PanelContent? content)
    {
        View.SetContent(content);
        RefreshVisibility();
    }

    private void ApplyWindowStyles()
    {
        var clickThrough = _settings.PanelClickThrough ? Native.WS_EX_TRANSPARENT : 0;
        Native.SetExStyle(this, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | clickThrough,
                          _settings.PanelClickThrough ? 0 : Native.WS_EX_TRANSPARENT);
        var blur = _settings.PanelBackground == PanelBackground.Blur;
        Native.SetBlurBehind(this, blur);
        Native.SetRoundedRegion(this, LyricsPanelView.CornerRadius, blur);
    }

    private void RefreshVisibility()
    {
        var c = View.Content;
        var hiddenForPause = _settings.PanelHideWhenPaused && c?.Dimmed == true && c.Style != PanelContent.ContentStyle.Status;
        SetShown(_settings.PanelVisible && c is not null && !hiddenForPause);
    }

    private void SetShown(bool on)
    {
        if (on == _shown) return;
        _shown = on;
        if (on)
        {
            Opacity = 0;
            if (!IsVisible) Show();
            BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(250)));
        }
        else
        {
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(400));
            fade.Completed += (_, _) => { if (!_shown) Hide(); };
            BeginAnimation(OpacityProperty, fade);
        }
    }

    // MARK: Position and size

    private void RestoreBounds_()
    {
        var b = _settings.PanelBounds;
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                              SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (b is { Length: 4 } && b[2] >= MinWidth && b[3] >= MinHeight && screen.IntersectsWith(new Rect(b[0], b[1], b[2], b[3])))
        {
            Left = b[0]; Top = b[1]; Width = b[2]; Height = b[3];
            return;
        }
        // Default: bottom centre of the primary screen's work area.
        var work = SystemParameters.WorkArea;
        Width = DefaultWidth;
        Height = DefaultHeight;
        Left = work.Left + (work.Width - DefaultWidth) / 2;
        Top = work.Bottom - 80 - DefaultHeight;
    }

    private void SaveBounds()
    {
        _settings.PanelBounds = [Math.Round(Left), Math.Round(Top), Math.Round(Width), Math.Round(Height)];
        _settings.SaveBounds();
    }

    // MARK: Mouse: move and resize (borderless windows get no resize edges)

    private Edges EdgesAt(Point p)
    {
        var e = Edges.None;
        if (p.X <= Band) e |= Edges.Left;
        if (p.X >= ActualWidth - Band) e |= Edges.Right;
        if (p.Y <= Band) e |= Edges.Top;
        if (p.Y >= ActualHeight - Band) e |= Edges.Bottom;
        if (p.X >= ActualWidth - Corner && p.Y >= ActualHeight - Corner) e = Edges.Right | Edges.Bottom;
        return e;
    }

    private static Cursor? CursorFor(Edges e) => e switch
    {
        Edges.Left or Edges.Right => Cursors.SizeWE,
        Edges.Top or Edges.Bottom => Cursors.SizeNS,
        Edges.Left | Edges.Top or Edges.Right | Edges.Bottom => Cursors.SizeNWSE,
        Edges.Right | Edges.Top or Edges.Left | Edges.Bottom => Cursors.SizeNESW,
        _ => null,
    };

    private Point ScreenPoint(MouseEventArgs e)
    {
        var device = PointToScreen(e.GetPosition(this));
        return PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice.Transform(device) ?? device;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.Handled) return;
        var p = e.GetPosition(this);
        var edges = EdgesAt(p);
        if (edges == Edges.None)
        {
            if (View.IsOverButton(e.GetPosition(View))) return;     // let the button have it
            try { DragMove(); } catch (InvalidOperationException) { }
            SaveBounds();
            e.Handled = true;
            return;
        }
        _drag = edges;
        _startRect = new Rect(Left, Top, Width, Height);
        _startMouse = ScreenPoint(e);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag == Edges.None)
        {
            Cursor = CursorFor(EdgesAt(e.GetPosition(this)));
            return;
        }
        var now = ScreenPoint(e);
        double dx = now.X - _startMouse.X, dy = now.Y - _startMouse.Y;
        var r = _startRect;
        if (_drag.HasFlag(Edges.Right)) r.Width = Math.Max(MinWidth, _startRect.Width + dx);
        if (_drag.HasFlag(Edges.Left))
        {
            r.Width = Math.Max(MinWidth, _startRect.Width - dx);
            r.X = _startRect.Right - r.Width;
        }
        if (_drag.HasFlag(Edges.Bottom)) r.Height = Math.Max(MinHeight, _startRect.Height + dy);
        if (_drag.HasFlag(Edges.Top))
        {
            r.Height = Math.Max(MinHeight, _startRect.Height - dy);
            r.Y = _startRect.Bottom - r.Height;
        }
        Left = r.X; Top = r.Y; Width = r.Width; Height = r.Height;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_drag == Edges.None) return;
        _drag = Edges.None;
        ReleaseMouseCapture();
        SaveBounds();
    }
}
