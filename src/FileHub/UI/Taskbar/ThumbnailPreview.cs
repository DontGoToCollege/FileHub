using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Core.Settings;
using FileHub.Platform;
using FileHub.UI.Common;

namespace FileHub.UI.Taskbar;

/// <summary>
/// The live preview over a window button, as on Windows' taskbar: after a short hover, the window's title, a close
/// button and DWM's live thumbnail of it (DwmRegisterThumbnail: Windows draws the window's current image into this
/// one, nothing is copied). Click it to bring the window up. It never takes the foreground; moving from the button
/// onto it keeps it open. One instance, reused.
/// </summary>
public sealed class ThumbnailPreview : Window
{
    private static ThumbnailPreview? _one;
    private const double MaxW = 240, MaxH = 150, Pad = 8, TitleH = 26;

    private readonly StackPanel _tiles = new();
    private readonly List<IntPtr> _thumbs = new();
    private readonly DispatcherTimer _show, _hide;
    private IntPtr _me;
    private TaskItem? _pending;
    private TaskbarWindow? _bar;
    private FrameworkElement? _anchor;

    private ThumbnailPreview()
    {
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; ShowActivated = false;
        Topmost = !App.TestMode; UseLayoutRounding = true; Left = -20000; Top = 0;
        SetResourceReference(BackgroundProperty, "MenuBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        SetResourceReference(FontFamilyProperty, "UIFont");
        FontSize = 12;
        BorderThickness = new Thickness(1);
        SetResourceReference(BorderBrushProperty, "BorderBrush");
        Content = _tiles;
        _show = new DispatcherTimer(TimeSpan.FromMilliseconds(350), DispatcherPriority.Normal, (_, _) => { _show!.Stop(); if (_pending != null) Open(_pending); }, Dispatcher);
        _hide = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Normal, (_, _) => { _hide!.Stop(); if (!IsMouseOver) Dismiss(); }, Dispatcher);
        _show.Stop(); _hide.Stop();
        MouseEnter += (_, _) => _hide.Stop();
        MouseLeave += (_, _) => _hide.Start();
        SourceInitialized += (_, _) =>
        {
            _me = new WindowInteropHelper(this).Handle;
            long ex = Native.GetWindowLongPtr(_me, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(_me, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_NOACTIVATE | 0x80));   // never activates, no Alt+Tab entry
            int round = 2; Native.DwmSetWindowAttribute(_me, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
        };
    }

    /// <summary>The pointer came onto a window button: preview it after a short wait (at once if a preview is already up).</summary>
    public static void HoverStart(TaskbarWindow bar, FrameworkElement anchor, TaskItem item)
    {
        _one ??= new ThumbnailPreview();
        var p = _one;
        p._hide.Stop();
        p._bar = bar; p._anchor = anchor; p._pending = item;
        if (p.IsVisible) p.Open(item); else { p._show.Stop(); p._show.Start(); }
    }

    /// <summary>The pointer left the button: close soon, unless it moves onto the preview.</summary>
    public static void HoverEnd()
    {
        if (_one == null) return;
        _one._show.Stop();
        _one._pending = null;
        if (_one.IsVisible) _one._hide.Start();
    }

    public static void Dismiss()
    {
        if (_one == null) return;
        _one._show.Stop(); _one._hide.Stop(); _one._pending = null;
        _one.Unregister();
        KeyMark.Set(ref _one._mark, null);
        _one.Hide();
    }

    public static bool IsOpen => _one?.IsVisible == true;

    // the keys stay on the bar; it moves an outline over the previews here
    private readonly List<TaskItem> _shown = new();
    private KeyMark? _mark;

    public static void ShowForKeys(TaskbarWindow bar, FrameworkElement anchor, TaskItem item)
    {
        _one ??= new ThumbnailPreview();
        _one._show.Stop(); _one._hide.Stop();
        _one._bar = bar; _one._anchor = anchor; _one._pending = item;
        _one.Open(item);
    }

    public static int Count => IsOpen ? _one!._shown.Count : 0;
    public static TaskItem? At(int i) => i >= 0 && i < Count ? _one!._shown[i] : null;

    public static void Mark(int i)
    {
        if (At(i) == null) return;
        KeyMark.Set(ref _one!._mark, (UIElement)_one._tiles.Children[i]);
        if (App.TestMode) Log.Info($"Test preview on {i + 1} of {Count}: {At(i)!.Title}");
    }

    /// <summary>Shows the window, or each window of a grouped button (in a row, or a column on a side bar).</summary>
    private void Open(TaskItem item)
    {
        if (_bar == null || _anchor == null || !_anchor.IsVisible) return;
        if (!IsVisible) Show();
        Unregister();
        KeyMark.Set(ref _mark, null);
        _tiles.Children.Clear();
        _shown.Clear();
        _tiles.Orientation = _bar.Vertical ? Orientation.Vertical : Orientation.Horizontal;
        var areas = new List<(Border area, IntPtr thumb)>();
        var windows = item.Members ?? new[] { item };
        // smaller images when a group of windows wouldn't fit the bar's monitor side by side (or one above the other)
        var mon = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(_bar).Handle).Bounds;
        double barScale = VisualTreeHelper.GetDpi(_bar).DpiScaleX;
        var max = _bar.Vertical
            ? new Size(MaxW, Math.Clamp((mon.Height / barScale - 16) / windows.Count() - TitleH - 10, 20, MaxH))
            : new Size(Math.Clamp((mon.Width / barScale - 16) / windows.Count() - 16, 40, MaxW), MaxH);
        foreach (var w in windows) _tiles.Children.Add(Tile(w, max, areas));
        _shown.AddRange(windows);
        SizeToContent = SizeToContent.WidthAndHeight;
        UpdateLayout();
        Place(VisualTreeHelper.GetDpi(this).DpiScaleX);   // onto the bar's monitor first: the images are placed in its pixels
        UpdateLayout();
        double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
        foreach (var (area, thumb) in areas)
        {
            if (thumb == IntPtr.Zero) continue;
            var at = area.TranslatePoint(new Point(0, 0), this);
            var props = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = 0x1 | 0x4 | 0x8 | 0x10,   // RECTDESTINATION | OPACITY | VISIBLE | SOURCECLIENTAREAONLY
                rcDestination = new Native.RECT { Left = (int)(at.X * s), Top = (int)(at.Y * s), Right = (int)((at.X + area.Width) * s), Bottom = (int)((at.Y + area.Height) * s) },
                opacity = 255, fVisible = true, fSourceClientAreaOnly = false,
            };
            DwmUpdateThumbnailProperties(thumb, ref props);
        }
        Place(s);
    }

    /// <summary>One window's title, close button and live image (its icon when minimized: no image worth showing).</summary>
    private FrameworkElement Tile(TaskItem w, Size max, List<(Border, IntPtr)> areas)
    {
        var size = new Size(max.Width, max.Height * 0.6);
        IntPtr thumb = IntPtr.Zero;
        bool live = !TaskList.IsIconic(w.Hwnd) && DwmRegisterThumbnail(_me, w.Hwnd, out thumb) == 0;
        if (live)
        {
            _thumbs.Add(thumb);
            if (DwmQueryThumbnailSourceSize(thumb, out var src) == 0 && src.cx > 0 && src.cy > 0)
            {
                double k = Math.Min(Math.Min(max.Width / src.cx, max.Height / src.cy), 1);
                size = new Size(Math.Max(Math.Min(120, max.Width), src.cx * k), Math.Max(Math.Min(60, max.Height), src.cy * k));
            }
        }
        var area = new Border { Background = Brushes.Transparent, Cursor = Cursors.Hand, Width = size.Width, Height = size.Height };
        if (!live) area.Child = new Image { Width = 48, Height = 48, Source = w.Icon };
        area.MouseLeftButtonUp += (_, _) => { TaskList.Activate(w.Hwnd); Dismiss(); };
        areas.Add((area, live ? thumb : IntPtr.Zero));
        var close = new Button { Content = "\uE711", Width = 26, Height = 22, Focusable = false, ToolTip = "Close window" };
        close.SetResourceReference(StyleProperty, "IconButton");
        close.Click += (_, _) => { TaskList.Command(w.Hwnd, 0xF060); Dismiss(); };
        var icon = new Image { Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0), Source = w.Icon };
        var title = new TextBlock { Text = w.Title, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var head = new DockPanel { Height = TitleH, LastChildFill = true };
        DockPanel.SetDock(close, Dock.Right); DockPanel.SetDock(icon, Dock.Left);
        head.Children.Add(close); head.Children.Add(icon); head.Children.Add(title);
        var panel = new DockPanel { Margin = new Thickness(Pad - 4, 0, Pad - 4, Pad - 4), Width = size.Width };
        DockPanel.SetDock(head, Dock.Top);
        panel.Children.Add(head); panel.Children.Add(area);
        // the window under the pointer is lit up, as on Windows 11, so it's clear which one a click goes to
        var tile = new Border { Child = panel, Margin = new Thickness(4, 2, 4, 4), CornerRadius = new CornerRadius(6), Background = Brushes.Transparent };
        tile.MouseEnter += (_, _) => tile.SetResourceReference(Border.BackgroundProperty, "HoverBrush");
        tile.MouseLeave += (_, _) => tile.Background = Brushes.Transparent;
        return tile;
    }

    /// <summary>Beside the button, on the side away from the bar's edge, kept on the monitor.</summary>
    private void Place(double s)
    {
        var bar = _bar!;
        var tl = _anchor!.PointToScreen(new Point(0, 0));
        var br = _anchor.PointToScreen(new Point(_anchor.ActualWidth, _anchor.ActualHeight));
        double w = ActualWidth * s, h = ActualHeight * s, gap = 6;
        Native.GetWindowRect(new WindowInteropHelper(bar).Handle, out var b);
        var mon = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(bar).Handle).Bounds;
        double x, y;
        switch (bar.Edge)
        {
            case TaskbarEdge.Top: x = (tl.X + br.X - w) / 2; y = b.Bottom + gap; break;
            case TaskbarEdge.Left: x = b.Right + gap; y = (tl.Y + br.Y - h) / 2; break;
            case TaskbarEdge.Right: x = b.Left - gap - w; y = (tl.Y + br.Y - h) / 2; break;
            default: x = (tl.X + br.X - w) / 2; y = b.Top - gap - h; break;
        }
        if (!App.TestMode)
        {
            x = Sizing.Keep(x, w, mon.Left + gap, mon.Right - gap);
            y = Sizing.Keep(y, h, mon.Top + gap, mon.Bottom - gap);
        }
        Native.MoveWindowTo(_me, x, y);
    }

    private void Unregister()
    {
        foreach (var t in _thumbs) DwmUnregisterThumbnail(t);
        _thumbs.Clear();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_THUMBNAIL_PROPERTIES
    {
        public uint dwFlags;
        public Native.RECT rcDestination, rcSource;
        public byte opacity;
        [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
        [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
    }
    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumb);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref DWM_THUMBNAIL_PROPERTIES props);
    [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out Native.SIZE size);
}
