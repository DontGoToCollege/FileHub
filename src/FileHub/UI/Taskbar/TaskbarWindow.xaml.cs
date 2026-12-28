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
using PlacementMode = System.Windows.Controls.Primitives.PlacementMode;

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
        if (IsMouseOverBar() || MenuOpen || Dragging || TaskbarManager.KeepsShown(this)) { _awayTicks = 0; return; }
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

    // ------------------------------------------------------------------ window buttons

    /// <summary>Shows the windows that belong on this bar (this monitor's, or all), keeping their order.</summary>
    public void SyncTasks(IReadOnlyList<TaskItem> all)
    {
        bool every = S.WindowsShown == TaskbarWindowsShown.AllMonitors;
        var windows = all.Where(t => every || t.Monitor == Monitor).ToList();
        // each pin in its place, replaced by its windows while it has any here; then the other windows
        var want = new List<TaskItem>();
        foreach (var pin in Pins.All)
        {
            var mine = windows.Where(w => Pins.PinFor(w) == pin).ToList();
            if (mine.Count == 0) want.Add(pin); else want.AddRange(mine);
        }
        want.AddRange(windows.Where(w => !want.Contains(w)));
        // pins and other apps share one order, so either can be dragged anywhere (as on Windows' taskbar); a pin never
        // dragged stays in front, another app never dragged goes last (OrderBy keeps their order among themselves)
        want = want.OrderBy(w => S.TaskOrder.FindIndex(k => string.Equals(k, OrderKey(w), StringComparison.OrdinalIgnoreCase)) is var r && r >= 0 ? r : Pins.PinFor(w) != null ? -1 : int.MaxValue).ToList();
        if (S.GroupWindows) want = Grouped(want);
        else if (_groups.Count > 0) { foreach (var g in _groups.Values) g.SetMembers(new()); _groups.Clear(); }
        for (int i = MyTasks.Count - 1; i >= 0; i--) if (!want.Contains(MyTasks[i])) MyTasks.RemoveAt(i);
        for (int i = 0; i < want.Count; i++)
        {
            int at = MyTasks.IndexOf(want[i]);
            if (at < 0) MyTasks.Insert(i, want[i]);
            else if (at != i) MyTasks.Move(at, i);
        }
    }

    private readonly Dictionary<object, TaskItem> _groups = new();

    /// <summary>A button's place in the bar's order: its pin's, else its app's.</summary>
    private static string OrderKey(TaskItem w) => Pins.PinFor(w) is { } p ? Pins.OrderKey(p.PinPath) : TaskList.Key(w);

    /// <summary>Two or more windows of one app become one button, in the first one's place (the same button object
    /// each time, so it doesn't flicker); a lone window keeps its own.</summary>
    private List<TaskItem> Grouped(List<TaskItem> items)
    {
        static object Key(TaskItem w) => (object?)Pins.PinFor(w) ?? (w.AppId.Length > 0 ? w.AppId : w.Exe).ToLowerInvariant();
        var byKey = items.Where(w => !w.IsPin).GroupBy(Key).Where(g => g.Count() > 1).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var k in _groups.Keys.Where(k => !byKey.ContainsKey(k)).ToList()) { _groups[k].SetMembers(new()); _groups.Remove(k); }
        var result = new List<TaskItem>();
        foreach (var w in items)
        {
            if (w.IsPin || !byKey.TryGetValue(Key(w), out var members)) { result.Add(w); continue; }
            if (members[0] != w) continue;
            if (!_groups.TryGetValue(Key(w), out var g)) _groups[Key(w)] = g = new TaskItem { Exe = w.Exe, AppId = w.AppId };
            g.Title = $"{Pins.PinFor(w)?.Title ?? Pins.AppName(w.Exe)} ({members.Count})";
            g.SetMembers(members);
            result.Add(g);
        }
        return result;
    }

    private void Task_Click(object sender, RoutedEventArgs e)
    {
        ThumbnailPreview.Dismiss();
        if (((FrameworkElement)sender).Tag is not TaskItem t) return;
        if (t.IsPin) TaskbarManager.Run(t.PinPath);
        else if (t.Members is { } m)
        {
            // the app in front: on to its next window; otherwise back to the one used last
            int i = m.ToList().FindIndex(x => x.IsActive);
            TaskList.Activate((i >= 0 ? m[(i + 1) % m.Count] : m.MaxBy(x => x.ActivatedAt)!).Hwnd);
        }
        else TaskList.Click(t);
    }

    private void Task_MouseEnter(object sender, MouseEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is TaskItem { IsPin: false } t && !Dragging && !MenuOpen) ThumbnailPreview.HoverStart(this, (FrameworkElement)sender, t);
    }

    private void Task_MouseLeave(object sender, MouseEventArgs e) => ThumbnailPreview.HoverEnd();

    // drag a window button along the bar to reorder (the order is shared by every bar)
    private Point? _taskDownAt;
    private void Task_MouseDown(object sender, MouseButtonEventArgs e) => _taskDownAt = e.GetPosition(this);

    private void Task_MouseMove(object sender, MouseEventArgs e)
    {
        if (_taskDownAt is not { } d || e.LeftButton != MouseButtonState.Pressed) { _taskDownAt = null; return; }
        if ((e.GetPosition(this) - d).Length < 8 || ((FrameworkElement)sender).Tag is not TaskItem t) return;
        _taskDownAt = null;
        ThumbnailPreview.Dismiss();
        Dragging = true;
        var b = (UIElement)sender;
        b.Opacity = 0.35;   // faded while it moves, so it's clear what's being dragged
        try { Platform.UiWatchdog.Drag(() => DragDrop.DoDragDrop(b, new DataObject(typeof(TaskItem), t), DragDropEffects.Move)); }
        finally { Dragging = false; b.Opacity = 1; AppSettings.Current.Save(); }
    }

    private void Tasks_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effects = DragDropEffects.Link; e.Handled = true; return; }   // a program or shortcut to pin
        if (e.Data.GetData(typeof(TaskItem)) is not TaskItem dragged) return;
        dragged = dragged.Members?[0] ?? dragged;   // a group moves as its first window
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        for (int i = 0; i < MyTasks.Count; i++)
        {
            if (Tasks.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement c) continue;
            var p = e.GetPosition(c);
            if (p.X < 0 || p.Y < 0 || p.X >= c.ActualWidth || p.Y >= c.ActualHeight) continue;
            var target = MyTasks[i].Members?[0] ?? MyTasks[i];
            if (target == dragged) return;
            string key = OrderKey(dragged), to = OrderKey(target);
            if (key == to)
            {
                // two windows of one app (not grouped): they swap places within the app's spot
                int from = TaskList.Items.IndexOf(dragged), at = TaskList.Items.IndexOf(target);
                if (from >= 0 && at >= 0) { TaskList.Items.Move(from, at); TaskbarManager.SyncTasksNow(); }
                return;
            }
            // the app (pinned or not) takes the target's spot; the bar's order is saved by app, apps not on this bar keep theirs
            var keys = MyTasks.Select(t => OrderKey(t.Members?[0] ?? t)).Distinct().ToList();
            int slot = keys.IndexOf(to);   // dragged right it lands after the target, left before it
            keys.Remove(key);
            keys.Insert(slot, key);
            keys.AddRange(S.TaskOrder.Where(k => !keys.Contains(k, StringComparer.OrdinalIgnoreCase)));
            S.TaskOrder = keys;
            TaskbarManager.SyncTasksNow();
            return;
        }
    }

    /// <summary>Programs and shortcuts dropped on the window buttons are pinned.</summary>
    private void Tasks_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        e.Handled = true;
        foreach (var f in files.Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))) Pins.Add(f);
    }

    /// <summary>Right-click: the app's jump list (its own tasks, recent items) and the app itself, as on Windows' taskbar;
    /// Shift+right-click: the window's Restore / Minimize / Maximize / Close.</summary>
    private void Task_RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (((FrameworkElement)sender).Tag is not TaskItem t) return;
        var m = new ContextMenu();
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && !t.IsPin)
        {
            Add(m, "Restore", () => TaskList.Command(t.Hwnd, 0xF120));
            Add(m, "Minimize", () => TaskList.Command(t.Hwnd, 0xF020));
            Add(m, "Maximize", () => TaskList.Command(t.Hwnd, 0xF030));
            m.Items.Add(new Separator());
            Add(m, "Close window", () => TaskList.Command(t.Hwnd, 0xF060));
            OpenMenu(m, (FrameworkElement)sender);
            return;
        }
        ThumbnailPreview.Dismiss();
        var pin = Pins.PinFor(t);
        foreach (var (category, items) in t.IsPin ? JumpList.For(t) : JumpList.For(t.Hwnd))
        {
            if (category.Length > 0) m.Items.Add(new MenuItem { Header = category, IsEnabled = false, FontWeight = FontWeights.SemiBold });
            foreach (var j in items)
            {
                if (j.Separator) { m.Items.Add(new Separator()); continue; }
                var mi = Add(m, j.Title, j.Launch).Id("#jump");
                if (j.Icon != null) mi.Icon = new Image { Source = j.Icon, Width = 16, Height = 16 };
            }
            m.Items.Add(new Separator());
        }
        // the app itself (another window of it), pin or unpin, close
        string target = t.IsPin ? t.PinPath : Pins.PathFor(t);
        if (target.Length > 0)
        {
            var app = Add(m, pin?.Title ?? Pins.AppName(t.Exe), () => TaskbarManager.Run(target));
            if (t.Icon != null) app.Icon = new Image { Source = t.Icon, Width = 16, Height = 16 };
        }
        if (pin != null) Add(m, "Unpin from taskbar", () => Pins.Remove(pin));
        else if (target.Length > 0) Add(m, "Pin to taskbar", () => Pins.Add(target, Pins.All.Count));
        if (!t.IsPin)
        {
            var same = TaskList.Items.Where(w => string.Equals(w.Exe, t.Exe, StringComparison.OrdinalIgnoreCase)).ToList();
            if (same.Count > 1) Add(m, "Close all windows", () => { foreach (var w in same) TaskList.Command(w.Hwnd, 0xF060); });
            else Add(m, "Close window", () => TaskList.Command(t.Hwnd, 0xF060));
        }
        OpenMenu(m, (FrameworkElement)sender);
    }

    // ------------------------------------------------------------------ menus

    private static MenuItem Add(ItemsControl m, string header, Action click, bool? check = null)
    {
        var i = new MenuItem { Header = header, IsCheckable = false };
        if (check != null) i.IsChecked = check.Value;
        i.Click += (_, _) => click();
        m.Items.Add(i);
        return i;
    }

    /// <summary>Opens a menu with the bar in front, so a click anywhere else closes it (and the bar stays up meanwhile).</summary>
    internal void OpenMenu(ContextMenu m, FrameworkElement at)
    {
        if (!App.TestMode) Native.ForceForeground(_hwnd);
        MenuOpen = true;
        m.Closed += (_, _) => MenuOpen = false;
        // at the pointer along the bar but clear of it, like the ^ pop-up (at the pointer it covered the bar), and kept within
        // the bar's length: WPF only keeps a menu on *a* screen, so near the bar's end it spilled onto the next monitor
        var p = Mouse.GetPosition(Root);
        var edge = Edge;
        m.PlacementTarget = Root;
        m.Placement = PlacementMode.Custom;
        m.CustomPopupPlacementCallback = (popup, target, _) =>
        {
            double scale = Root.ActualWidth > 0 ? target.Width / Root.ActualWidth : 1;   // the callback works in device pixels
            double x = Math.Clamp(p.X * scale, 0, Math.Max(0, target.Width - popup.Width));
            double y = Math.Clamp(p.Y * scale, 0, Math.Max(0, target.Height - popup.Height));
            var at = edge switch
            {
                TaskbarEdge.Top => new Point(x, target.Height + 8 * scale),
                TaskbarEdge.Left => new Point(target.Width + 8 * scale, y),
                TaskbarEdge.Right => new Point(-popup.Width - 8 * scale, y),
                _ => new Point(x, -popup.Height - 8 * scale),
            };
            return new[] { new System.Windows.Controls.Primitives.CustomPopupPlacement(at, System.Windows.Controls.Primitives.PopupPrimaryAxis.None) };
        };
        m.IsOpen = true;
    }

    /// <summary>Right-click on the bar: the quick settings (the full ones are in Taskbar settings).</summary>
    private void ShowBarMenu()
    {
        var s = S;
        var m = new ContextMenu();
        Add(m, "Auto-hide the taskbar", () => Change(() => s.AutoHide = !s.AutoHide), s.AutoHide);
        Add(m, "Lock the taskbar", () => Change(() => s.Locked = !s.Locked), s.Locked);
        Add(m, "Match taskbar sizes across monitors", () => Change(() => { s.MatchSizes = !s.MatchSizes; if (s.MatchSizes) TaskbarManager.MatchSizesTo(Mon); }), s.MatchSizes);
        var pos = new MenuItem { Header = "Position on this monitor" };
        foreach (var edge in Enum.GetValues<TaskbarEdge>()) Add(pos, edge.ToString(), () => Change(() => Mon.Edge = edge), Mon.Edge == edge);
        m.Items.Add(pos);
        var buttons = new MenuItem { Header = "Window buttons" };
        Add(buttons, "Icon and title", () => Change(() => s.ButtonStyle = TaskButtonStyle.IconAndTitle), s.ButtonStyle == TaskButtonStyle.IconAndTitle);
        Add(buttons, "Icons only", () => Change(() => s.ButtonStyle = TaskButtonStyle.IconOnly), s.ButtonStyle == TaskButtonStyle.IconOnly);
        buttons.Items.Add(new Separator());
        Add(buttons, "Group windows of the same app", () => Change(() => s.GroupWindows = !s.GroupWindows), s.GroupWindows);
        buttons.Items.Add(new Separator());
        Add(buttons, "Only this monitor's windows", () => Change(() => s.WindowsShown = TaskbarWindowsShown.ThisMonitor), s.WindowsShown == TaskbarWindowsShown.ThisMonitor);
        Add(buttons, "All windows on every taskbar", () => Change(() => s.WindowsShown = TaskbarWindowsShown.AllMonitors), s.WindowsShown == TaskbarWindowsShown.AllMonitors);
        m.Items.Add(buttons);
        Add(m, "Show seconds", () => Change(() => s.ShowSeconds = !s.ShowSeconds), s.ShowSeconds);
        Add(m, "Show date", () => Change(() => s.ShowDate = !s.ShowDate), s.ShowDate);
        m.Items.Add(new Separator());
        Add(m, "Task Manager", () => TaskbarManager.Run("taskmgr.exe"));
        Add(m, "Show the desktop", TaskbarManager.ShowDesktop);
        m.Items.Add(new Separator());
        Add(m, "Taskbar settings...", TaskbarSettingsWindow.Open);
        Add(m, "Go back to Windows' taskbar", () => Change(() => s.Enabled = false));
        OpenMenu(m, Root);
    }

    private static void Change(Action set)
    {
        set();
        AppSettings.Current.Save();
        TaskbarManager.Apply();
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
