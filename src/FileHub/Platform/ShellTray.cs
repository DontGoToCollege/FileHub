using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace FileHub.Platform;

/// <summary>One notification-area icon as FileHub's taskbar shows it (immutable: a change makes a new one).</summary>
public sealed record TrayItem(string Key, IntPtr HWnd, uint Id, uint CallbackMessage, uint Version, string Tip,
    ImageSource? Image, bool Hidden, bool ShowTip, string Exe, uint Pid, bool Promoted);

/// <summary>
/// Collects tray icons for FileHub's taskbar. Shell_NotifyIcon sends every icon change to the first top-level
/// "Shell_TrayWnd" window FindWindow returns, so this owns a hidden window of that class kept above Explorer's in
/// the topmost band, on its own thread (a busy UI never blocks programs updating their icons). Everything it gets is
/// passed on to Explorer too, so Explorer's own icon list, its notifications and appbar bookkeeping stay right, and
/// turning this off is just destroying the window. Programs re-add their icons when it starts (TaskbarCreated).
/// The same trick RetroBar/ManagedShell use.
/// </summary>
internal sealed class ShellTray : IDisposable
{
    public event Action? Changed;   // raised on the tray thread
    public TrayItem[] Items => _snapshot;
    /// <summary>Where each icon is on screen (physical pixels), kept up to date by the taskbar, for Shell_NotifyIconGetRect.</summary>
    public readonly ConcurrentDictionary<string, Native.RECT> Rects = new();

    private volatile TrayItem[] _snapshot = [];
    private readonly List<TrayItem> _items = new();   // tray thread only
    private Thread? _thread;
    private IntPtr _hwnd;
    private bool _warned;
    private WndProcDelegate? _proc;
    private static readonly uint TaskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    private Dictionary<string, List<(uint? Uid, bool Promoted)>> _windowsPromoted = new(StringComparer.OrdinalIgnoreCase);

    public void Start()
    {
        if (_thread != null) return;
        var ready = new ManualResetEventSlim();
        _thread = new Thread(() => Loop(ready)) { IsBackground = true, Name = "Tray icons" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait(3000);
    }

    /// <summary>Puts the tray window back above Explorer's (thread-safe; done on the tray thread).</summary>
    public void TakeTopSoon() { if (_hwnd != IntPtr.Zero) PostMessageW(_hwnd, WM_TAKETOP, IntPtr.Zero, IntPtr.Zero); }

    public void Dispose()
    {
        if (_hwnd != IntPtr.Zero) PostMessageW(_hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        _thread?.Join(2000);
        _thread = null;
    }

    private void Loop(ManualResetEventSlim ready)
    {
        try
        {
            _proc = WndProc;
            var wc = new WNDCLASSEX { cbSize = Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                hInstance = Native.GetModuleHandleW(null), lpszClassName = "Shell_TrayWnd" };
            if (RegisterClassExW(ref wc) == 0) Log.Warn("Tray: RegisterClass failed " + Marshal.GetLastWin32Error());
            _hwnd = CreateWindowExW(WS_EX_TOPMOST | WS_EX_TOOLWINDOW, "Shell_TrayWnd", "", WS_POPUP, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero) { Log.Warn("Tray: CreateWindow failed " + Marshal.GetLastWin32Error()); return; }
            ReadWindowsPromoted();
            BeFirst(announce: true);
            SetTimer(_hwnd, (UIntPtr)1, 2000, IntPtr.Zero);
        }
        finally { ready.Set(); }
        while (Native.GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0) { Native.TranslateMessage(ref msg); Native.DispatchMessageW(ref msg); }
        _hwnd = IntPtr.Zero;
        UnregisterClassW("Shell_TrayWnd", Native.GetModuleHandleW(null));
    }

    /// <summary>Puts this window above Explorer's so FindWindow finds it; then asks every program to re-add its icons.</summary>
    private bool _announceOwed;

    private void BeFirst(bool announce)
    {
        SetWindowPos(_hwnd, (IntPtr)(-1), 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);   // HWND_TOPMOST: top of the topmost band
        if (Native.FindWindowW("Shell_TrayWnd", null) != _hwnd)
        {
            if (!_warned) Log.Warn("Tray: Explorer's taskbar is still found first; retrying every 2 s");
            _warned = true;
            _announceOwed |= announce;   // programs re-add their icons only when asked: ask once this window is found first
            return;
        }
        _warned = false;
        if (announce || _announceOwed)
        {
            if (_announceOwed) Log.Info("Tray: found first now; asking programs to re-add their icons");
            _announceOwed = false;
            SendNotifyMessageW((IntPtr)0xFFFF, TaskbarCreated, IntPtr.Zero, IntPtr.Zero);   // HWND_BROADCAST
        }
    }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            switch (msg)
            {
                case WM_COPYDATA:
                    var cds = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);
                    if (cds.dwData == 1) { bool ok = OnNotify(cds); Forward(msg, wParam, lParam); return ok ? 1 : 0; }
                    if (cds.dwData == 3) return IconRect(cds);
                    return Forward(msg, wParam, lParam);   // 0 = SHAppBarMessage: Explorer keeps the appbar list and work areas
                case WM_TAKETOP: if (Native.FindWindowW("Shell_TrayWnd", null) != _hwnd) BeFirst(announce: false); return IntPtr.Zero;
                case WM_TIMER:
                    // Explorer puts its taskbar back in front now and then: take the top again quietly (programs already
                    // know their icons; announcing TaskbarCreated each time would have them all re-add every few seconds)
                    if (Native.FindWindowW("Shell_TrayWnd", null) != _hwnd) BeFirst(announce: false);
                    if (_items.RemoveAll(i => !IsWindow(i.HWnd)) > 0) Publish();
                    return IntPtr.Zero;
                case WM_CLOSE: DestroyWindow(hwnd); return IntPtr.Zero;
                case WM_DESTROY: PostQuitMessage(0); return IntPtr.Zero;
            }
            if (msg == TaskbarCreated)
            {
                // Explorer restarted (its new taskbar may now be found first), or our own announcement coming back
                if (Native.FindWindowW("Shell_TrayWnd", null) != _hwnd) { Log.Info("Tray: Explorer restarted"); ReadWindowsPromoted(); BeFirst(announce: true); }
                return IntPtr.Zero;
            }
            // what programs send the taskbar itself (WM_COMMAND show desktop, WM_USER messages, registered ones) still goes to Explorer
            if (msg == WM_COMMAND || msg >= WM_USER) return Forward(msg, wParam, lParam);
        }
        catch (Exception e) { Log.Warn("Tray: " + e.Message); }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private static IntPtr Forward(uint msg, IntPtr w, IntPtr l)
    {
        IntPtr explorer = Native.ExplorerTray();
        if (explorer == IntPtr.Zero) return IntPtr.Zero;
        SendMessageTimeoutW(explorer, msg, w, l, SMTO_ABORTIFHUNG, 3000, out IntPtr result);
        return result;
    }

    // ------------------------------------------------------------------ Shell_NotifyIcon

    private bool OnNotify(COPYDATASTRUCT cds)
    {
        int full = Marshal.SizeOf<TRAYDATA>();
        IntPtr buf = Marshal.AllocHGlobal(full);
        try
        {
            // old programs send a shorter NOTIFYICONDATA: read what came and leave the rest zero
            unsafe { new Span<byte>((void*)buf, full).Clear(); }
            unsafe { Buffer.MemoryCopy((void*)cds.lpData, (void*)buf, full, Math.Min(full, cds.cbData)); }
            var d = Marshal.PtrToStructure<TRAYDATA>(buf);
            if (d.dwSignature != 0x34753423) return false;
            var n = d.nid;
            var hwnd = new IntPtr((int)n.hWnd);
            bool hasGuid = (n.uFlags & NIF_GUID) != 0 && n.guidItem != Guid.Empty;
            string key = hasGuid ? n.guidItem.ToString() : $"{hwnd}:{n.uID}";
            int at = _items.FindIndex(i => i.Key == key || (!hasGuid && i.HWnd == hwnd && i.Id == n.uID));
            switch (d.dwMessage)
            {
                case NIM_ADD:
                case NIM_MODIFY:
                    // an unknown icon that changes is taken in too: programs that ignore TaskbarCreated show up at their next update
                    if (at < 0 && (d.dwMessage == NIM_ADD || (n.uFlags & NIF_ICON) != 0))
                    {
                        GetWindowThreadProcessId(hwnd, out uint pid);
                        string exe = ExePath(pid);
                        _items.Add(new TrayItem(key, hwnd, n.uID, 0, 0, "", null, false, false, exe, pid, IsPromoted(exe, n.uID)));
                        at = _items.Count - 1;
                    }
                    if (at < 0) return false;
                    var it = _items[at];
                    if ((n.uFlags & NIF_MESSAGE) != 0) it = it with { CallbackMessage = n.uCallbackMessage };
                    if ((n.uFlags & NIF_ICON) != 0) it = it with { Image = ToImage(new IntPtr((int)n.hIcon)) };
                    if ((n.uFlags & NIF_TIP) != 0) it = it with { Tip = n.szTip ?? "" };
                    if ((n.dwStateMask & NIS_HIDDEN) != 0 && (n.uFlags & NIF_STATE) != 0) it = it with { Hidden = (n.dwState & NIS_HIDDEN) != 0 };
                    it = it with { ShowTip = (n.uFlags & NIF_SHOWTIP) != 0 || it.Version < 4 };
                    _items[at] = it;
                    break;
                case NIM_DELETE:
                    if (at < 0) return false;
                    _items.RemoveAt(at);
                    Rects.TryRemove(key, out _);
                    break;
                case NIM_SETVERSION:
                    if (at < 0) return false;
                    _items[at] = _items[at] with { Version = n.uVersion, ShowTip = n.uVersion < 4 || _items[at].ShowTip };
                    return true;   // nothing to show
                default: return true;
            }
            Publish();
            return true;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private void Publish() { _snapshot = _items.ToArray(); Changed?.Invoke(); }

    /// <summary>Shell_NotifyIconGetRect: programs ask where their icon is to put their pop-up beside it.</summary>
    private IntPtr IconRect(COPYDATASTRUCT cds)
    {
        if (cds.cbData < Marshal.SizeOf<ICONIDENTIFIER>()) return IntPtr.Zero;
        var id = Marshal.PtrToStructure<ICONIDENTIFIER>(cds.lpData);
        var hwnd = new IntPtr((int)id.hWnd);
        var it = _items.Find(i => id.guidItem != Guid.Empty ? i.Key == id.guidItem.ToString() : i.HWnd == hwnd && i.Id == id.uID);
        if (it == null || !Rects.TryGetValue(it.Key, out var r)) return IntPtr.Zero;
        return id.dwMessage == 1 ? MakeLong(r.Left, r.Top) : MakeLong(r.Right, r.Bottom);
    }

    private static IntPtr MakeLong(int lo, int hi) => (IntPtr)(int)((ushort)lo | ((uint)(ushort)hi << 16));

    private static ImageSource? ToImage(IntPtr hIcon)
    {
        if (hIcon == IntPtr.Zero) return null;
        try
        {
            var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        catch { return null; }   // the program destroyed it already
    }

    private static string ExePath(uint pid)
    {
        IntPtr h = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
        if (h == IntPtr.Zero) return "";
        try
        {
            var sb = new System.Text.StringBuilder(1024);
            int len = sb.Capacity;
            return QueryFullProcessImageNameW(h, 0, sb, ref len) ? sb.ToString() : "";
        }
        finally { CloseHandle(h); }
    }

    // ------------------------------------------------------------------ Windows' own "show on taskbar" switches

    /// <summary>Settings → Personalization → Taskbar → Other system tray icons, kept by Windows 11 in
    /// HKCU\Control Panel\NotifyIconSettings (one key per icon: ExecutablePath, UID, IsPromoted).</summary>
    private void ReadWindowsPromoted()
    {
        var map = new Dictionary<string, List<(uint?, bool)>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
            if (root != null)
                foreach (var name in root.GetSubKeyNames())
                {
                    using var k = root.OpenSubKey(name);
                    if (k?.GetValue("ExecutablePath") is not string path) continue;
                    path = ExpandKnownFolder(path);
                    if (!map.TryGetValue(path, out var list)) map[path] = list = new();
                    list.Add((k.GetValue("UID") is int uid ? (uint)uid : null, k.GetValue("IsPromoted") is int p && p != 0));
                }
        }
        catch (Exception e) { Log.Warn("Tray: couldn't read Windows' tray icon settings: " + e.Message); }
        _windowsPromoted = map;
    }

    private bool IsPromoted(string exe, uint uid)
    {
        if (exe.Length == 0) return false;
        if (!_windowsPromoted.ContainsKey(exe)) ReadWindowsPromoted();   // Windows adds a key when an icon first appears
        if (!_windowsPromoted.TryGetValue(exe, out var list)) return false;
        foreach (var (u, p) in list) if (u == uid) return p;
        return list.Exists(e => e.Promoted);
    }

    /// <summary>"{6D809377-...}\App\app.exe" → "C:\Program Files\App\app.exe".</summary>
    private static string ExpandKnownFolder(string path)
    {
        if (path.Length < 38 || path[0] != '{' || !Guid.TryParse(path[..38], out var g)) return path;
        return Native.GetKnownFolder(g) is { } dir ? dir + path[38..] : path;
    }

    // ------------------------------------------------------------------ clicks, passed to the icon's program

    /// <summary>Sends a mouse message to the icon's program the way Explorer does for its NOTIFYICON version.
    /// <paramref name="x"/>/<paramref name="y"/> are the cursor in screen pixels.</summary>
    public static void Send(TrayItem i, uint mouseMsg, int x, int y)
    {
        if (i.CallbackMessage == 0) return;
        if (i.Version >= 4) PostMessageW(i.HWnd, i.CallbackMessage, MakeLong(x, y), MakeLong((int)mouseMsg, (int)i.Id));
        else PostMessageW(i.HWnd, i.CallbackMessage, (IntPtr)i.Id, (IntPtr)mouseMsg);
    }

    /// <summary>A full click: lets the program take the foreground (its menu or window must come to the front), then
    /// down, up and the version 3+ follow-up (NIN_SELECT after a left click, WM_CONTEXTMENU after a right one).</summary>
    public static void Click(TrayItem i, bool right, bool dbl, int x, int y)
    {
        AllowSetForegroundWindow(i.Pid);
        if (dbl) { Send(i, right ? 0x206u : 0x203u, x, y); return; }   // WM_RBUTTONDBLCLK / WM_LBUTTONDBLCLK
        Send(i, right ? 0x204u : 0x201u, x, y);
        Send(i, right ? 0x205u : 0x202u, x, y);
        if (i.Version >= 3) Send(i, right ? 0x7Bu : 0x400u, x, y);   // WM_CONTEXTMENU / NIN_SELECT
    }

    // ------------------------------------------------------------------ Win32

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX { public int cbSize; public uint style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra; public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm; }
    [StructLayout(LayoutKind.Sequential)] private struct COPYDATASTRUCT { public IntPtr dwData; public int cbData; public IntPtr lpData; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA32
    {
        public uint cbSize, hWnd, uID, uFlags, uCallbackMessage, hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public uint hBalloonIcon;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct TRAYDATA { public uint dwSignature, dwMessage; public NOTIFYICONDATA32 nid; }
    [StructLayout(LayoutKind.Sequential)] private struct ICONIDENTIFIER { public int dwMagic, dwMessage, cbSize, dwPadding; public uint hWnd, uID; public Guid guidItem; }

    private const uint WM_TAKETOP = 0x8001;   // WM_APP + 1
    private const uint WM_DESTROY = 2, WM_CLOSE = 0x10, WM_COPYDATA = 0x4A, WM_COMMAND = 0x111, WM_TIMER = 0x113, WM_USER = 0x400;
    private const uint WS_POPUP = 0x80000000, WS_EX_TOPMOST = 8, WS_EX_TOOLWINDOW = 0x80;
    private const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOACTIVATE = 0x10, SMTO_ABORTIFHUNG = 2;
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_STATE = 8, NIF_GUID = 0x20, NIF_SHOWTIP = 0x80, NIS_HIDDEN = 1;

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool UnregisterClassW(string cls, IntPtr hInst);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool SendNotifyMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeoutW(IntPtr h, uint m, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern UIntPtr SetTimer(IntPtr h, UIntPtr id, uint ms, IntPtr fn);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint pid);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr h, int flags, System.Text.StringBuilder sb, ref int len);
}
