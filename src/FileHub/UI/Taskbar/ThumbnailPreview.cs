using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Core.Settings;
using FileHub.Platform;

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

    private readonly TextBlock _title = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Image _icon = new() { Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0) };
    private readonly Border _area = new() { Background = Brushes.Transparent, Cursor = Cursors.Hand };
    private readonly Image _bigIcon = new() { Width = 48, Height = 48 };
    private readonly DispatcherTimer _show, _hide;
    private IntPtr _thumb, _me;
    private TaskItem? _item, _pending;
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
        var close = new Button { Content = "", Width = 26, Height = 22, Focusable = false, ToolTip = "Close window" };
        close.SetResourceReference(StyleProperty, "IconButton");
        close.Click += (_, _) => { if (_item != null) TaskList.Command(_item.Hwnd, 0xF060); Dismiss(); };
        var head = new DockPanel { Height = TitleH, LastChildFill = true };
        DockPanel.SetDock(close, Dock.Right); DockPanel.SetDock(_icon, Dock.Left);
        head.Children.Add(close); head.Children.Add(_icon); head.Children.Add(_title);
        _area.Child = _bigIcon;
        _area.MouseLeftButtonUp += (_, _) => { if (_item != null) TaskList.Activate(_item.Hwnd); Dismiss(); };
        var root = new DockPanel { Margin = new Thickness(Pad, 2, Pad, Pad) };
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head); root.Children.Add(_area);
        Content = root;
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
        _one.Hide();
    }

    public static bool IsOpen => _one?.IsVisible == true;

    private void Open(TaskItem item)
    {
        if (_bar == null || _anchor == null || !_anchor.IsVisible) return;
        _item = item;
        _title.Text = item.Title;
        _icon.Source = item.Icon;
        _bigIcon.Source = item.Icon;
        if (!IsVisible) Show();
        Unregister();
        // the window's size scaled into MaxW x MaxH; a minimized window has no image worth showing (just its icon)
        var size = new Size(MaxW, MaxH * 0.6);
        bool live = !TaskList.IsIconic(item.Hwnd) && DwmRegisterThumbnail(_me, item.Hwnd, out _thumb) == 0;
        if (live && DwmQueryThumbnailSourceSize(_thumb, out var src) == 0 && src.cx > 0 && src.cy > 0)
        {
            double k = Math.Min(MaxW / src.cx, MaxH / src.cy);
            k = Math.Min(k, 1);
            size = new Size(Math.Max(120, src.cx * k), Math.Max(60, src.cy * k));
        }
        _bigIcon.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
        _area.Width = size.Width; _area.Height = size.Height;
        SizeToContent = SizeToContent.WidthAndHeight;
        UpdateLayout();
        double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (live)
        {
            var at = _area.TranslatePoint(new Point(0, 0), this);
            var props = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = 0x1 | 0x4 | 0x8 | 0x10,   // RECTDESTINATION | OPACITY | VISIBLE | SOURCECLIENTAREAONLY
                rcDestination = new Native.RECT { Left = (int)(at.X * s), Top = (int)(at.Y * s), Right = (int)((at.X + size.Width) * s), Bottom = (int)((at.Y + size.Height) * s) },
                opacity = 255, fVisible = true, fSourceClientAreaOnly = false,
            };
            DwmUpdateThumbnailProperties(_thumb, ref props);
        }
        Place(s);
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
            x = Math.Clamp(x, mon.Left + gap, mon.Right - w - gap);
            y = Math.Clamp(y, mon.Top + gap, mon.Bottom - h - gap);
        }
        Native.MoveWindowTo(_me, x, y);
    }

    private void Unregister()
    {
        if (_thumb != IntPtr.Zero) { DwmUnregisterThumbnail(_thumb); _thumb = IntPtr.Zero; }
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
