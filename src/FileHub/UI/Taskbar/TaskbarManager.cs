using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Core.Settings;
using FileHub.Platform;
using FileHub.UI.Common;
using Screen = System.Windows.Forms.Screen;

namespace FileHub.UI.Taskbar;

/// <summary>
/// FileHub's taskbar as a whole: a <see cref="TaskbarWindow"/> per monitor, the window list, the tray, and Windows'
/// own taskbars hidden while it runs (given back, with their auto-hide setting, when it's turned off or FileHub exits).
/// In --test the bars sit off-screen and Windows' taskbars, the work area and the tray are left alone
/// (--test-tray captures the tray anyway).
/// </summary>
internal static class TaskbarManager
{
    private static readonly List<TaskbarWindow> _bars = new();
    private static ShellTray? _tray;
    private static bool _running;
    private static DispatcherTimer? _guard;
    private static IntPtr _showHook;
    private static Native.WinEventProc? _showProc;
    private static uint _showHookPid;
    public static bool TestTray { get; set; }

    internal static ShellTray? Tray => _tray;
    public static bool Running => _running;
    public static IReadOnlyList<TaskbarWindow> Bars => _bars;

    /// <summary>Starts, stops or updates the taskbar to match the settings (called from App.ApplySettings).</summary>
    public static void Apply()
    {
        var s = AppSettings.Current.Taskbar;
        bool first = s.Enabled && !_running, was = _running;
        if (first) { Start(); FirstBars = ShowFirstBars(); }
        else if (!s.Enabled && _running) Stop();
        else if (!s.Enabled && !App.TestMode) GiveBackIfHidden();
        if (_running && !first) SyncBars();
        if (was != _running) App.RefreshHotkeys();   // the "focus" key is taken only while there is something to reach
        if (_running) foreach (var w in TaskbarSettingsPanel.Live) w.Refresh();
    }

    /// <summary>Done when the bars are up.</summary>
    public static Task FirstBars { get; private set; } = Task.CompletedTask;

    /// <summary>The first bar costs 300 to 600 ms (it's the first window FileHub draws): made, shown and filled in steps, so
    /// keys and clicks get through in between. It's off-screen until <see cref="SyncBars"/> places it.</summary>
    private static async Task ShowFirstBars()
    {
        var s = AppSettings.Current.Taskbar;
        foreach (var sc in Screen.AllScreens.Where(sc => s.For(sc.DeviceName).Show))
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (!_running) return;
            if (_bars.Exists(b => b.Device == sc.DeviceName)) continue;   // the displays changed meanwhile: SyncBars made it
            StartupLog.Lap("waiting its turn");
            try
            {
                var bar = new TaskbarWindow(sc.DeviceName);
                StartupLog.Lap("taskbar made");
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (!_running || _bars.Exists(b => b.Device == sc.DeviceName)) { bar.Close(); continue; }
                Show(bar);
            }
            catch (Exception e) { Failed(sc.DeviceName, e); }
            StartupLog.Lap("taskbar shown");
        }
        await Dispatcher.Yield(DispatcherPriority.Background);
        try { if (_running) SyncBars(); } catch (Exception e) { Log.Error("Taskbar: filling the bars", e); }   // FileHub's start waits for this task
        StartupLog.Lap("taskbar filled");
    }

    /// <summary>One monitor's bar failed: the other bars, and FileHub's start, go on without it. One that has had its place stays.</summary>
    private static void Failed(string device, Exception e)
    {
        Log.Error($"Taskbar: the bar on {device} failed", e);
        if (_bars.Find(b => b.Device == device && b.Monitor == IntPtr.Zero) is not { } bar) return;
        _bars.Remove(bar);
        try { bar.Close(); } catch { }
    }

    private static void Show(TaskbarWindow bar)
    {
        _bars.Add(bar);
        if (App.TestMode) bar.Topmost = false;
        bar.Show();
    }

    private static void Start()
    {
        _running = true;
        Log.Info("Taskbar: starting");
        TaskList.Start();
        StartupLog.Lap("taskbar window list");
        Pins.Load(later: true);
        StartupLog.Lap("taskbar pins");
        TaskList.Changed += SyncTasks;
        TaskList.ActiveChanged += CheckFullscreen;
        TaskList.Changed += CheckFullscreen;   // a full-screen window closing while another monitor has the focus
        SystemStatus.Changed += TrayChanged;
        if (!App.TestMode || TestTray)
        {
            _tray = new ShellTray();
            _tray.Changed += () => System.Windows.Application.Current?.Dispatcher.BeginInvoke(TrayChanged);
            _tray.Start();
            StartupLog.Lap("taskbar tray");
        }
        _guard = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => Guard(), System.Windows.Application.Current.Dispatcher);
        _guard.Stop();
        // the audio and network services can be slow to answer at sign-in: asked once the bar is up
        System.Windows.Application.Current.Dispatcher.BeginInvoke(() => StartupLog.Timed("volume, network, battery", SystemStatus.Start), DispatcherPriority.Background);
        if (!App.TestMode) HideExplorer();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        System.Windows.Application.Current.Dispatcher.BeginInvoke(() => { if (_running) Flyout.Warm<CalendarFlyout>(); }, DispatcherPriority.ApplicationIdle);
        System.Windows.Application.Current.Dispatcher.BeginInvoke(() => { if (_running) Flyout.Warm<TrayOverflowFlyout>(); }, DispatcherPriority.ApplicationIdle);
    }

    public static void Stop()
    {
        if (!_running) return;
        _running = false;
        Log.Info("Taskbar: stopping");
        _guard?.Stop();
        _hiding.Wait(3000);   // a hide still on its way must not land after ShowExplorer
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        TaskList.Changed -= SyncTasks;
        TaskList.ActiveChanged -= CheckFullscreen;
        TaskList.Changed -= CheckFullscreen;
        if (_moveHook != IntPtr.Zero) { Native.UnhookWinEvent(_moveHook); _moveHook = IntPtr.Zero; _movePid = 0; }
        _moveDebounce?.Stop();
        SystemStatus.Changed -= TrayChanged;
        foreach (var b in _bars.ToList()) { try { b.Close(); } catch { } }
        _bars.Clear();
        Flyout.CloseAll();
        ThumbnailPreview.Dismiss();
        _tray?.Dispose();
        _tray = null;
        TaskList.Stop();
        if (!App.TestMode) ShowExplorer();
    }

    private static void OnDisplayChanged(object? sender, EventArgs e) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => { if (_running) SyncBars(); });

    /// <summary>A bar for every monitor that should have one, each re-reading its settings.</summary>
    private static void SyncBars()
    {
        var screens = Screen.AllScreens;
        var s = AppSettings.Current.Taskbar;
        if (s.MatchSizes && Array.Find(screens, x => x.Primary) is { } main) MatchSizesTo(s.For(main.DeviceName));
        foreach (var b in _bars.Where(b => !screens.Any(sc => sc.DeviceName == b.Device && s.For(sc.DeviceName).Show)).ToList()) { b.Close(); _bars.Remove(b); }
        foreach (var sc in screens)
        {
            if (!s.For(sc.DeviceName).Show) continue;
            try
            {
                var bar = _bars.Find(b => b.Device == sc.DeviceName);
                if (bar == null) Show(bar = new TaskbarWindow(sc.DeviceName));
                bar.ApplySettings(sc, sc.Primary);
            }
            catch (Exception e) { Failed(sc.DeviceName, e); }
        }
        if (_bars.Count == 0 && screens.Any(sc => s.For(sc.DeviceName).Show)) { Log.Warn("Taskbar: no bar could be made, so Windows' own comes back"); Stop(); return; }
        SyncTasks();
    }

    internal static void SyncTasks() { foreach (var b in _bars) b.SyncTasks(TaskList.Items); }

    /// <summary>The bar the keys are on, or null.</summary>
    public static TaskbarWindow? Keyed => _bars.Find(b => b.Keyed);

    /// <summary>Lends the keyboard to the bar on the monitor of the window that had it, else the main one. False: no bar.</summary>
    public static bool TakeKeys(KeyLoan.Was was)
    {
        if (!_running || _bars.Count == 0) return false;
        var mon = MonitorFromWindow(was.Window, 2 /* NEAREST */);
        var bar = (was.Window != IntPtr.Zero ? _bars.Find(b => b.Monitor == mon) : null) ?? _bars.Find(b => b.IsPrimary) ?? _bars[0];
        bar.TakeKeys(was);
        return bar.Keyed;
    }

    public static IntPtr BarOn(IntPtr monitor)
    {
        foreach (var b in _bars)
            if (b.Monitor == monitor && b.IsVisible) { b.SetFullscreenCovered(false); b.Reveal(); return new WindowInteropHelper(b).Handle; }
        return IntPtr.Zero;
    }

    public static bool IsBar(IntPtr hwnd) => _bars.Exists(b => new WindowInteropHelper(b).Handle == hwnd);

    /// <summary>Where a bar's Start button is, in physical pixels (for lining the Start menu up with it).</summary>
    public static Native.RECT? StartRect(IntPtr hwnd)
    {
        var b = _bars.Find(x => new WindowInteropHelper(x).Handle == hwnd);
        if (b == null || !b.StartButton.IsVisible) return null;
        var tl = b.StartButton.PointToScreen(new System.Windows.Point(0, 0));
        var br = b.StartButton.PointToScreen(new System.Windows.Point(b.StartButton.ActualWidth, b.StartButton.ActualHeight));
        return new Native.RECT { Left = (int)tl.X, Top = (int)tl.Y, Right = (int)br.X, Bottom = (int)br.Y };
    }

    /// <summary>An auto-hidden bar stays up while its flyout is open or the Start menu is.</summary>
    internal static bool KeepsShown(TaskbarWindow bar) => Flyout.OpenOn(bar) || App.IsStartMenuOpen || ThumbnailPreview.IsOpen || TrayView.TrayPopupInFront();

    // ------------------------------------------------------------------ full-screen windows

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr h, System.Text.StringBuilder s, int n);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    // the foreground app's moves and resizes: a video going full screen in a browser changes no foreground window
    private static IntPtr _moveHook;
    private static uint _movePid;
    private static Native.WinEventProc? _moveProc;
    private static DispatcherTimer? _moveDebounce;

    private static void WatchMoves(IntPtr fg)
    {
        Native.GetWindowThreadProcessId(fg, out uint pid);
        if (pid == _movePid) return;
        if (_moveHook != IntPtr.Zero) Native.UnhookWinEvent(_moveHook);
        _movePid = pid; _moveHook = IntPtr.Zero;
        if (pid == 0 || pid == Environment.ProcessId) return;
        _moveDebounce ??= new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Normal, (_, _) => { _moveDebounce!.Stop(); if (_running) CheckFullscreen(); }, System.Windows.Application.Current.Dispatcher);
        _moveProc ??= (_, _, hwnd, idObject, _, _, _) => { if (idObject == 0 && hwnd == Native.GetForegroundWindow() && !_moveDebounce!.IsEnabled) _moveDebounce.Start(); };
        _moveHook = Native.SetWinEventHook(0x800B, 0x800B, IntPtr.Zero, _moveProc, pid, 0, 0);   // EVENT_OBJECT_LOCATIONCHANGE, OUTOFCONTEXT
    }

    /// <summary>On every foreground change, window list change, and when the foreground window moves or resizes: a monitor
    /// whose top window is full screen (game, borderless windowed game, video, F11) gets its bar below it, so hovering the edge
    /// doesn't bring it up, even while another monitor has the focus; every other bar goes back to the top of the always-on-top
    /// windows, so nothing that isn't full screen covers it. The bar in front (Start menu, its own menu) uncovers them all.</summary>
    private static void CheckFullscreen()
    {
        IntPtr fg = Native.GetForegroundWindow();
        WatchMoves(fg);
        bool barInFront = IsBar(fg);
        foreach (var b in _bars)
        {
            var scr = Array.Find(Screen.AllScreens, s => s.DeviceName == b.Device);
            bool covers = !barInFront && scr != null && FullscreenOn(scr.Bounds);
            b.SetFullscreenCovered(covers);
            if (!covers) b.BeOnTop();
        }
    }

    /// <summary>The monitor's top window, from the top of the z-order down, past hidden, minimized and cloaked windows,
    /// overlays and helpers (tool, click-through and no-activate windows: toasts, game overlays) and the bars, is full screen.</summary>
    private static bool FullscreenOn(System.Drawing.Rectangle m)
    {
        for (IntPtr h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero; h = GetWindow(h, 2))   // GW_HWNDNEXT
        {
            if (!IsWindowVisible(h) || TaskList.IsIconic(h) || IsBar(h)) continue;
            if ((Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64() & (0x80 | 0x20 | 0x8000000)) != 0) continue;   // TOOLWINDOW, TRANSPARENT, NOACTIVATE
            if (DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0) continue;   // DWMWA_CLOAKED
            Native.GetWindowRect(h, out var r);
            if (r.Right <= m.Left || r.Left >= m.Right || r.Bottom <= m.Top || r.Top >= m.Bottom) continue;   // on another monitor
            var cls = new System.Text.StringBuilder(64);
            GetClassNameW(h, cls, 64);
            if (cls.ToString() is "Progman" or "WorkerW") return false;   // the desktop
            // shortcut: judged by shape alone, as Windows' own taskbar does (SHQueryUserNotificationState missed borderless windowed
            // games): full screen = covers the monitor without a caption (a maximized captioned window reaches past it too)
            return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom
                && (Native.GetWindowLongPtr(h, -16).ToInt64() & 0xC00000) != 0xC00000;   // GWL_STYLE, WS_CAPTION
        }
        return false;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);

    // ------------------------------------------------------------------ tray

    /// <summary>Explorer's own volume, network and power tray icons (it registers them as ordinary tray icons):
    /// FileHub draws its own, so these would show twice.</summary>
    private static readonly HashSet<string> ExplorerSystemIcons = new(StringComparer.OrdinalIgnoreCase)
        { "7820ae73-23e3-4229-82c1-e41cb67d5b9c", "7820ae74-23e3-4229-82c1-e41cb67d5b9c", "7820ae75-23e3-4229-82c1-e41cb67d5b9c" };

    internal static TrayItem[] TrayItems()
    {
        if (_tray == null) return [];
        var order = AppSettings.Current.Taskbar.TrayOrder;
        return _tray.Items.Where(i => !i.Hidden && i.Image != null && !ExplorerSystemIcons.Contains(i.Key))
            .Concat(SystemIcons())
            .OrderBy(i => order.FindIndex(o => string.Equals(o, ExeName(i), StringComparison.OrdinalIgnoreCase)) is int k && k >= 0 ? k : int.MaxValue)
            .ToArray();
    }

    /// <summary>FileHub's network, volume and battery icons as tray icons of their own (no window: FileHub answers their
    /// clicks), so they can be moved into ^ and reordered like any other.</summary>
    private static IEnumerable<TrayItem> SystemIcons()
    {
        var s = AppSettings.Current.Taskbar;
        if (s.ShowNetwork) yield return Sys(NetworkIcon, GlyphImage(SystemStatus.NetworkGlyph), SystemStatus.NetworkText);
        if (s.ShowVolume) yield return Sys(VolumeIcon, GlyphImage(SystemStatus.VolumeGlyph), SystemStatus.VolumeText + "\nScroll to change, middle-click to mute");
        if (s.ShowBattery && SystemStatus.HasBattery) yield return Sys(BatteryIcon, BatteryImage.Get(SystemStatus.BatteryPercent, SystemStatus.BatteryCharging, IconBrush), SystemStatus.BatteryText);
    }

    internal const string NetworkIcon = "FileHub-Network", VolumeIcon = "FileHub-Volume", BatteryIcon = "FileHub-Battery";

    /// <summary>The Windows page one of those icons opens.</summary>
    internal static string SystemTarget(string key, bool right) => key switch
    {
        NetworkIcon => right ? "ms-settings:network-status" : "ms-availablenetworks:",
        VolumeIcon => right ? "ms-settings:apps-volume" : "ms-settings:sound",   // right: the volume mixer
        _ => "ms-settings:powersleep",
    };

    public static void OpenSystem(string key, bool right)
    {
        var target = SystemTarget(key, right);
        if (!Run(target) && target == "ms-availablenetworks:") Run("ms-settings:network");
    }

    private static TrayItem Sys(string name, ImageSource image, string tip) =>
        new(name, IntPtr.Zero, 0, 0, 0, tip, image, false, true, name, 0, true);

    private static Brush IconBrush => System.Windows.Application.Current.TryFindResource("TextBrush") as Brush ?? Brushes.White;

    private static readonly Dictionary<string, ImageSource> _glyphs = new();

    /// <summary>A Segoe Fluent Icons glyph as a 16 px image in the theme's text colour.</summary>
    private static ImageSource GlyphImage(string glyph)
    {
        var brush = IconBrush;
        string key = glyph + brush;
        if (_glyphs.TryGetValue(key, out var img)) return img;
        var text = new FormattedText(glyph, System.Globalization.CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 16, brush, 1.0);
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new System.Windows.Rect(0, 0, 16, 16))));
        group.Children.Add(new GeometryDrawing(brush, null, text.BuildGeometry(new System.Windows.Point(0, 0))));
        img = new DrawingImage(group);
        img.Freeze();
        return _glyphs[key] = img;
    }

    internal static string ExeName(TrayItem i) => Path.GetFileName(i.Exe);

    /// <summary>A tray icon dragged onto the bar (before <paramref name="before"/>, or at the end) or into the ^ area.</summary>
    internal static void MoveTrayIcon(string exe, string? before, bool onBar)
    {
        var s = AppSettings.Current.Taskbar;
        var names = TrayItems().Select(ExeName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var o in s.TrayOrder) if (!names.Contains(o, StringComparer.OrdinalIgnoreCase)) names.Add(o);   // remembered programs not running now keep their place
        names.RemoveAll(n => string.Equals(n, exe, StringComparison.OrdinalIgnoreCase));
        int at = before == null ? -1 : names.FindIndex(n => string.Equals(n, before, StringComparison.OrdinalIgnoreCase));
        names.Insert(at < 0 ? names.Count : at, exe);
        var item = TrayItems().FirstOrDefault(i => string.Equals(ExeName(i), exe, StringComparison.OrdinalIgnoreCase));
        bool place = item != null && OnBar(item) != onBar;
        // dragging calls this on every mouse move: only redraw when the order or place really changes
        if (!place && names.SequenceEqual(s.TrayOrder, StringComparer.OrdinalIgnoreCase)) return;
        s.TrayOrder = names;
        if (place) s.TrayIcons[exe] = onBar;
        TrayChanged();
    }

    internal static void SyncTasksNow() => SyncTasks();

    /// <summary>"Match taskbar sizes across monitors": every monitor takes this one's height and width.</summary>
    internal static void MatchSizesTo(TaskbarMonitorSettings from)
    {
        foreach (var sc in Screen.AllScreens) { var m = AppSettings.Current.Taskbar.For(sc.DeviceName); m.Height = from.Height; m.Width = from.Width; }
    }

    /// <summary>On the bar, or under ^: FileHub's own choice for that program if any, else Windows' switch for it.</summary>
    internal static bool OnBar(TrayItem i)
    {
        string name = ExeName(i);
        return AppSettings.Current.Taskbar.TrayIcons.TryGetValue(name, out bool show) ? show : i.Promoted;
    }

    internal static void TrayChanged()
    {
        foreach (var b in _bars) b.RefreshTray();
        Flyout.Current<TrayOverflowFlyout>()?.Rebuild();
        foreach (var w in TaskbarSettingsPanel.Live) w.RefreshTrayList();
    }

    // ------------------------------------------------------------------ Windows' taskbars

    /// <summary>Hides Explorer's taskbars and has the main one auto-hide (so it reserves no space even if it shows).</summary>
    private static async void HideExplorer()
    {
        var s = AppSettings.Current.Taskbar;
        IntPtr main = Native.ExplorerTray();
        if (main == IntPtr.Zero) { Log.Warn("Taskbar: Explorer's taskbar not found"); ReserveSpace = true; return; }
        // all of this waits for Explorer to answer, so none of it on the UI thread
        ReserveSpace = false;
        var asked = Task.Run(Native.TaskbarAutoHides);
        _hiding = asked;
        bool before = await asked;
        if (!_running) return;
        if (s.ExplorerAutoHideBefore == null) { s.ExplorerAutoHideBefore = before; AppSettings.Current.Save(); }
        var hiding = Task.Run(() => StartupLog.Timed("hiding Windows' taskbar", () =>
        {
            SetExplorerAutoHide(main, true);
            foreach (var h in Native.ExplorerTrays()) Suppress(h);
        }));
        _hiding = hiding;
        await hiding;
        if (!_running) return;
        HookExplorerShow();
        _guard?.Start();
        await FirstBars;   // not placed half made
        // only now does FileHub's bar reserve its space: Explorer's has let go of the edge
        ReserveSpace = true;
        StartupLog.Timed("reserving the taskbar's space", () => { foreach (var b in _bars) b.Place(); });
    }

    private static Task _hiding = Task.CompletedTask;
    /// <summary>False while Windows' taskbar is still being hidden: the bars show, without reserving space yet.</summary>
    internal static bool ReserveSpace { get; private set; } = true;

    private static void ShowExplorer()
    {
        if (_showHook != IntPtr.Zero) { Native.UnhookWinEvent(_showHook); _showHook = IntPtr.Zero; }
        var s = AppSettings.Current.Taskbar;
        foreach (var h in Native.ExplorerTrays()) Unsuppress(h);
        if (s.ExplorerAutoHideBefore == false && Native.ExplorerTray() is var main && main != IntPtr.Zero) SetExplorerAutoHide(main, false);
        s.ExplorerAutoHideBefore = null;
        AppSettings.Current.Save();
    }

    /// <summary>FileHub's taskbar is off, but Windows' is hidden (FileHub crashed or was killed while it ran): show it.</summary>
    private static void GiveBackIfHidden()
    {
        var trays = Native.ExplorerTrays();
        if (trays.Count == 0 || trays.All(h => IsWindowVisible(h) && !Suppressed(h))) { if (AppSettings.Current.Taskbar.ExplorerAutoHideBefore != null) ShowExplorer(); return; }
        Log.Info("Taskbar: Windows' taskbar was left hidden; showing it again");
        ShowExplorer();
    }

    /// <summary>Last chance when FileHub is going down: Windows' taskbars back, from any thread.</summary>
    public static void EmergencyRestore()
    {
        if (!_running || App.TestMode) return;
        foreach (var h in Native.ExplorerTrays()) Unsuppress(h);
    }

    /// <summary>Hidden, and an empty window region on top: Explorer shows its taskbar again whenever it likes (its own
    /// auto-hide reveals it when the pointer reaches the edge), but with no region it can't be seen or clicked.</summary>
    private static void Suppress(IntPtr h)
    {
        if (!Suppressed(h)) SetWindowRgn(h, CreateRectRgn(0, 0, 0, 0), true);   // the system owns the region from here
        if (IsWindowVisible(h)) ShowWindow(h, 0);   // SW_HIDE
    }

    private static void Unsuppress(IntPtr h)
    {
        if (Suppressed(h)) SetWindowRgn(h, IntPtr.Zero, true);
        ShowWindow(h, 8);   // SW_SHOWNA
    }

    /// <summary>Has FileHub's empty region (Explorer sets none of its own on its taskbars).</summary>
    private static bool Suppressed(IntPtr h)
    {
        IntPtr r = CreateRectRgn(0, 0, 0, 0);
        try { return GetWindowRgn(h, r) == 1; }   // NULLREGION
        finally { DeleteObject(r); }
    }

    private static void SetExplorerAutoHide(IntPtr main, bool on)
    {
        var d = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = main, lParam = (IntPtr)(on ? 3 : 2) };   // ABS_AUTOHIDE | ABS_ALWAYSONTOP
        SHAppBarMessage(10, ref d);   // ABM_SETSTATE
    }

    /// <summary>Explorer shows its taskbar again now and then (display changes, settings): hide it the moment it does.</summary>
    private static void HookExplorerShow()
    {
        IntPtr main = Native.ExplorerTray();
        if (main == IntPtr.Zero) return;
        Native.GetWindowThreadProcessId(main, out uint pid);
        if (pid == _showHookPid && _showHook != IntPtr.Zero) return;
        if (_showHook != IntPtr.Zero) Native.UnhookWinEvent(_showHook);
        _showProc ??= (_, _, hwnd, idObject, _, _, _) =>
        {
            if (idObject != 0 || !_running || !Native.ExplorerTrays().Contains(hwnd)) return;
            Suppress(hwnd);
            _tray?.TakeTopSoon();   // showing it also put Explorer's taskbar back in front of FileHub's tray window
        };
        _showHook = Native.SetWinEventHook(0x8002, 0x8002, IntPtr.Zero, _showProc, pid, 0, 0);   // EVENT_OBJECT_SHOW, Explorer only
        _showHookPid = pid;
    }

    /// <summary>Every few seconds: Explorer restarted (new process, new taskbars) or showed one without an event.</summary>
    private static void Guard()
    {
        if (!_running || App.TestMode) return;
        var trays = Native.ExplorerTrays();
        if (trays.Any(h => !Suppressed(h)))
        {
            Log.Info("Taskbar: hiding Windows' taskbar again (Explorer restarted or a new monitor)");
            if (Native.ExplorerTray() is var main && main != IntPtr.Zero) SetExplorerAutoHide(main, true);
        }
        foreach (var h in trays) Suppress(h);
        HookExplorerShow();
    }

    // ------------------------------------------------------------------ actions

    public static bool Run(string file, string? args = null)
    {
        if (App.TestMode) { Log.Info($"Test taskbar: would start {file} {args}"); return true; }   // a test key never starts a program
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file, args ?? "") { UseShellExecute = true, WorkingDirectory = Core.Shell.ShellUtil.StartFolder(file) }); return true; }
        catch (Exception e) { Log.Warn($"Taskbar: couldn't start {file}: {e.Message}"); return false; }
    }

    public static void ShowDesktop() => Chord(0x5B, 0x44);   // Win+D

    /// <summary>Presses the keys down in order and lets go in reverse (Win+A, Win+X …). FileHub's own keyboard hook lets
    /// injected keys through, so Windows gets them.</summary>
    public static void Chord(params ushort[] vks)
    {
        if (App.TestMode) { Log.Info("Test taskbar: would press " + string.Join("+", vks.Select(v => v.ToString("X2")))); return; }   // it would reach the owner's desktop
        var inputs = new Native.INPUT[vks.Length * 2];
        for (int i = 0; i < vks.Length; i++)
        {
            inputs[i].type = Native.INPUT_KEYBOARD; inputs[i].u.ki.wVk = vks[i];
            var up = vks.Length * 2 - 1 - i;
            inputs[up].type = Native.INPUT_KEYBOARD; inputs[up].u.ki.wVk = vks[i]; inputs[up].u.ki.dwFlags = Native.KEYEVENTF_KEYUP;
        }
        Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Native.INPUT>());
    }

    [StructLayout(LayoutKind.Sequential)] private struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint uCallbackMessage, uEdge; public Native.RECT rc; public IntPtr lParam; }
    [DllImport("shell32.dll")] private static extern uint SHAppBarMessage(uint msg, ref APPBARDATA data);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);
    [DllImport("user32.dll")] private static extern int GetWindowRgn(IntPtr h, IntPtr rgn);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
}
