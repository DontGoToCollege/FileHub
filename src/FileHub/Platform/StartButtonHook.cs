using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace FileHub.Platform;

/// <summary>
/// From Springboard: a low-level mouse hook on its own thread (so a busy UI never makes Windows drop it) that swallows
/// left clicks on the taskbar's Start button and raises <see cref="StartRequested"/>. Right-click (Win+X menu) is left alone.
/// FileHub's own <see cref="KeyboardHook"/> handles the Win key.
/// </summary>
internal sealed class StartButtonHook : IDisposable
{
    public event Action? StartRequested;

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr extra; }
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetMessage(out Native.MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] private static extern IntPtr GetModuleHandle(string? name);
    private const int WH_MOUSE_LL = 14, WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_QUIT = 0x12;

    private HookProc? _proc;   // kept alive: the hook calls into it
    private IntPtr _hook;
    private uint _threadId;
    private bool _swallowUp;
    private volatile Located _where = new(default, default);
    private long _lastRefresh;
    private int _refreshing;
    private AutomationElement? _startElement;

    private sealed record Located(Native.RECT Taskbar, Native.RECT Start, IntPtr Tray = default);

    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

    /// <summary>An auto-hidden taskbar is only cloaked (invisible, still in place), so its Start corner must not catch
    /// clicks meant for whatever is under it, such as a full-screen app's close button.</summary>
    private static bool Shown(IntPtr tray) => tray == IntPtr.Zero || DwmGetWindowAttribute(tray, 14, out int cloaked, 4) != 0 || cloaked == 0;   // DWMWA_CLOAKED

    /// <summary>Where the taskbar and its Start button are now, in physical pixels (empty when not found).</summary>
    public (Native.RECT Taskbar, Native.RECT Start) Current => (_where.Taskbar, _where.Start);
    public bool IsInstalled => _threadId != 0;

    public void Install()
    {
        if (_threadId != 0) return;
        var ready = new ManualResetEventSlim();
        var t = new Thread(() => Loop(ready)) { IsBackground = true, Name = "Start button hook" };
        t.Start();
        ready.Wait(2000);
        RefreshSoon(force: true);
    }

    public void Uninstall()
    {
        uint id = _threadId;
        _threadId = 0;
        if (id != 0) PostThreadMessage(id, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
    }

    private void Loop(ManualResetEventSlim ready)
    {
        _threadId = Native.GetCurrentThreadId();
        _proc = OnMouse;
        _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero) Log.Warn($"Start button hook failed: {Marshal.GetLastWin32Error()}");
        ready.Set();
        while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    private static bool Inside(Native.RECT r, POINT p) => p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;

    private IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            int msg = (int)wParam;
            var w = _where;
            if (msg == WM_MOUSEMOVE && Inside(w.Taskbar, m.pt)) RefreshSoon();   // centred taskbars move Start as apps open and close
            else if (msg == WM_LBUTTONDOWN && Inside(w.Start, m.pt) && Shown(w.Tray)) { _swallowUp = true; StartRequested?.Invoke(); return 1; }
            else if (msg == WM_LBUTTONUP && _swallowUp) { _swallowUp = false; return 1; }
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    /// <summary>Re-reads where the taskbar and its Start button are, on a pool thread, at most every 400 ms.</summary>
    public void RefreshSoon(bool force = false)
    {
        long now = Environment.TickCount64;
        if (!force && now - Interlocked.Read(ref _lastRefresh) < 400) return;
        if (Interlocked.Exchange(ref _refreshing, 1) == 1) return;
        Interlocked.Exchange(ref _lastRefresh, now);
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { _where = Locate(); }
            catch (Exception e) { Log.Warn("Locate Start button: " + e.Message); _startElement = null; }
            finally { Interlocked.Exchange(ref _refreshing, 0); }
        });
    }

    private Located Locate()
    {
        IntPtr tray = Native.FindWindowW("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) { _startElement = null; return new(default, default); }
        Native.GetWindowRect(tray, out var taskbar);
        System.Windows.Rect r = System.Windows.Rect.Empty;
        try { if (_startElement != null) r = _startElement.Current.BoundingRectangle; }
        catch (ElementNotAvailableException) { _startElement = null; }
        if (_startElement == null || r.IsEmpty)
        {
            _startElement = AutomationElement.FromHandle(tray).FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "StartButton"));
            r = _startElement?.Current.BoundingRectangle ?? System.Windows.Rect.Empty;
        }
        var start = r.IsEmpty ? StartCorner(taskbar) : new Native.RECT { Left = (int)r.Left, Top = (int)r.Top, Right = (int)r.Right, Bottom = (int)r.Bottom };
        return new(taskbar, start, tray);
    }

    /// <summary>Classic taskbars (StartAllBack, StartIsBack, ExplorerPatcher) draw their own Start orb that UI Automation can't
    /// see; it always sits in the taskbar's first square: left end when horizontal, top end when vertical.
    /// shortcut: assumes that square; upgrade when the Explorer helper can ask the taskbar where Start is.</summary>
    private static Native.RECT StartCorner(Native.RECT t)
    {
        int w = t.Right - t.Left, h = t.Bottom - t.Top;
        return h > w ? new Native.RECT { Left = t.Left, Top = t.Top, Right = t.Right, Bottom = t.Top + w }
                     : new Native.RECT { Left = t.Left, Top = t.Top, Right = t.Left + h, Bottom = t.Bottom };
    }

    public void Dispose() => Uninstall();
}
