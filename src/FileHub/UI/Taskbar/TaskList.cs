using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileHub.Core.Shell;
using FileHub.Platform;
using FileHub.UI.Common;

namespace FileHub.UI.Taskbar;

/// <summary>A window that gets a taskbar button.</summary>
public sealed class TaskItem : ObservableObject
{
    private readonly IntPtr _hwnd;
    /// <summary>The window (a group's first window).</summary>
    public IntPtr Hwnd { get => Members is { Count: > 0 } m ? m[0].Hwnd : _hwnd; init => _hwnd = value; }
    /// <summary>When it last came to the front (Environment.TickCount64).</summary>
    public long ActivatedAt { get; set; }

    /// <summary>A grouped button's windows (two or more of one app); null for a single window or a pin.</summary>
    public IReadOnlyList<TaskItem>? Members { get; private set; }

    public void SetMembers(List<TaskItem> members)
    {
        if (Members != null) foreach (var o in Members) o.PropertyChanged -= MemberChanged;
        Members = members;
        foreach (var o in members) o.PropertyChanged += MemberChanged;
        MemberChanged(null, null);
    }

    private void MemberChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs? e)
    {
        if (Members is not { Count: > 0 } m) return;
        IsActive = m.Any(x => x.IsActive);
        IsFlashing = m.Any(x => x.IsFlashing);
        IsMinimized = m.All(x => x.IsMinimized);
        Icon = m[0].Icon;
    }

    private string _title = "";
    private ImageSource? _icon;
    private bool _active, _flashing, _minimized;
    public string Title { get => _title; set => Set(ref _title, value); }
    public ImageSource? Icon { get => _icon; set => Set(ref _icon, value); }
    public bool IsActive { get => _active; set => Set(ref _active, value); }
    public bool IsFlashing { get => _flashing; set => Set(ref _flashing, value); }
    public bool IsMinimized { get => _minimized; set => Set(ref _minimized, value); }
    /// <summary>The monitor it's on (its restored position when minimized).</summary>
    public IntPtr Monitor { get; set; }

    /// <summary>A pinned app with no window open (Hwnd is zero): <see cref="PinPath"/> starts it.</summary>
    public bool IsPin { get; init; }
    public string PinPath { get; init; } = "";
    /// <summary>Tooltip: a pin's name (a window's title shows in its thumbnail instead).</summary>
    public string? Tip => IsPin ? Title : null;

    private string? _exe, _appId;
    /// <summary>The program file (a window's process, a pin's target), read once.</summary>
    public string Exe { get => _exe ??= Hwnd != IntPtr.Zero ? TaskList.ExeOf(Hwnd) : ""; init => _exe = value; }
    /// <summary>Its AppUserModelID (the window's own or its Store app's; a pin's shortcut's), "" if none.</summary>
    public string AppId { get => _appId ??= Hwnd != IntPtr.Zero ? TaskList.AppIdOf(Hwnd) ?? JumpList.PackagedAppId(Hwnd) ?? "" : ""; init => _appId = value; }
}

/// <summary>
/// The windows that get taskbar buttons, in the order they opened, on the UI thread. Kept current by the shell hook
/// (created, destroyed, title/icon redrawn, flashing, moved to another monitor) and WinEvents (foreground, minimize,
/// cloak = virtual desktop switches). Any change re-reads the window list (EnumWindows, well under a millisecond)
/// and diffs it, so a missed event can't leave a stale button.
/// </summary>
public static class TaskList
{
    public static ObservableCollection<TaskItem> Items { get; } = new();
    /// <summary>Raised after windows came, went or changed monitor.</summary>
    public static event Action? Changed;
    public static IntPtr Active { get; private set; }
    /// <summary>Raised when another window comes to the front (FileHub's own bars and flyouts aside).</summary>
    public static event Action? ActiveChanged;

    private static HwndSource? _hookWindow;
    private static uint _shellHookMsg;
    private static readonly List<IntPtr> _winEventHooks = new();
    private static Native.WinEventProc? _winEventProc;
    private static DispatcherTimer? _debounce;

    public static void Start()
    {
        if (_hookWindow != null) return;
        // a hidden top-level window (shell hook messages aren't sent to message-only ones)
        _hookWindow = new HwndSource(new HwndSourceParameters("FileHub taskbar hook") { WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x80, Width = 0, Height = 0 });
        _hookWindow.AddHook(WndProc);
        _shellHookMsg = RegisterWindowMessageW("SHELLHOOK");
        if (!RegisterShellHookWindow(_hookWindow.Handle)) Log.Warn("Taskbar: RegisterShellHookWindow failed");
        _winEventProc = OnWinEvent;
        foreach (var (a, b) in new[] { (3u, 3u), (0x16u, 0x17u), (0x8017u, 0x8018u) })   // foreground; minimize start/end; cloaked/uncloaked
            _winEventHooks.Add(Native.SetWinEventHook(a, b, IntPtr.Zero, _winEventProc, 0, 0, 0));   // OUTOFCONTEXT (own process too: FileHub Explorer windows get buttons)
        _debounce = new DispatcherTimer(TimeSpan.FromMilliseconds(30), DispatcherPriority.Normal, (_, _) => { _debounce!.Stop(); Refresh(); }, Dispatcher.CurrentDispatcher);
        _debounce.Stop();
        Active = Native.GetForegroundWindow();
        Refresh();
    }

    public static void Stop()
    {
        foreach (var h in _winEventHooks) Native.UnhookWinEvent(h);
        _winEventHooks.Clear();
        if (_hookWindow != null) { DeregisterShellHookWindow(_hookWindow.Handle); _hookWindow.Dispose(); _hookWindow = null; }
        _debounce?.Stop();
        Items.Clear();
    }

    private static void Soon() { if (_debounce is { IsEnabled: false } d) d.Start(); }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != _shellHookMsg || _shellHookMsg == 0) return IntPtr.Zero;
        int code = wParam.ToInt32();
        switch (code & 0x7FFF)
        {
            case 4: SetActive(lParam); break;   // HSHELL_WINDOWACTIVATED (| 0x8000 = RUDEAPPACTIVATED)
            case 6:   // HSHELL_REDRAW: title or icon changed; | 0x8000 = HSHELL_FLASH
                if (Find(lParam) is { } t)
                {
                    t.Title = TitleOf(lParam);
                    if ((code & 0x8000) != 0) { if (lParam != Active) t.IsFlashing = true; }
                    else LoadIconAsync(t);
                }
                else Soon();
                break;
            default: Soon(); break;   // created, destroyed, replaced, monitor changed …
        }
        return IntPtr.Zero;
    }

    private static void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0) return;   // OBJID_WINDOW only
        if (ev == 3) SetActive(hwnd);
        else if (Find(hwnd) is { } t && ev is 0x16 or 0x17) t.IsMinimized = ev == 0x16;
        Soon();
    }

    private static void SetActive(IntPtr hwnd)
    {
        // FileHub's own taskbars, flyouts and menus don't count: clicking a button must still see the app as active
        if (hwnd != IntPtr.Zero && Native.GetWindowThreadProcessId(hwnd, out uint pid) != 0 && pid == Environment.ProcessId && Find(hwnd) == null) return;
        Active = hwnd;
        foreach (var t in Items) { t.IsActive = t.Hwnd == hwnd; if (t.IsActive) { t.IsFlashing = false; t.IsMinimized = false; t.ActivatedAt = Environment.TickCount64; } }
        ActiveChanged?.Invoke();
    }

    public static TaskItem? Find(IntPtr hwnd) { foreach (var t in Items) if (t.Hwnd == hwnd) return t; return null; }

    /// <summary>Re-reads which windows get buttons; keeps the order of those already there, adds new ones at the end.</summary>
    public static void Refresh()
    {
        var now = new List<IntPtr>();
        EnumWindows((h, _) => { if (IsTaskWindow(h)) now.Add(h); return true; }, IntPtr.Zero);
        var set = new HashSet<IntPtr>(now);
        bool changed = false;
        for (int i = Items.Count - 1; i >= 0; i--) if (!set.Contains(Items[i].Hwnd)) { Items.RemoveAt(i); changed = true; }
        now.Reverse();   // EnumWindows goes top to bottom; the oldest-looking order for a first fill is bottom first
        foreach (var h in now)
        {
            var t = Find(h);
            var mon = MonitorOf(h);
            if (t == null)
            {
                t = new TaskItem { Hwnd = h, Title = TitleOf(h), IsActive = h == Active, IsMinimized = IsIconic(h), Monitor = mon };
                Insert(t);
                LoadIconAsync(t);
                changed = true;
            }
            else
            {
                if (t.Monitor != mon) { t.Monitor = mon; changed = true; }
                t.IsMinimized = IsIconic(h);
            }
        }
        if (changed) Changed?.Invoke();
    }

    private static string Key(TaskItem t) => t.AppId.Length > 0 ? t.AppId : t.Exe;
    private static int Rank(TaskItem t) => FileHub.Core.Settings.AppSettings.Current.Taskbar.TaskOrder.FindIndex(k => string.Equals(k, Key(t), StringComparison.OrdinalIgnoreCase));

    /// <summary>A new window goes where its app was last put (after that app's other windows); apps never ordered go last.</summary>
    private static void Insert(TaskItem t)
    {
        int rank = Rank(t), at = Items.Count;
        if (rank >= 0)
            for (int i = 0; i < Items.Count; i++) { int r = Rank(Items[i]); if (r < 0 || r > rank) { at = i; break; } }
        Items.Insert(at, t);
    }

    /// <summary>Remembers the current order by app (after a drag), keeping the places of apps not open now.</summary>
    public static void SaveOrder()
    {
        var s = FileHub.Core.Settings.AppSettings.Current;
        var keys = Items.Select(Key).Where(k => k.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        keys.AddRange(s.Taskbar.TaskOrder.Where(k => !keys.Contains(k, StringComparer.OrdinalIgnoreCase)));
        s.Taskbar.TaskOrder = keys;
        s.Save();
    }

    /// <summary>Windows' own rules: visible, not cloaked (another virtual desktop), and either WS_EX_APPWINDOW or an
    /// unowned window that isn't a tool window or a no-activate one.</summary>
    private static bool IsTaskWindow(IntPtr h)
    {
        if (!IsWindowVisible(h)) return false;
        long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
        if ((ex & 0x40000) == 0)   // WS_EX_APPWINDOW
        {
            if ((ex & 0x80) != 0 || (ex & Native.WS_EX_NOACTIVATE) != 0) return false;   // WS_EX_TOOLWINDOW
            if (GetWindow(h, 4) != IntPtr.Zero) return false;   // GW_OWNER
        }
        if (DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0) return false;   // DWMWA_CLOAKED
        if (GetWindowTextLengthW(h) == 0) return false;
        string cls = ClassOf(h);
        return cls is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd");
    }

    private static IntPtr MonitorOf(IntPtr h)
    {
        if (IsIconic(h))
        {
            var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
            if (GetWindowPlacement(h, ref wp)) return MonitorFromRect(ref wp.rcNormalPosition, 2);
        }
        return MonitorFromWindow(h, 2);   // MONITOR_DEFAULTTONEAREST
    }

    public static string TitleOf(IntPtr h)
    {
        int n = GetWindowTextLengthW(h);
        if (n <= 0) return "";
        var sb = new StringBuilder(n + 1);
        GetWindowTextW(h, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string ClassOf(IntPtr h) { var sb = new StringBuilder(64); GetClassNameW(h, sb, 64); return sb.ToString(); }

    // ------------------------------------------------------------------ icons

    /// <summary>Off the UI thread (a hung window would stall WM_GETICON): the window's own icon, then its class icon,
    /// then a Store app's or the program file's.</summary>
    private static void LoadIconAsync(TaskItem t)
    {
        var d = Dispatcher.CurrentDispatcher;
        IntPtr h = t.Hwnd;
        Task.Run(() =>
        {
            ImageSource? img = null;
            try
            {
                IntPtr hi = IntPtr.Zero;
                foreach (int which in new[] { 1, 2, 0 })   // ICON_BIG (crisp at 24 px), ICON_SMALL2, ICON_SMALL
                    if (SendMessageTimeoutW(h, 0x7F, (IntPtr)which, IntPtr.Zero, 2, 200, out hi) != IntPtr.Zero && hi != IntPtr.Zero) break;
                if (hi == IntPtr.Zero) hi = GetClassLongPtrW(h, -14);   // GCLP_HICON
                if (hi == IntPtr.Zero) hi = GetClassLongPtrW(h, -34);   // GCLP_HICONSM
                if (hi != IntPtr.Zero)
                {
                    try { var b = Imaging.CreateBitmapSourceFromHIcon(hi, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); b.Freeze(); img = b; } catch { }
                }
                if (img == null && AppIdOf(h) is { } aumid) img = ShellImaging.FromShell(@"shell:AppsFolder\" + aumid, 32, Native.SIIGBF_ICONONLY);
                if (img == null && ExeOf(h) is { Length: > 0 } exe) img = ShellImaging.FromShell(exe, 32, Native.SIIGBF_ICONONLY);
                img?.Freeze();
            }
            catch (Exception e) { Log.Warn("Taskbar icon: " + e.Message); }
            if (img != null) d.BeginInvoke(() => t.Icon = img);
        });
    }

    /// <summary>The window's AppUserModelID (Store apps, and programs that set one), or null.</summary>
    public static string? AppIdOf(IntPtr h)
    {
        var iid = Native.IID_IPropertyStore;
        if (SHGetPropertyStoreForWindow(h, ref iid, out var store) != 0 || store == null) return null;
        try
        {
            var key = new Native.PROPERTYKEY(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
            if (store.GetValue(ref key, out var pv) != 0) return null;
            try { return Native.PropVariantToStringAlloc(ref pv, out IntPtr s) == 0 ? TakeString(s) : null; }
            finally { Native.PropVariantClear(ref pv); }
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    private static string? TakeString(IntPtr s) { try { var r = Marshal.PtrToStringUni(s); return string.IsNullOrEmpty(r) ? null : r; } finally { Native.CoTaskMemFree(s); } }

    public static string ExeOf(IntPtr h)
    {
        Native.GetWindowThreadProcessId(h, out uint pid);
        IntPtr p = OpenProcess(0x1000, false, pid);
        if (p == IntPtr.Zero) return "";
        try { var sb = new StringBuilder(1024); int n = sb.Capacity; return QueryFullProcessImageNameW(p, 0, sb, ref n) ? sb.ToString() : ""; }
        finally { CloseHandle(p); }
    }

    // ------------------------------------------------------------------ actions

    /// <summary>A button click: the active window minimizes, any other comes to the front (restored if minimized).</summary>
    public static void Click(TaskItem t)
    {
        if (t.Hwnd == Active && !IsIconic(t.Hwnd)) { ShowWindowAsync(t.Hwnd, 6); return; }   // SW_MINIMIZE
        Activate(t.Hwnd);
    }

    public static void Activate(IntPtr h)
    {
        if (IsIconic(h)) ShowWindowAsync(h, 9);   // SW_RESTORE
        if (!Native.ForceForeground(h)) SwitchToThisWindow(h, true);
    }

    public static void Command(IntPtr h, int sc) => PostMessageW(h, 0x112, (IntPtr)sc, IntPtr.Zero);   // WM_SYSCOMMAND

    // ------------------------------------------------------------------ Win32

    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] private struct WINDOWPLACEMENT { public int length, flags, showCmd; public Native.POINT min, max; public Native.RECT rcNormalPosition; }
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr l);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT wp);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref Native.RECT r, uint flags);
    [DllImport("user32.dll")] private static extern bool RegisterShellHookWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool DeregisterShellHookWindow(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string s);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeoutW(IntPtr h, uint m, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr result);
    [DllImport("user32.dll")] private static extern IntPtr GetClassLongPtrW(IntPtr h, int index);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern void SwitchToThisWindow(IntPtr h, bool altTab);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr h, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out Native.IPropertyStore store);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr h, int flags, StringBuilder sb, ref int len);
}
