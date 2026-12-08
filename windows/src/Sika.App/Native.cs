using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Sika.App;

/// <summary>Win32 calls the panel needs and WPF doesn't expose.</summary>
internal static partial class Native
{
    private const int GWL_EXSTYLE = -20;
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_LAYERED = 0x00080000;
    public const int WS_EX_NOACTIVATE = 0x08000000;

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(nint hWnd, int nIndex, nint value);

    public static void SetExStyle(Window w, int add, int remove)
    {
        var h = new WindowInteropHelper(w).Handle;
        if (h == 0) return;
        var style = (int)GetWindowLongPtr(h, GWL_EXSTYLE);
        SetWindowLongPtr(h, GWL_EXSTYLE, (style | add) & ~remove);
    }

    // MARK: Blur behind (SetWindowCompositionAttribute)

    // Windows 11's documented backdrops (Mica / Acrylic via DWMWA_SYSTEMBACKDROP_TYPE) turn into a flat colour
    // whenever the window is inactive, and the panel is never active. The older accent-policy blur keeps
    // blurring, works with WPF's per-pixel-transparent windows, and is what most overlay apps use.
    private enum AccentState { Disabled = 0, EnableBlurBehind = 3 }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public AccentState AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;      // WCA_ACCENT_POLICY = 19
        public nint Data;
        public int SizeOfData;
    }

    [LibraryImport("user32.dll")]
    private static partial int SetWindowCompositionAttribute(nint hwnd, ref WindowCompositionAttributeData data);

    public static unsafe void SetBlurBehind(Window w, bool on)
    {
        var h = new WindowInteropHelper(w).Handle;
        if (h == 0) return;
        var accent = new AccentPolicy { AccentState = on ? AccentState.EnableBlurBehind : AccentState.Disabled };
        var data = new WindowCompositionAttributeData { Attribute = 19, Data = (nint)(&accent), SizeOfData = sizeof(AccentPolicy) };
        try { SetWindowCompositionAttribute(h, ref data); }
        catch (EntryPointNotFoundException) { }
    }

    // MARK: Rounded window region (clips the blur to the panel's rounded corners)

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);

    [LibraryImport("user32.dll")]
    private static partial int SetWindowRgn(nint hWnd, nint hRgn, [MarshalAs(UnmanagedType.Bool)] bool redraw);

    public static void SetRoundedRegion(Window w, double radiusDip, bool on)
    {
        var h = new WindowInteropHelper(w).Handle;
        if (h == 0) return;
        if (!on) { SetWindowRgn(h, 0, true); return; }
        var dpi = VisualTreeHelper.GetDpi(w);
        var width = (int)Math.Round(w.ActualWidth * dpi.DpiScaleX);
        var height = (int)Math.Round(w.ActualHeight * dpi.DpiScaleY);
        var r = (int)Math.Round(radiusDip * 2 * dpi.DpiScaleX);
        var rgn = CreateRoundRectRgn(0, 0, width + 1, height + 1, r, r);
        SetWindowRgn(h, rgn, true);       // the system owns rgn from here
    }

    // MARK: Screen capture (for --screenshot)

    [LibraryImport("user32.dll")] private static partial nint GetDC(nint hWnd);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint hWnd, nint hDC);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint hdc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleBitmap(nint hdc, int w, int h);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint hdc, nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BitBlt(nint dst, int x, int y, int w, int h, nint src, int sx, int sy, int rop);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint hdc);
    [LibraryImport("user32.dll")] private static partial int GetSystemMetrics(int index);

    /// <summary>The whole virtual screen (all monitors) in physical pixels, and its origin.</summary>
    public static (BitmapSource Image, int Left, int Top) CaptureScreen()
    {
        int x = GetSystemMetrics(76), y = GetSystemMetrics(77), w = GetSystemMetrics(78), h = GetSystemMetrics(79);
        var screen = GetDC(0);
        var mem = CreateCompatibleDC(screen);
        var bmp = CreateCompatibleBitmap(screen, w, h);
        var old = SelectObject(mem, bmp);
        BitBlt(mem, 0, 0, w, h, screen, x, y, 0x00CC0020 | 0x40000000);   // SRCCOPY | CAPTUREBLT (layered windows too)
        SelectObject(mem, old);
        var src = Imaging.CreateBitmapSourceFromHBitmap(bmp, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        src.Freeze();
        DeleteObject(bmp);
        DeleteDC(mem);
        ReleaseDC(0, screen);
        return (src, x, y);
    }

    // MARK: Taskbar theme

    /// <summary>True when the taskbar is light (tray icons should be dark).</summary>
    public static bool TaskbarIsLight()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("SystemUsesLightTheme") is int v && v == 1;
    }

    // MARK: Monitors

    [StructLayout(LayoutKind.Sequential)]
    private struct RectInt { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public RectInt Monitor, Work; public uint Flags; }

    [LibraryImport("user32.dll")] private static partial nint MonitorFromWindow(nint hwnd, uint flags);
    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    /// <summary>The whole screen the window is on (taskbar included), in the window's device-independent pixels.</summary>
    public static Rect? MonitorBounds(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == 0) return null;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */), ref info)) return null;
        var dpi = VisualTreeHelper.GetDpi(w);
        var r = info.Monitor;
        return new Rect(r.Left / dpi.DpiScaleX, r.Top / dpi.DpiScaleY, (r.Right - r.Left) / dpi.DpiScaleX, (r.Bottom - r.Top) / dpi.DpiScaleY);
    }
}
