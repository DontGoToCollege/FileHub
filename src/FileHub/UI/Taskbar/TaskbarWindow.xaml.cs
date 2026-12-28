using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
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
using Screen = System.Windows.Forms.Screen;

namespace FileHub.UI.Taskbar;

/// <summary>
/// One monitor's FileHub taskbar: Start, a button per window on this monitor, tray, system icons, clock. Never
/// activates (WS_EX_NOACTIVATE), so the window that was active stays active and a click on its button minimizes it;
/// menus make it foreground first so they close on a click elsewhere. Placed in physical pixels with SetWindowPos;
/// registered as an appbar (reserves its strip of the work area) unless it auto-hides.
/// </summary>
public partial class TaskbarWindow : Window
{
    public string Device { get; private set; }
    public IntPtr Monitor { get; private set; }
    public bool IsPrimary { get; private set; }
    public ObservableCollection<TaskItem> MyTasks { get; } = new();
    public bool Vertical => Edge is TaskbarEdge.Left or TaskbarEdge.Right;
    public TaskbarEdge Edge => Mon.Edge;
    public bool IsRevealed => !_hidden;
    internal bool MenuOpen;
    internal bool Dragging;

    public static readonly DependencyProperty IconSizeProperty = DependencyProperty.Register(nameof(IconSize), typeof(double), typeof(TaskbarWindow), new PropertyMetadata(24.0));
    public static readonly DependencyProperty LabelVisibilityProperty = DependencyProperty.Register(nameof(LabelVisibility), typeof(Visibility), typeof(TaskbarWindow), new PropertyMetadata(Visibility.Visible));
    public double IconSize { get => (double)GetValue(IconSizeProperty); set => SetValue(IconSizeProperty, value); }
    public Visibility LabelVisibility { get => (Visibility)GetValue(LabelVisibilityProperty); set => SetValue(LabelVisibilityProperty, value); }

    private static TaskbarSettings S => AppSettings.Current.Taskbar;
    /// <summary>Thinner than this squashes the clock and icons (the resize grip takes 6 of it while unlocked).</summary>
    public const int MinBarWidth = 40, MinBarHeight = 40;

    /// <summary>A window button's length along the bar (icons-only width at the bottom, row height on a side); grows with the icons.</summary>
    public double ButtonLength { get; private set; } = 52;

    /// <summary>How much wider an icons-only side bar is than the bar's size (its height at the bottom): room for two
    /// columns of tray icons, so one size suits both, as Windows 10's side taskbar is wider than its bottom one.</summary>
    public const int SideExtra = 18;

    /// <summary>How thick this bar is. Icons-only bars share one size (a side bar SideExtra wider); with titles a side
    /// bar keeps its own, wider width.</summary>
    private int Thickness
    {
        get => !Vertical ? Mon.Height : S.ButtonStyle != TaskButtonStyle.IconOnly ? Mon.Width : Mon.Height + SideExtra;
        set
        {
            if (!Vertical) Mon.Height = Math.Clamp(value, MinBarHeight, 200);
            else if (S.ButtonStyle != TaskButtonStyle.IconOnly) Mon.Width = Math.Clamp(value, MinBarWidth, 600);
            else Mon.Height = Math.Clamp(value - SideExtra, MinBarHeight, 200);
        }
    }

    /// <summary>A side bar too narrow for "2:39 PM" over "12/11/2026" shows "2:39" over "12/11" (shrunk to fit if need be).</summary>
    private bool CompactClock => Vertical && Thickness < 76;
    private TaskbarMonitorSettings Mon => S.For(Device);
    private IntPtr _hwnd;
    private bool _hidden, _appbar, _coveredByFullscreen;
    private Native.RECT _lastRect, _lastAppbarRect;
    private readonly uint _abMsg = RegisterWindowMessageW("FileHub.AppBar");
    private readonly DispatcherTimer _clock, _hideTimer;
    private int _awayTicks;
    private double _traySlot = 28, _trayIcon = 16;
    private readonly Dictionary<string, FrameworkElement> _trayViews = new();
    private static int _testIndex;
    private readonly int _testSlot;

    public TaskbarWindow(string device)
    {
        Device = device;
        InitializeComponent();
        _testSlot = _testIndex++;
        Tasks.ItemsSource = MyTasks;
        _clock = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
        _clock.Tick += (_, _) => UpdateClock();
        _hideTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Normal, (_, _) => CheckHide(), Dispatcher);
        _hideTimer.Stop();
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_NOACTIVATE | 0x80));   // + WS_EX_TOOLWINDOW: no Alt+Tab entry
            HwndSource.FromHwnd(_hwnd).AddHook(WndProc);
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Place, DispatcherPriority.Loaded);
        MouseMove += (_, _) => { if (_hidden) Reveal(); };
        AllowDrop = true;
        DragEnter += (_, _) => { if (_hidden) Reveal(); };
        Root.MouseRightButtonUp += (_, e) => { if (!e.Handled) { e.Handled = true; ShowBarMenu(); } };
        Root.PreviewMouseLeftButtonDown += Root_MouseDown;
        Root.PreviewMouseMove += Root_MouseMove;
        Root.PreviewMouseLeftButtonUp += Root_MouseUp;
        TrayView.AcceptDrops(TrayPanel, onBar: true);
        TrayChevron.AllowDrop = true;
        // a tray icon held over ^ opens it, to be dropped among the hidden ones (as on Windows 11)
        TrayChevron.DragEnter += (_, e) => { if (e.Data.GetDataPresent(TrayView.DragFormat) && Flyout.Current<TrayOverflowFlyout>() == null) Flyout.Toggle<TrayOverflowFlyout>(this, TrayChevron); };
        TrayChevron.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(TrayView.DragFormat) ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; };
        TrayChevron.Drop += (_, e) => { if (e.Data.GetData(TrayView.DragFormat) is string exe) { TaskbarManager.MoveTrayIcon(exe, null, false); AppSettings.Current.Save(); } };
        // a tray icon let go anywhere else on the bar goes on the bar (its tray may be empty, with nothing to aim at)
        Root.AllowDrop = true;
        Root.DragOver += (_, e) =>
        {
            if (e.Handled || e.Data.GetData(TrayView.DragFormat) is not string exe) return;
            e.Effects = DragDropEffects.Move; e.Handled = true;
            if (!TaskbarManager.TrayItems().Any(i => TaskbarManager.OnBar(i) && string.Equals(TaskbarManager.ExeName(i), exe, StringComparison.OrdinalIgnoreCase)))
                TaskbarManager.MoveTrayIcon(exe, null, true);
        };
        Root.Drop += (_, e) => { if (!e.Handled && e.Data.GetData(TrayView.DragFormat) is string exe) { e.Handled = true; TaskbarManager.MoveTrayIcon(exe, null, true); } };
        Tasks.AllowDrop = true;
        Tasks.Background = Brushes.Transparent;
        Tasks.DragOver += Tasks_DragOver;
        Tasks.Drop += Tasks_Drop;
        Closed += (_, _) => { AppBar(false); _clock.Stop(); _hideTimer.Stop(); };
        // looked at a moment later: a pop-up of the bar's own takes the front before it counts as open
        Deactivated += (_, _) => Dispatcher.BeginInvoke(LostKeys, DispatcherPriority.Background);
    }

    // ------------------------------------------------------------------ settings and layout

    /// <summary>Re-reads the settings: layout, orientation, which parts show, clock format; then places the bar.</summary>
    public void ApplySettings(Screen screen, bool primary)
    {
        Device = screen.DeviceName;
        IsPrimary = primary;
        var s = S;
        bool v = Vertical;
        Mon.Width = Math.Max(Mon.Width, MinBarWidth); Mon.Height = Math.Max(Mon.Height, MinBarHeight);
        StartClock();   // compact or not depends on the size
        // icons grow slowly with the bar's size (the same on a side bar as at the bottom): 24 up to 48, then 2 more per 8
        // (32 at 80), capped at 40 as windows give 32-px icons
        IconSize = Math.Clamp(24 + Math.Floor(Math.Max(0, (v && s.ButtonStyle != TaskButtonStyle.IconOnly ? 40 : Mon.Height) - 48) / 8.0) * 2, 16, 40);
        ButtonLength = IconSize + (v ? 16 : 28);
        _trayIcon = Math.Max(16, Math.Round(IconSize * 2 / 3));
        _traySlot = _trayIcon + 12;   // two columns fit an icons-only side bar (SideExtra)
        LabelVisibility = s.ButtonStyle == TaskButtonStyle.IconOnly ? Visibility.Collapsed : Visibility.Visible;
        var near = v ? Dock.Top : Dock.Left;
        var far = v ? Dock.Bottom : Dock.Right;
        DockPanel.SetDock(StartButton, near);
        foreach (UIElement e in new UIElement[] { DesktopButton, ClockButton, TrayPanel, TrayChevron }) DockPanel.SetDock(e, far);
        DockPanel.SetDock(Grip, Edge switch { TaskbarEdge.Bottom => Dock.Top, TaskbarEdge.Top => Dock.Bottom, TaskbarEdge.Left => Dock.Right, _ => Dock.Left });
        Grip.Width = v ? 6 : double.NaN; Grip.Height = v ? double.NaN : 6;
        Grip.Cursor = v ? Cursors.SizeWE : Cursors.SizeNS;
        Grip.Visibility = s.Locked ? Visibility.Collapsed : Visibility.Visible;
        // Start is one button wide and its logo follows the icon size, so it lines up with the window buttons at any bar size
        StartButton.Width = v ? double.NaN : s.ButtonStyle == TaskButtonStyle.IconOnly ? ButtonLength : Math.Max(44, IconSize + 20); StartButton.Height = v ? ButtonLength : double.NaN;
        DrawStartLogo(IconSize - 4);
        DesktopButton.Width = v ? double.NaN : 8; DesktopButton.Height = v ? 8 : double.NaN;
        DesktopButton.BorderThickness = v ? new Thickness(0, 1, 0, 0) : new Thickness(1, 0, 0, 0);
        DesktopButton.Visibility = s.ShowDesktopButton ? Visibility.Visible : Visibility.Collapsed;
        TrayPanel.MaxWidth = v ? Math.Max(24, Thickness - 8) : double.PositiveInfinity;   // as many columns as fit
        ClockButton.Padding = v ? new Thickness(2, 4, 2, 4) : new Thickness(8, 0, 8, 0);
        TrayChevron.Height = v ? _traySlot : double.NaN;   // a full-width row on a side bar, not a sliver
        TrayChevron.MinWidth = v ? 0 : 28;
        ChevronGlyph.Text = Edge switch { TaskbarEdge.Top => "", TaskbarEdge.Left => "", TaskbarEdge.Right => "", _ => "" };
        bool tray = primary || s.TrayOnAllMonitors;
        TrayPanel.Visibility = TrayChevron.Visibility = tray ? Visibility.Visible : Visibility.Collapsed;
        TrayPanel.Children.Clear(); _trayViews.Clear();   // made again at this size
        RefreshTray();
        StartClock();
        (VisualTreeHelper.GetChildrenCount(Tasks) > 0 ? FindPanel(Tasks) : null)?.InvalidateMeasure();
        if (s.AutoHide) { if (!_hidden) { _awayTicks = 0; _hideTimer.Start(); } }
        else { _hidden = false; Root.Visibility = Visibility.Visible; _hideTimer.Stop(); }
        Place();
        Remark();
    }

    /// <summary>Four squares with a 2-pixel gap, sized in whole pixels: scaled, their edges fell between pixels and the gaps blurred shut.</summary>
    private void DrawStartLogo(double size)
    {
        double q = Math.Floor((size - 2) / 2), s = q * 2 + 2;
        StartGlyph.Width = StartGlyph.Height = s;
        var g = new GeometryGroup();
        foreach (var (x, y) in new[] { (0.0, 0.0), (q + 2, 0.0), (0.0, q + 2), (q + 2, q + 2) }) g.Children.Add(new RectangleGeometry(new Rect(x, y, q, q)));
        StartGlyph.Clip = g;
    }

    private static TaskPanel? FindPanel(DependencyObject d)
    {
        if (d is TaskPanel p) return p;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) if (FindPanel(VisualTreeHelper.GetChild(d, i)) is { } f) return f;
        return null;
    }

    private Screen? MyScreen() => Array.Find(Screen.AllScreens, s => string.Equals(s.DeviceName, Device, StringComparison.OrdinalIgnoreCase));

    /// <summary>Puts the bar on its edge of its monitor (or a 1-pixel strip there while auto-hidden), in physical pixels.</summary>
    public void Place()
    {
        if (_hwnd == IntPtr.Zero || MyScreen() is not { } scr) return;
        var b = scr.Bounds;
        Monitor = MonitorFromPoint(new Native.POINT(b.Left + b.Width / 2, b.Top + b.Height / 2), 2);
        double scale = GetDpiForMonitor(Monitor, 0, out uint dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1;
        int thick = (int)Math.Round(Thickness * scale);
        if (_hidden) thick = 1;
        var r = Edge switch
        {
            TaskbarEdge.Top => new Native.RECT { Left = b.Left, Top = b.Top, Right = b.Right, Bottom = b.Top + thick },
            TaskbarEdge.Left => new Native.RECT { Left = b.Left, Top = b.Top, Right = b.Left + thick, Bottom = b.Bottom },
            TaskbarEdge.Right => new Native.RECT { Left = b.Right - thick, Top = b.Top, Right = b.Right, Bottom = b.Bottom },
            _ => new Native.RECT { Left = b.Left, Top = b.Bottom - thick, Right = b.Right, Bottom = b.Bottom },
        };
        if (App.TestMode)
        {
            // off-screen, one bar under the other, never touching the work area
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            r = new Native.RECT { Left = -20000, Top = _testSlot * 1200, Right = -20000 + w, Bottom = _testSlot * 1200 + h };
        }
        else
        {
            AppBar(!S.AutoHide && TaskbarManager.ReserveSpace);
            if (_appbar) r = AppBarPos(r);
        }
        _lastRect = r;
        IntPtr after = App.TestMode ? IntPtr.Zero : _coveredByFullscreen ? (IntPtr)1 : (IntPtr)(-1);   // HWND_BOTTOM / HWND_TOPMOST
        uint flags = 0x10 | (App.TestMode ? 0x4u : 0);   // NOACTIVATE (| NOZORDER)
        SetWindowPos(_hwnd, after, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, flags);
        Dispatcher.BeginInvoke(UpdateTrayRects, DispatcherPriority.Background);
    }

    /// <summary>A full-screen window on this monitor: drop below it (and back on top when it's gone), as Windows does.</summary>
    public void SetFullscreenCovered(bool covered)
    {
        if (covered == _coveredByFullscreen) return;
        _coveredByFullscreen = covered;
        Log.Info($"Taskbar on {Device}: " + (covered ? "below a full-screen window" : "back on top"));
        Topmost = !covered && !App.TestMode;
        Place();
    }

    /// <summary>Back to the top of the always-on-top band (another topmost window may have gone above it).</summary>
    public void BeOnTop()
    {
        if (_hwnd != IntPtr.Zero && !App.TestMode && !_coveredByFullscreen) SetWindowPos(_hwnd, (IntPtr)(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10);   // NOSIZE | NOMOVE | NOACTIVATE
    }

    // ------------------------------------------------------------------ auto-hide

    private bool IsMouseOverBar()
    {
        if (_hwnd == IntPtr.Zero || !Native.GetWindowRect(_hwnd, out var r)) return false;
        var p = System.Windows.Forms.Cursor.Position;
        return p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;
    }

    public void Reveal()
    {
        if (!_hidden) return;
        _hidden = false;
        Root.Visibility = Visibility.Visible;
        Place();
        _awayTicks = 0;
        if (S.AutoHide) _hideTimer.Start();
    }

    private void Conceal()
    {
        if (App.TestMode) return;   // stays drawn so it can be captured
        _hidden = true;
        _hideTimer.Stop();
        Root.Visibility = Visibility.Collapsed;   // nothing to lay out while it's a 1-pixel strip
        Place();
    }

    private void CheckHide()
    {
        if (!S.AutoHide || _hidden) { _hideTimer.Stop(); return; }
        if (IsMouseOverBar() || MenuOpen || Dragging || Keyed || TaskbarManager.KeepsShown(this)) { _awayTicks = 0; return; }
        if (++_awayTicks >= 2) Conceal();
    }

    // ------------------------------------------------------------------ appbar (reserves the work area)

    private void AppBar(bool on)
    {
        if (on == _appbar || _hwnd == IntPtr.Zero) return;
        var d = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = _hwnd, uCallbackMessage = _abMsg };
        SHAppBarMessage(on ? 0u : 1u, ref d);   // ABM_NEW / ABM_REMOVE
        _appbar = on;
        _lastAppbarRect = default;
    }

    private Native.RECT AppBarPos(Native.RECT want)
    {
        int thick = Vertical ? want.Right - want.Left : want.Bottom - want.Top;
        var d = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = _hwnd, uEdge = Edge switch { TaskbarEdge.Left => 0u, TaskbarEdge.Top => 1u, TaskbarEdge.Right => 2u, _ => 3u }, rc = want };
        SHAppBarMessage(2, ref d);   // ABM_QUERYPOS: Windows moves it clear of other appbars on that edge
        switch (Edge)
        {
            case TaskbarEdge.Top: d.rc.Bottom = d.rc.Top + thick; break;
            case TaskbarEdge.Left: d.rc.Right = d.rc.Left + thick; break;
            case TaskbarEdge.Right: d.rc.Left = d.rc.Right - thick; break;
            default: d.rc.Top = d.rc.Bottom - thick; break;
        }
        if (!d.rc.Equals(_lastAppbarRect)) { SHAppBarMessage(3, ref d); _lastAppbarRect = d.rc; }   // ABM_SETPOS: the work area shrinks
        return d.rc;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == _abMsg)
        {
            if (wParam == (IntPtr)1) { _lastAppbarRect = default; Dispatcher.BeginInvoke(Place); }   // ABN_POSCHANGED
            handled = true;
        }
        else if (msg == 0x21) { handled = true; return (IntPtr)3; }   // WM_MOUSEACTIVATE → MA_NOACTIVATE
        else if (msg == 0x47 && _appbar)   // WM_WINDOWPOSCHANGED
        {
            var d = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = _hwnd };
            SHAppBarMessage(9, ref d);
        }
        return IntPtr.Zero;
    }

    // ------------------------------------------------------------------ Start, desktop, system icons

    private void Start_Click(object sender, RoutedEventArgs e) => App.ToggleStartMenu();

    /// <summary>Right-click on Start: Windows' own Win+X menu, as on its taskbar.</summary>
    private void Start_RightClick(object sender, MouseButtonEventArgs e) { e.Handled = true; TaskbarManager.Chord(0x5B, 0x58); }

    private void Desktop_Click(object sender, MouseButtonEventArgs e) => TaskbarManager.ShowDesktop();

    // ------------------------------------------------------------------ clock

    private void StartClock() { UpdateClock(); }

    private void UpdateClock()
    {
        var s = S;
        var now = DateTime.Now;
        var f = CultureInfo.CurrentCulture.DateTimeFormat;
        string timePattern = s.ShowSeconds ? f.LongTimePattern : f.ShortTimePattern, datePattern = f.ShortDatePattern;
        if (CompactClock)
        {
            // "2:39" over "12/11", two lines like the bottom bar's: the AM/PM and the year don't fit a slim side bar (the tooltip has them)
            timePattern = timePattern.Replace("tt", "").Trim();
            datePattern = datePattern.Replace("yyyy", "").Replace("yy", "").Trim('/', '.', '-', ' ', ',');
        }
        string time = s.TimeFormat.Length > 0 ? Fmt(now, s.TimeFormat) : now.ToString(timePattern);
        string date = s.DateFormat.Length > 0 ? Fmt(now, s.DateFormat) : now.ToString(datePattern);
        if (s.ShowDayOfWeek) date = now.ToString("ddd") + " " + date;
        TimeText.Text = time;
        DateText.Text = date;
        DateText.Visibility = s.ShowDate ? Visibility.Visible : Visibility.Collapsed;
        ClockButton.ToolTip = now.ToString(f.LongDatePattern) + "\n" + now.ToString(f.LongTimePattern);
        // next tick on the next second (seconds shown, or a custom format that may have them) or the next minute
        bool everySecond = s.ShowSeconds || s.TimeFormat.Contains('s') || s.DateFormat.Contains('s');
        var next = everySecond ? now.AddSeconds(1) : now.AddMinutes(1);
        next = everySecond ? new DateTime(next.Year, next.Month, next.Day, next.Hour, next.Minute, next.Second) : new DateTime(next.Year, next.Month, next.Day, next.Hour, next.Minute, 0);
        _clock.Interval = (next - DateTime.Now) + TimeSpan.FromMilliseconds(15);
        _clock.Start();
    }

    private static string Fmt(DateTime t, string f) { try { return t.ToString(f); } catch (FormatException) { return t.ToString(); } }

    private void Clock_Click(object sender, RoutedEventArgs e) => Flyout.Toggle<CalendarFlyout>(this, ClockButton);

    private void Chevron_Click(object sender, RoutedEventArgs e) => Flyout.Toggle<TrayOverflowFlyout>(this, TrayChevron);

    // ------------------------------------------------------------------ tray

    /// <summary>Shows the tray icons that belong on the bar (the rest are under ^).</summary>
    public void RefreshTray()
    {
        if (TrayPanel.Visibility != Visibility.Visible) { TrayPanel.Children.Clear(); _trayViews.Clear(); return; }
        var items = TaskbarManager.TrayItems().Where(i => TaskbarManager.OnBar(i)).ToList();
        var keys = new HashSet<string>(items.Select(i => i.Key));
        foreach (var k in _trayViews.Keys.Where(k => !keys.Contains(k)).ToList()) { TrayPanel.Children.Remove(_trayViews[k]); _trayViews.Remove(k); }
        for (int i = 0; i < items.Count; i++)
        {
            if (!_trayViews.TryGetValue(items[i].Key, out var v)) { v = TrayView.Make(items[i], _traySlot, _trayIcon); _trayViews[items[i].Key] = v; }
            else TrayView.Update(v, items[i]);
            int at = TrayPanel.Children.IndexOf(v);
            if (at != i) { if (at >= 0) TrayPanel.Children.RemoveAt(at); TrayPanel.Children.Insert(i, v); }
        }
        TrayChevron.Visibility = TaskbarManager.TrayItems().Any(i => !TaskbarManager.OnBar(i)) ? Visibility.Visible : Visibility.Collapsed;
        Dispatcher.BeginInvoke(UpdateTrayRects, DispatcherPriority.Background);
        Remark();
    }

    /// <summary>Tells the tray where each icon is, for programs that ask (Shell_NotifyIconGetRect) to place their pop-ups.</summary>
    private void UpdateTrayRects()
    {
        if (!IsPrimary || TaskbarManager.Tray is not { } tray || _hidden) return;
        foreach (var (key, v) in _trayViews)
        {
            if (!v.IsVisible) continue;
            var tl = v.PointToScreen(new Point(0, 0));
            var br = v.PointToScreen(new Point(v.ActualWidth, v.ActualHeight));
            tray.Rects[key] = new Native.RECT { Left = (int)tl.X, Top = (int)tl.Y, Right = (int)br.X, Bottom = (int)br.Y };
        }
    }

    // ------------------------------------------------------------------ moving and resizing (unlocked)

    private Point _downAt;
    private bool _resizing, _maybeMove;

    private void Root_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (S.Locked) return;
        _resizing = e.OriginalSource == Grip;
        // a move starts on the bar itself, not on a button
        _maybeMove = !_resizing && !OnControl(e.OriginalSource as DependencyObject);
        if (!_resizing && !_maybeMove) return;
        _downAt = e.GetPosition(this);
        Root.CaptureMouse();
        e.Handled = true;
    }

    /// <summary>On a button or tray icon (those keep their own clicks and drags), rather than the bar itself.</summary>
    private bool OnControl(DependencyObject? d)
    {
        for (; d != null && d != Root; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is System.Windows.Controls.Primitives.ButtonBase || d == DesktopButton || (d is FrameworkElement { Tag: TrayItem })) return true;
        return false;
    }

    private void Root_MouseMove(object sender, MouseEventArgs e)
    {
        if (!Root.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
        var p = System.Windows.Forms.Cursor.Position;
        if (MyScreen() is not { } scr) return;
        var b = scr.Bounds;
        double scale = GetDpiForMonitor(Monitor, 0, out uint dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1;
        if (_resizing)
        {
            Dragging = true;
            int px = Edge switch { TaskbarEdge.Bottom => b.Bottom - p.Y, TaskbarEdge.Top => p.Y - b.Top, TaskbarEdge.Left => p.X - b.Left, _ => b.Right - p.X };
            int dip = (int)Math.Round(px / scale);
            Thickness = dip;
            if (S.MatchSizes) { TaskbarManager.MatchSizesTo(Mon); TaskbarManager.Apply(); }
            else ApplySettings(scr, IsPrimary);
            return;
        }
        if (!_maybeMove || (e.GetPosition(this) - _downAt).Length < 8) return;
        Dragging = true;
        // the edge of this monitor nearest the pointer, measured as a share of the monitor so corners behave
        double fx = (p.X - b.Left) / (double)b.Width, fy = (p.Y - b.Top) / (double)b.Height;
        var edge = new[] { (TaskbarEdge.Top, fy), (TaskbarEdge.Bottom, 1 - fy), (TaskbarEdge.Left, fx), (TaskbarEdge.Right, 1 - fx) }.MinBy(t => t.Item2).Item1;
        if (edge != Mon.Edge) { Mon.Edge = edge; ApplySettings(scr, IsPrimary); }
    }

    private void Root_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!Root.IsMouseCaptured) return;
        Root.ReleaseMouseCapture();
        if (Dragging) { Dragging = false; AppSettings.Current.Save(); TaskbarManager.Apply(); }
        _resizing = _maybeMove = false;
    }

    // ------------------------------------------------------------------ Win32

    [StructLayout(LayoutKind.Sequential)] private struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint uCallbackMessage, uEdge; public Native.RECT rc; public IntPtr lParam; }
    [DllImport("shell32.dll")] private static extern uint SHAppBarMessage(uint msg, ref APPBARDATA data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string s);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Native.POINT pt, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hmon, int type, out uint dpiX, out uint dpiY);
}

/// <summary>Window buttons share the bar's length (up to the maximum width), shrinking to icons when it fills; on a
/// left/right bar they stack, one row each.</summary>
public sealed class TaskPanel : Panel
{
    private TaskbarWindow? Bar => Window.GetWindow(this) as TaskbarWindow;

    protected override Size MeasureOverride(Size avail)
    {
        var bar = Bar;
        int n = InternalChildren.Count;
        if (bar == null || n == 0) return new Size(0, 0);
        if (bar.Vertical)
        {
            double h = bar.ButtonLength;
            foreach (UIElement c in InternalChildren) c.Measure(new Size(avail.Width, h));
            return new Size(double.IsInfinity(avail.Width) ? 0 : avail.Width, Math.Min(n * h, double.IsInfinity(avail.Height) ? n * h : avail.Height));
        }
        double w = ItemWidth(bar, avail.Width, n);
        foreach (UIElement c in InternalChildren) c.Measure(new Size(w, avail.Height));
        return new Size(Math.Min(n * w, double.IsInfinity(avail.Width) ? n * w : avail.Width), double.IsInfinity(avail.Height) ? 40 : avail.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var bar = Bar;
        int n = InternalChildren.Count;
        if (bar == null) return final;
        double w = bar.Vertical ? final.Width : ItemWidth(bar, final.Width, n);
        for (int i = 0; i < n; i++)
            InternalChildren[i].Arrange(bar.Vertical ? new Rect(0, i * bar.ButtonLength, final.Width, bar.ButtonLength) : new Rect(i * w, 0, w, final.Height));
        return final;
    }

    private static double ItemWidth(TaskbarWindow bar, double avail, int n)
    {
        double max = AppSettings.Current.Taskbar.ButtonStyle == TaskButtonStyle.IconOnly ? bar.ButtonLength : AppSettings.Current.Taskbar.ButtonMaxWidth;
        if (double.IsInfinity(avail)) return max;
        return Math.Max(Math.Min(max, Math.Floor(avail / n)), 36);
    }
}
