using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Platform;

namespace FileHub.UI.Common;

/// <summary>Keeps FileHub's windows and menus on the screen at any resolution and scaling: a window never opens larger than
/// its monitor's work area (in that monitor's DIPs) or off it, is fitted again when the displays change, and a menu is no
/// taller than the monitor it's on. The math is in Sizing.Screens.cs.</summary>
public static class ScreenFit
{
    private static readonly Dictionary<Window, Action> Shown = new();
    private static DispatcherTimer? _changed;
    private static bool _watching;

    /// <summary>One line in the constructor of every window that has a size (not those that place themselves). Test windows
    /// are sized but never moved: they're off-screen on purpose.</summary>
    public static void Attach(Window w)
    {
        (double MinW, double MinH, double MaxW, double MaxH)? own = null;   // the window's own limits
        void Size()
        {
            var (_, work, scale) = MonitorOf(new WindowInteropHelper(w).Handle);
            double maxW = work.Width / scale, maxH = work.Height / scale;
            var o = own ??= (w.MinWidth, w.MinHeight, w.MaxWidth, w.MaxHeight);
            w.MinWidth = Math.Min(o.MinW, maxW); w.MinHeight = Math.Min(o.MinH, maxH);
            // sized by its content: only a limit stops it (not for windows that maximize, which the limit would stop too)
            if (w.SizeToContent != SizeToContent.Manual && w.ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize)
            { w.MaxWidth = Math.Min(o.MaxW, maxW); w.MaxHeight = Math.Min(o.MaxH, maxH); }
            if (w.Width > maxW) w.Width = maxW;
            if (w.Height > maxH) w.Height = maxH;
        }
        void Move()
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (App.TestMode || w.WindowState != WindowState.Normal || !w.IsVisible || Mouse.LeftButton == MouseButtonState.Pressed
                || !Native.GetWindowRect(hwnd, out var r)) return;
            var (_, work, scale) = MonitorOf(hwnd);
            double frame = w.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip ? Sizing.Frame * scale : 0;
            var now = new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
            var fit = Sizing.Fit(now, Sizing.WithFrame(work, frame));
            if (fit.TopLeft != now.TopLeft) Native.MoveWindowTo(hwnd, fit.X, fit.Y);
        }
        // a resizable dialog sized by its content (a MaxHeight would stop maximizing it too): past the screen's height it
        // gets the screen's, and scrolls
        void Cap()
        {
            if (w.SizeToContent == SizeToContent.Manual || w.WindowState != WindowState.Normal) return;
            var (_, work, scale) = MonitorOf(new WindowInteropHelper(w).Handle);
            if (w.ActualHeight <= work.Height / scale) return;
            double width = Math.Min(w.ActualWidth, work.Width / scale);
            w.SizeToContent = SizeToContent.Manual;
            w.Width = width; w.Height = work.Height / scale;
        }
        void MoveSoon() => w.Dispatcher.BeginInvoke(Move, DispatcherPriority.Loaded);
        w.SourceInitialized += (_, _) =>
        {
            // a dialog as tall as its content scrolls when the screen is shorter, so its buttons can still be reached
            if (w.SizeToContent != SizeToContent.Manual && w.Content is UIElement c and not ScrollViewer)
            {
                w.Content = null;
                w.Content = new ScrollViewer { Content = c, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
            }
            Size();
            Shown[w] = () => { Size(); Move(); };
            Watch();
        };
        w.Loaded += (_, _) => { Cap(); MoveSoon(); };
        w.SizeChanged += (_, _) => { if (w.SizeToContent != SizeToContent.Manual && w.IsLoaded) { Cap(); MoveSoon(); } };   // a list of jobs growing
        w.Closed += (_, _) => Shown.Remove(w);
    }

    private static void Watch()
    {
        if (_watching) return;
        _watching = true;
        var ui = Application.Current.Dispatcher;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => ui.BeginInvoke(() =>
        {
            // after a moment: Windows is still moving and rescaling the windows when this arrives
            _changed ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) =>
            {
                _changed!.Stop();
                foreach (var (w, refit) in Shown.ToList())
                    if (w.IsVisible && w.WindowState == WindowState.Normal && !KeepsItsPlace(w)) refit();
            }, ui);
            _changed.Stop(); _changed.Start();
        });
    }

    /// <summary>Fullscreen, frameless viewer, tiles, and windows Windows has snapped stay exactly as they are.</summary>
    private static bool KeepsItsPlace(Window w)
    {
        if (w.WindowStyle == WindowStyle.None || w is Explorer.ExplorerWindow { KeepsItsPlace: true }) return true;
        try { return IsWindowArranged(new WindowInteropHelper(w).Handle); }
        catch (EntryPointNotFoundException) { return false; }
    }

    /// <summary>Puts a window that has its handle at a rect in pixels. Twice: the first move can bring it onto a monitor of
    /// another scaling, where Windows rescales it.</summary>
    public static void Place(Window w, Rect px)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        var state = w.WindowState;
        if (state == WindowState.Maximized) w.WindowState = WindowState.Normal;
        var r = new Native.RECT { Left = (int)Math.Round(px.Left), Top = (int)Math.Round(px.Top), Right = (int)Math.Round(px.Right), Bottom = (int)Math.Round(px.Bottom) };
        Native.SetWindowBounds(hwnd, r);
        Native.SetWindowBounds(hwnd, r);
        w.WindowState = state;
    }

    // ------------------------------------------------------------------ monitors (physical pixels)

    private static (Rect Bounds, Rect Work, double Scale) Of(System.Windows.Forms.Screen s, IntPtr monitor)
    {
        double scale = GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1;
        var b = s.Bounds; var a = s.WorkingArea;
        return (new Rect(b.X, b.Y, b.Width, b.Height), new Rect(a.X, a.Y, a.Width, a.Height), scale);
    }

    /// <summary>The monitor a window is on (the nearest one when it's off them all).</summary>
    public static (Rect Bounds, Rect Work, double Scale) MonitorOf(IntPtr hwnd) => Of(System.Windows.Forms.Screen.FromHandle(hwnd), MonitorFromWindow(hwnd, 2));

    /// <summary>Every monitor, the primary one first.</summary>
    public static List<(Rect Bounds, Rect Work, double Scale)> Monitors() => System.Windows.Forms.Screen.AllScreens.OrderByDescending(s => s.Primary)
        .Select(s => Of(s, MonitorFromPoint(new Native.POINT(s.Bounds.X + s.Bounds.Width / 2, s.Bounds.Y + s.Bounds.Height / 2), 2))).ToList();

    // ------------------------------------------------------------------ menus

    /// <summary>On a menu template's ScrollViewer: the tallest it may be, and never taller than its monitor.</summary>
    public static readonly DependencyProperty MenuCapProperty = DependencyProperty.RegisterAttached("MenuCap", typeof(double), typeof(ScreenFit),
        new PropertyMetadata(0.0, (d, _) => { if (d is ScrollViewer s) s.Loaded += (_, _) => CapMenu(s); }));
    public static void SetMenuCap(DependencyObject d, double v) => d.SetValue(MenuCapProperty, v);
    public static double GetMenuCap(DependencyObject d) => (double)d.GetValue(MenuCapProperty);

    private static void CapMenu(ScrollViewer menu)
    {
        Point at = Native.CursorScreen();
        var on = menu.TemplatedParent switch
        {
            ContextMenu { Placement: System.Windows.Controls.Primitives.PlacementMode.Mouse or System.Windows.Controls.Primitives.PlacementMode.MousePoint } => null,
            ContextMenu m => m.PlacementTarget as FrameworkElement,
            var item => item as FrameworkElement,
        };
        if (on != null && PresentationSource.FromVisual(on) != null) at = on.PointToScreen(new Point(on.ActualWidth / 2, on.ActualHeight / 2));
        var (_, work, scale) = Of(System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)at.X, (int)at.Y)), MonitorFromPoint(new Native.POINT((int)at.X, (int)at.Y), 2));
        menu.MaxHeight = Math.Min(GetMenuCap(menu), work.Height / scale - 24);   // 24: the menu's margin, padding and border
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Native.POINT pt, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hmon, int type, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowArranged(IntPtr hwnd);
}
