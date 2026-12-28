using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Core.Keys;
using FileHub.Core.Settings;
using FileHub.Platform;
using FileHub.UI.Common;

namespace FileHub.UI.Taskbar;

/// <summary>
/// A pop-up beside the taskbar (calendar, hidden tray icons): opens next to the button it belongs to, takes the
/// foreground, and closes when anything else does. Windows 11's rounded corners and shadow come from DWM.
/// </summary>
public abstract class Flyout : Window, IKeySurface
{
    static Flyout() => KeyDispatcher.Install();
    public IReadOnlyList<string> KeyStack() => new[] { "flyout" };
    public KeyResult RunKey(KeyAction action, string gesture, bool repeat)
    {
        if (action.Id != "flyoutclose") return Key(action.Id, gesture);
        Bar?.TakeKeysAgain();   // a bar driven by keys gets them back
        Hide();
        return KeyResult.Used;
    }

    /// <summary>A pop-up's own keys; what it passes on stays WPF's (Tab, Enter on a button).</summary>
    protected virtual KeyResult Key(string id, string gesture) => KeyResult.NotHere;

    public static void HideOn(TaskbarWindow bar) { foreach (var f in _open.Where(f => f.IsVisible && f.Bar == bar).ToList()) f.Hide(); }

    // one of each, kept after first use and hidden instead of closed: opening again is instant (no window to build or JIT)
    private static readonly List<Flyout> _open = new();
    public TaskbarWindow? Bar { get; private set; }

    protected Flyout()
    {
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = !App.TestMode;
        SizeToContent = SizeToContent.WidthAndHeight;
        SetResourceReference(BackgroundProperty, "MenuBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        SetResourceReference(FontFamilyProperty, "UIFont");
        FontSize = 13; UseLayoutRounding = true;
        BorderThickness = new Thickness(1);
        SetResourceReference(BorderBrushProperty, "BorderBrush");
        Deactivated += (_, _) => LostFront();
        Closed += (_, _) => _open.Remove(this);
        // gone to another program: the bar that opened it doesn't keep the keys either
        IsVisibleChanged += (_, _) => { if (!IsVisible) Dispatcher.BeginInvoke(() => { if (Bar is { Keyed: true, IsActive: false } b && !OpenOn(b)) b.LeaveKeys(giveBack: false); }, DispatcherPriority.Background); };
        // grown while open (an icon dragged into ^): placed again, or it would reach down under the bar
        // (after the window itself has its new size; its real position, as WPF's Left isn't kept up when it's moved natively)
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (IsVisible && _anchor != null && !App.TestMode && Native.GetWindowRect(new WindowInteropHelper(this).Handle, out var r) && r.Left > -10000) Position();
        }, DispatcherPriority.Background);
        SourceInitialized += (_, _) => { int round = 2; Native.DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4); };
    }

    public static bool OpenOn(TaskbarWindow bar) => _open.Exists(f => f.IsVisible && f.Bar == bar);
    public static T? Current<T>() where T : Flyout => _open.OfType<T>().FirstOrDefault(f => f.IsVisible);
    public static void CloseAll() { foreach (var f in _open.ToList()) f.Close(); }

    private static T Get<T>() where T : Flyout, new()
    {
        if (_open.OfType<T>().FirstOrDefault() is { } f) return f;
        f = new T();
        _open.Add(f);
        return f;
    }

    /// <summary>Builds the flyouts while FileHub is idle (shown off-screen without activating, then hidden), so the
    /// first click on the clock or ^ doesn't wait for them.</summary>
    public static void Warm<T>() where T : Flyout, new()
    {
        var f = Get<T>();
        if (f.IsLoaded) return;
        f.ShowActivated = false; f.Left = -20000; f.Top = 0;
        f.Show(); f.Hide();
        f.ShowActivated = true;
    }

    /// <summary>--flyout: the calendar with no taskbar to stand beside.</summary>
    public static void TestShow()
    {
        var f = Get<CalendarFlyout>();
        f.ShowActivated = false; f.Left = -20000; f.Top = 0;
        f.Show();
    }

    /// <summary>Opens the T beside <paramref name="anchor"/> on <paramref name="bar"/>, or hides it if it's already open there.</summary>
    public static void Toggle<T>(TaskbarWindow bar, FrameworkElement anchor) where T : Flyout, new()
    {
        var f = Get<T>();
        if (f.IsVisible) { f.Hide(); if (f.Bar == bar) return; }
        f.Bar = bar;
        f.Opening();
        f.ShowBeside(anchor);
    }

    private DateTime _shownAt;

    /// <summary>Something else came to the front: hide, unless KeepOpen. In the first moments after opening, a late
    /// foreground change (seen after using a window button's right-click menu) took it away before it could be seen
    /// and the ^ seemed dead: then it takes the front back instead.</summary>
    protected void LostFront()
    {
        if (App.TestMode || !IsVisible || KeepOpen()) return;
        IntPtr h = new WindowInteropHelper(this).Handle, fg = Native.GetForegroundWindow();
        if (fg == h) return;
        if (DateTime.UtcNow - _shownAt < TimeSpan.FromMilliseconds(500))
        {
            Log.Info($"{Title} lost the front to {ClassOf(fg)} right after opening; took it back");
            Native.ForceForeground(h);
            Activate();
            return;
        }
        Hide();
    }

    private static string ClassOf(IntPtr h) { var s = new StringBuilder(128); GetClassNameW(h, s, 128); return s.ToString(); }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);

    /// <summary>Brings the content up to date just before it shows.</summary>
    protected virtual void Opening() { }

    /// <summary>Whether losing the foreground still leaves it open.</summary>
    protected virtual bool KeepOpen() => false;

    private FrameworkElement? _anchor;

    private void ShowBeside(FrameworkElement anchor)
    {
        _anchor = anchor;
        Left = -20000; Top = 0;
        CapToMonitor();
        if (App.TestMode) { ShowActivated = false; App.MakeNoActivate(this); Show(); return; }
        Show();
        UpdateLayout();
        Position();
        Position();   // again: the first move can bring it onto a monitor of another scaling, where its size in pixels changes
        IntPtr h = new WindowInteropHelper(this).Handle;
        _shownAt = DateTime.UtcNow;
        Native.ForceForeground(h);
        Activate();
    }

    /// <summary>No larger than the bar's monitor, less the bar.</summary>
    private void CapToMonitor()
    {
        IntPtr bar = new WindowInteropHelper(Bar!).Handle;
        var screen = System.Windows.Forms.Screen.FromHandle(bar).Bounds;
        Native.GetWindowRect(bar, out var b);
        double s = VisualTreeHelper.GetDpi(Bar!).DpiScaleX;
        MaxWidth = Math.Max(100, (screen.Width - (Bar!.Vertical ? b.Right - b.Left : 0)) / s - 16);
        MaxHeight = Math.Max(100, (screen.Height - (Bar.Vertical ? 0 : b.Bottom - b.Top)) / s - 16);
    }

    /// <summary>Beside its button, clear of the bar, inside the monitor.</summary>
    private void Position()
    {
        var bar = Bar!;
        var anchor = _anchor!;
        var br = anchor.PointToScreen(new Point(anchor.ActualWidth, anchor.ActualHeight));
        IntPtr h = new WindowInteropHelper(this).Handle;
        Native.GetWindowRect(h, out var me);
        Native.GetWindowRect(new WindowInteropHelper(bar).Handle, out var b);
        var bounds = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(bar).Handle).Bounds;
        int w = me.Right - me.Left, ht = me.Bottom - me.Top, gap = 8;
        double x, y;
        switch (bar.Edge)
        {
            case TaskbarEdge.Top: x = br.X - w; y = b.Bottom + gap; break;
            case TaskbarEdge.Left: x = b.Right + gap; y = br.Y - ht; break;
            case TaskbarEdge.Right: x = b.Left - gap - w; y = br.Y - ht; break;
            default: x = br.X - w; y = b.Top - gap - ht; break;
        }
        x = Sizing.Keep(x, w, bounds.Left + gap, bounds.Right - gap);
        y = Sizing.Keep(y, ht, bounds.Top + gap, bounds.Bottom - gap);
        Native.MoveWindowTo(h, x, y);
    }
}

/// <summary>Clock flyout, like Windows 11's: the date and time, a month you can page through (wheel or arrows), today
/// marked, optional week numbers, and links to Windows' notifications and date settings.</summary>
public sealed class CalendarFlyout : Flyout
{
    private readonly TextBlock _time = new() { FontSize = 30, FontWeight = FontWeights.Light };
    private readonly TextBlock _date = new() { FontSize = 13, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 0, 12) };
    private readonly TextBlock _month = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
    private readonly Grid _days = new();
    private DateTime _shown = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private readonly DispatcherTimer _tick;

    public CalendarFlyout()
    {
        Title = "Calendar";
        _date.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        _date.MouseLeftButtonUp += (_, _) => { _shown = new(DateTime.Today.Year, DateTime.Today.Month, 1); Fill(); };
        _month.MouseLeftButtonUp += (_, _) => { _shown = new(DateTime.Today.Year, DateTime.Today.Month, 1); Fill(); };
        var up = Arrow("", -1); var down = Arrow("", 1);
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = true };
        DockPanel.SetDock(down, Dock.Right); DockPanel.SetDock(up, Dock.Right);
        head.Children.Add(down); head.Children.Add(up); head.Children.Add(_month);
        var links = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        links.Children.Add(Link("Notifications", () => { Close(); TaskbarManager.Chord(0x5B, 0x4E); }));   // Win+N
        links.Children.Add(Link("Date and time settings", () => { Close(); TaskbarManager.Run("ms-settings:dateandtime"); }));
        links.Children.Add(Link("Taskbar settings", () => { Close(); TaskbarSettingsWindow.Open(); }));
        var panel = new StackPanel { Margin = new Thickness(18, 14, 18, 14) };
        foreach (var e in new UIElement[] { _time, _date, head, _days, links }) panel.Children.Add(e);
        Content = panel;
        MouseWheel += (_, e) => { _shown = _shown.AddMonths(e.Delta > 0 ? -1 : 1); Fill(); };
        _tick = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) => UpdateTime(), Dispatcher);
        _tick.Stop();
        IsVisibleChanged += (_, _) => { if (IsVisible) _tick.Start(); else _tick.Stop(); };
        UpdateTime();
        Fill();
    }

    protected override void Opening() { _shown = new(DateTime.Today.Year, DateTime.Today.Month, 1); UpdateTime(); Fill(); }

    protected override KeyResult Key(string id, string gesture)
    {
        if (id != "flyoutpage") return KeyResult.NotHere;
        _shown = _shown.AddMonths(gesture == "PageUp" ? -1 : 1);
        Fill();
        if (App.TestMode) Log.Info("Test calendar: " + _month.Text);
        return KeyResult.Used;
    }

    private void UpdateTime()
    {
        var now = DateTime.Now;
        // with seconds even when Windows' long time leaves them out; the date written out, as Windows 11's flyout does
        string t = CultureInfo.CurrentCulture.DateTimeFormat.LongTimePattern;
        if (!t.Contains('s')) t = t.Replace("mm", "mm:ss");
        _time.Text = now.ToString(t);
        _date.Text = now.ToString("dddd, MMMM d, yyyy");
    }

    private Button Arrow(string glyph, int months)
    {
        var b = new Button { Content = glyph, Width = 32, Height = 28, Margin = new Thickness(2, 0, 0, 0), Focusable = false, ToolTip = months < 0 ? "Previous month" : "Next month" };
        b.SetResourceReference(StyleProperty, "IconButton");
        b.Click += (_, _) => { _shown = _shown.AddMonths(months); Fill(); };
        return b;
    }

    private static TextBlock Link(string text, Action click)
    {
        // a Hyperlink, so that Tab reaches it and Enter opens it; it looks like the plain words
        var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(text)) { TextDecorations = null, Cursor = Cursors.Hand };
        link.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "AccentBrush");
        link.Click += (_, _) => click();
        return new TextBlock(link) { Margin = new Thickness(0, 0, 16, 0), FontSize = 12 };
    }

    private void Fill()
    {
        var s = AppSettings.Current.Taskbar;
        var culture = CultureInfo.CurrentCulture;
        var first = s.FirstDayOfWeek >= 0 ? (DayOfWeek)s.FirstDayOfWeek : culture.DateTimeFormat.FirstDayOfWeek;
        _month.Text = _shown.ToString("MMMM yyyy", culture);
        _days.Children.Clear(); _days.ColumnDefinitions.Clear(); _days.RowDefinitions.Clear();
        int col0 = s.WeekNumbers ? 1 : 0;
        for (int c = 0; c < 7 + col0; c++) _days.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(c < col0 ? 30 : 40) });
        for (int r = 0; r < 7; r++) _days.RowDefinitions.Add(new RowDefinition { Height = new GridLength(r == 0 ? 28 : 40) });
        for (int c = 0; c < 7; c++)
            Put(new TextBlock { Text = culture.DateTimeFormat.ShortestDayNames[((int)first + c) % 7], HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 }, 0, c + col0);
        var start = _shown.AddDays(-(((int)_shown.DayOfWeek - (int)first + 7) % 7));
        for (int r = 0; r < 6; r++)
        {
            if (s.WeekNumbers)
            {
                var wd = start.AddDays(r * 7);
                int wk = first == DayOfWeek.Monday ? ISOWeek.GetWeekOfYear(wd) : culture.Calendar.GetWeekOfYear(wd, culture.DateTimeFormat.CalendarWeekRule, first);
                var w = new TextBlock { Text = wk.ToString(), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 11 };
                w.SetResourceReference(TextBlock.ForegroundProperty, "TextDisabledBrush");
                Put(w, r + 1, 0);
            }
            for (int c = 0; c < 7; c++)
            {
                var d = start.AddDays(r * 7 + c);
                bool today = d == DateTime.Today, inMonth = d.Month == _shown.Month;
                var t = new TextBlock { Text = d.Day.ToString(), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                if (today) t.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextBrush");
                else if (!inMonth) t.SetResourceReference(TextBlock.ForegroundProperty, "TextDisabledBrush");
                var cell = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Child = t, ToolTip = d.ToString("D", culture) };
                if (today) cell.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
                Put(cell, r + 1, c + col0);
            }
        }
    }

    private void Put(UIElement e, int row, int col) { Grid.SetRow(e, row); Grid.SetColumn(e, col); _days.Children.Add(e); }
}

/// <summary>The ^ pop-up: tray icons not shown on the bar.</summary>
public sealed class TrayOverflowFlyout : Flyout
{
    private readonly WrapPanel _panel = new() { MaxWidth = 5 * 36, Margin = new Thickness(6) };

    public TrayOverflowFlyout()
    {
        Title = "Hidden icons";
        Content = new ScrollViewer { Content = _panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };   // more icons than the screen is tall
        TrayView.AcceptDrops(_panel, onBar: false);
        Rebuild();
        // stays open while a tray icon's menu (or other pop-up) is in front, so several icons can be used in a row; anything
        // else coming to the front closes it
        TaskList.ActiveChanged += LostFront;
    }

    // nothing in front for a moment while the program's menu takes over: keep it (the next foreground change decides)
    protected override bool KeepOpen() => Native.GetForegroundWindow() == IntPtr.Zero || TrayView.TrayPopupInFront();

    protected override void Opening() { _pick = -1; KeyMark.Set(ref _mark, null); Rebuild(); }

    private int _pick = -1;   // the icon the keys are on
    private KeyMark? _mark;

    protected override KeyResult Key(string id, string gesture)
    {
        var icons = _panel.Children.OfType<Border>().ToList();
        if (icons.Count == 0 || id == "flyoutpage") return KeyResult.NotHere;
        if (id == "flyoutmove")
        {
            int row = Math.Max(1, icons.Count(i => i.TranslatePoint(default, _panel).Y < 1));
            int step = gesture switch { "Left" or "Shift+Tab" => -1, "Right" or "Tab" => 1, "Up" => -row, _ => row };
            // the first key only shows where it is
            Mark(_pick < 0 ? 0 : (_pick + step + icons.Count) % icons.Count);
        }
        else if (_pick < 0) Mark(0);
        else TrayView.KeyClick(icons[Math.Min(_pick, icons.Count - 1)], right: id == "flyoutmenu");
        return KeyResult.Used;
    }

    private void Mark(int i)
    {
        var icons = _panel.Children.OfType<Border>().ToList();
        if (icons.Count == 0) return;
        _pick = Math.Clamp(i, 0, icons.Count - 1);
        KeyMark.Set(ref _mark, icons[_pick]);
        if (App.TestMode) Log.Info($"Test tray pop-up on {_pick + 1} of {icons.Count}: {(icons[_pick].Tag as TrayItem)?.Key}");
    }

    public void Rebuild()
    {
        KeyMark.Set(ref _mark, null);
        if (_pick >= 0) Dispatcher.BeginInvoke(() => { if (_pick >= 0) Mark(_pick); }, DispatcherPriority.Loaded);
        _panel.Children.Clear();
        foreach (var i in TaskbarManager.TrayItems().Where(i => !TaskbarManager.OnBar(i))) _panel.Children.Add(TrayView.Make(i, 36));
        if (_panel.Children.Count == 0) _panel.Children.Add(new TextBlock { Text = "No hidden icons", Margin = new Thickness(10) });
    }
}

/// <summary>A tray icon's button, on the bar or in the ^ pop-up: clicks, hovers and wheel go to its program the way
/// Explorer sends them.</summary>
public static class TrayView
{
    public const string DragFormat = "FileHub.TrayIcon";

    /// <summary>The program whose tray icon was clicked last.</summary>
    public static uint LastClickPid { get; private set; }

    /// <summary>That program's menu or other pop-up is in front (not one of its taskbar windows): the tray and an
    /// auto-hidden bar stay up meanwhile.</summary>
    public static bool TrayPopupInFront()
    {
        if (LastClickPid == 0) return false;
        IntPtr fg = Native.GetForegroundWindow();
        return fg != IntPtr.Zero && Native.GetWindowThreadProcessId(fg, out uint pid) != 0 && FromClicked(pid) && TaskList.Find(fg) == null;
    }

    // Steam draws its tray menu in steamwebhelper.exe, a child (or grandchild) of steam.exe: those count as the program too
    private static uint _helperPid;
    private static bool FromClicked(uint pid)
    {
        if (pid == LastClickPid || pid == _helperPid) return true;
        for (uint p = pid, hops = 0; hops < 4 && p > 4; hops++)
            if ((p = ParentOf(p)) == LastClickPid) { _helperPid = pid; return true; }
        return false;
    }

    private static uint ParentOf(uint pid)
    {
        IntPtr h = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
        if (h == IntPtr.Zero) return 0;
        try { return NtQueryInformationProcess(h, 0, out var pbi, Marshal.SizeOf<PBI>(), out _) == 0 ? (uint)pbi.InheritedFromUniqueProcessId : 0; }
        finally { CloseHandle(h); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct PBI { public IntPtr ExitStatus, PebBaseAddress, AffinityMask, BasePriority, UniqueProcessId, InheritedFromUniqueProcessId; }
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr h, int cls, out PBI pbi, int size, out int ret);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

    /// <summary>Makes <paramref name="panel"/> take dropped tray icons: on the bar in the order dropped (onBar), or into ^.</summary>
    /// <summary>The program whose icon is being dragged (drawn faded wherever it is), or null.</summary>
    public static string? DraggingExe { get; private set; }

    /// <summary>Makes <paramref name="panel"/> take dragged tray icons: the bar's tray (onBar) or the ^ pop-up. The icon
    /// moves live while it's dragged over, so where it lands is where it's shown.</summary>
    public static void AcceptDrops(Panel panel, bool onBar)
    {
        panel.AllowDrop = true;
        panel.Background ??= Brushes.Transparent;   // hit-testable between icons
        panel.DragOver += (_, e) =>
        {
            if (e.Data.GetData(DragFormat) is not string exe) { e.Effects = DragDropEffects.None; return; }
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            DropAt(panel, e, exe, onBar);
        };
        panel.Drop += (_, e) =>
        {
            if (e.Data.GetData(DragFormat) is not string exe) return;
            e.Handled = true;
            DropAt(panel, e, exe, onBar);
        };
    }

    private static void DropAt(Panel panel, DragEventArgs e, string exe, bool onBar)
    {
        string? before = null;
        foreach (FrameworkElement c in panel.Children)
            {
                if (c.Tag is not TrayItem i) continue;
                // the first icon in the pointer's row whose middle is right of the pointer
                var p = e.GetPosition(c);
                if (p.Y >= 0 && p.Y < c.ActualHeight && p.X < c.ActualWidth / 2) { before = TaskbarManager.ExeName(i); break; }
            }
        if (string.Equals(before, exe, StringComparison.OrdinalIgnoreCase)) return;   // already right here
        TaskbarManager.MoveTrayIcon(exe, before, onBar);
    }

    /// <summary>Drags a tray icon (faded while it moves); the order and place are saved when it's let go.</summary>
    private static void StartDrag(FrameworkElement b)
    {
        DraggingExe = TaskbarManager.ExeName((TrayItem)b.Tag);
        TaskbarManager.TrayChanged();
        try { Platform.UiWatchdog.Drag(() => DragDrop.DoDragDrop(b, new DataObject(DragFormat, DraggingExe), DragDropEffects.Move)); }
        finally
        {
            DraggingExe = null;
            TaskbarManager.TrayChanged();
            Core.Settings.AppSettings.Current.Save();
        }
    }

    public static FrameworkElement Make(TrayItem item, double size, double icon = 16)
    {
        var img = new Image { Width = icon, Height = icon, Source = item.Image };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var b = new Border { Child = img, Width = size * 0.85, Height = size, CornerRadius = new CornerRadius(4), Background = Brushes.Transparent, Tag = item };
        Update(b, item);
        b.MouseEnter += (_, _) =>
        {
            b.SetResourceReference(Border.BackgroundProperty, "HoverBrush");
            var i = (TrayItem)b.Tag;
            if (!i.ShowTip) Send(i, 0x406);   // NIN_POPUPOPEN: the program draws its own tooltip
        };
        b.MouseLeave += (_, _) => { b.Background = Brushes.Transparent; var i = (TrayItem)b.Tag; if (!i.ShowTip) Send(i, 0x407); };   // NIN_POPUPCLOSE
        long lastMove = 0;
        b.MouseMove += (_, _) =>
        {
            if (Environment.TickCount64 - lastMove < 100) return;
            lastMove = Environment.TickCount64;
            Send((TrayItem)b.Tag, 0x200);   // WM_MOUSEMOVE: some programs refresh their tooltip on it
        };
        Point? downAt = null;
        bool again = false;   // the second click of a double-click
        b.MouseDown += (_, e) =>
        {
            again = e.ClickCount > 1;
            if (e.ChangedButton == MouseButton.Left) downAt = e.GetPosition(b);
            if (e.ClickCount == 2 && e.ChangedButton is MouseButton.Left or MouseButton.Right) Click(b, e.ChangedButton == MouseButton.Right, true);
            e.Handled = true;
        };
        // drag it to another place on the bar, onto ^ or into the ^ pop-up (OLE's drag loop eats the mouse-up, so no click follows)
        b.PreviewMouseMove += (_, e) =>
        {
            if (downAt is not { } d || e.LeftButton != MouseButtonState.Pressed) { downAt = null; return; }
            if ((e.GetPosition(b) - d).Length < 6) return;
            downAt = null;
            StartDrag(b);
        };
        b.MouseUp += (_, e) =>
        {
            e.Handled = true;
            var i = (TrayItem)b.Tag;
            if (e.ChangedButton == MouseButton.Middle)
            {
                if (i.Key == TaskbarManager.VolumeIcon) SystemStatus.ToggleMute();
                else { Send(i, 0x207); Send(i, 0x208); }
                return;
            }
            if (again && i.HWnd == IntPtr.Zero) return;   // FileHub's own icons: it would open and close again
            Click(b, e.ChangedButton == MouseButton.Right, false);
        };
        b.MouseWheel += (_, e) => { if (((TrayItem)b.Tag).Key == TaskbarManager.VolumeIcon) { SystemStatus.NudgeVolume(Math.Sign(e.Delta)); e.Handled = true; } };
        return b;
    }

    public static void Update(FrameworkElement v, TrayItem item)
    {
        v.Tag = item;
        if (v is Border { Child: Image img } && img.Source != item.Image) img.Source = item.Image;
        v.ToolTip = item.ShowTip && item.Tip.Length > 0 ? item.Tip : null;
        v.Opacity = string.Equals(TaskbarManager.ExeName(item), DraggingExe, StringComparison.OrdinalIgnoreCase) ? 0.35 : 1;
    }

    private static void Send(TrayItem i, uint msg) { if (i.HWnd == IntPtr.Zero) return; var p = System.Windows.Forms.Cursor.Position; ShellTray.Send(i, msg, p.X, p.Y); }

    /// <summary>Enter or Apps on an icon: the click or right-click, at the icon's middle instead of at the pointer.</summary>
    internal static void KeyClick(FrameworkElement b, bool right)
    {
        var p = b.PointToScreen(new Point(b.ActualWidth / 2, b.ActualHeight / 2));
        if (App.TestMode) Log.Info($"Test tray {(right ? "right-click" : "click")}: {((TrayItem)b.Tag).Key}");
        Click(b, right, false, new System.Drawing.Point((int)p.X, (int)p.Y));
    }

    private static void Click(FrameworkElement b, bool right, bool dbl, System.Drawing.Point? at = null)
    {
        if (((TrayItem)b.Tag).HWnd == IntPtr.Zero) { if (!dbl) TaskbarManager.OpenSystem(((TrayItem)b.Tag).Key, right); return; }   // FileHub's own system icons
        LastClickPid = ((TrayItem)b.Tag).Pid; _helperPid = 0;
        var p = at ?? System.Windows.Forms.Cursor.Position;
        ShellTray.Click((TrayItem)b.Tag, right, dbl, p.X, p.Y);
        if (right && Window.GetWindow(b) is TaskbarWindow bar) KeepMenuOffBar(bar);
    }

    /// <summary>Programs open their tray menu at the pointer, over the bar: a standard menu (#32768) of theirs that
    /// shows up in the next second and covers the bar is moved just off it, as the ^ pop-up sits.
    /// shortcut: menus a program draws itself (Steam, Electron apps) aren't standard menus and stay where they open.</summary>
    private static void KeepMenuOffBar(TaskbarWindow bar)
    {
        IntPtr barH = new WindowInteropHelper(bar).Handle;
        int ticks = 0;
        var t = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(30) };
        t.Tick += (_, _) =>
        {
            if (++ticks > 35) { t.Stop(); return; }
            for (IntPtr h = IntPtr.Zero; (h = FindWindowExW(IntPtr.Zero, h, "#32768", null)) != IntPtr.Zero;)
            {
                if (!IsWindowVisible(h) || Native.GetWindowThreadProcessId(h, out uint pid) == 0 || !FromClicked(pid)) continue;
                if (!Native.GetWindowRect(h, out var m) || !Native.GetWindowRect(barH, out var b)) continue;
                t.Stop();
                if (m.Left >= b.Right || m.Right <= b.Left || m.Top >= b.Bottom || m.Bottom <= b.Top) return;   // already clear
                int gap = 8;
                switch (bar.Edge)
                {
                    case TaskbarEdge.Top: Native.MoveWindowTo(h, m.Left, b.Bottom + gap); break;
                    case TaskbarEdge.Left: Native.MoveWindowTo(h, b.Right + gap, m.Top); break;
                    case TaskbarEdge.Right: Native.MoveWindowTo(h, b.Left - gap - (m.Right - m.Left), m.Top); break;
                    default: Native.MoveWindowTo(h, m.Left, b.Top - gap - (m.Bottom - m.Top)); break;
                }
                return;
            }
        };
        t.Start();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string cls, string? name);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
}
