/// <summary>Notices other programs' Open and Save windows and follows them (moved, minimized, closed), from a thread of its own with out-of-context WinEvent hooks: nothing runs inside other programs and nothing polls.</summary>
using System.Runtime.InteropServices;
using System.Windows.Threading;
using FileHub.Core.Shell;

namespace FileHub.Platform;

/// <summary>A dialog's place now. Front: it's the window the user is working in.</summary>
public readonly record struct DialogState(bool Visible, ScreenBox Frame, bool Front);

internal sealed class OpenSaveWatcher
{
    private readonly Action<DialogInfo, DialogState> _changed;
    private readonly Action<IntPtr> _gone;
    private readonly Native.WinEventProc _proc;
    private readonly Dictionary<IntPtr, DialogInfo> _dialogs = new();
    private readonly Dictionary<int, IntPtr> _perProgram = new();   // pid → its move/close hook
    private readonly List<IntPtr> _hooks = new();
    private Dispatcher? _thread;
    private bool _stopped;

    /// <summary>Both are called on the watcher's thread.</summary>
    public OpenSaveWatcher(Action<DialogInfo, DialogState> changed, Action<IntPtr> gone)
    {
        _changed = changed; _gone = gone; _proc = OnEvent;
        var thread = new Thread(() =>
        {
            _thread = Dispatcher.CurrentDispatcher;
            _thread.BeginInvoke(Start);
            Dispatcher.Run();
        }) { IsBackground = true, Name = "Open and Save windows" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        while (_thread == null) Thread.Sleep(1);
    }

    private void Start()
    {
        foreach (var (from, to) in new (uint, uint)[] { (3, 3) /*FOREGROUND*/, (0x16, 0x17) /*MINIMIZE start/end*/, (0x8002, 0x8002) /*SHOW*/ })
            _hooks.Add(Native.SetWinEventHook(from, to, IntPtr.Zero, _proc, 0, 0, Native.WINEVENT_OUTOFCONTEXT));
        EnumWindows((h, _) => { Consider(h); return true; }, IntPtr.Zero);   // ones already open
    }

    public void Stop() => _thread?.BeginInvoke(() =>
    {
        _stopped = true;
        foreach (var h in _hooks.Concat(_perProgram.Values)) Native.UnhookWinEvent(h);
        _dialogs.Clear(); _perProgram.Clear();
        _thread!.BeginInvokeShutdown(DispatcherPriority.Background);
    });

    private void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (_stopped) return;
        if (ev is 3 or 0x16 or 0x17) { foreach (var d in _dialogs.Keys.ToList()) Update(d); return; }   // z-order and minimized owners
        if (idObject != 0 || idChild != 0 || hwnd == IntPtr.Zero) return;
        // told of its destruction while the window is still there: believe the event, not IsWindow
        if (_dialogs.ContainsKey(hwnd)) { if (ev == 0x8001 /*DESTROY*/) Forget(hwnd); else Update(hwnd); return; }
        if (ev != 0x8002) return;
        // the dialog itself, or its folder view coming later
        var cls = OpenSaveDialog.Class(hwnd);
        if (cls is not ("#32770" or "DUIViewWndClassName")) return;
        var root = GetAncestor(hwnd, 2 /*GA_ROOT*/);
        if (Consider(root) || OpenSaveDialog.Class(root) != "#32770") return;
        // not filled in yet (a slow first folder): look a few more times, then leave it
        foreach (int ms in new[] { 200, 800, 2000, 5000 })
            After(ms, () => Consider(root));
    }

    private void After(int ms, Action then)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { t.Stop(); if (!_stopped) then(); };
        t.Start();
    }

    private bool Consider(IntPtr hwnd)
    {
        if (_dialogs.ContainsKey(hwnd)) return true;
        if (OpenSaveDialog.Inspect(hwnd) is not { } info) return false;
        _dialogs[hwnd] = info;
        if (!_perProgram.ContainsKey(info.Pid))   // destroy, show, hide… move: only this program's
            _perProgram[info.Pid] = Native.SetWinEventHook(0x8001, 0x800B, IntPtr.Zero, _proc, (uint)info.Pid, 0, Native.WINEVENT_OUTOFCONTEXT);
        Update(hwnd);
        return true;
    }

    private void Update(IntPtr hwnd)
    {
        if (!_dialogs.TryGetValue(hwnd, out var info)) return;
        if (!OpenSaveDialog.Exists(hwnd)) { Forget(hwnd); return; }
        bool visible = IsWindowVisible(hwnd) && !IsIconic(hwnd);
        for (var owner = GetWindow(hwnd, 4 /*GW_OWNER*/); visible && owner != IntPtr.Zero; owner = GetWindow(owner, 4)) visible = !IsIconic(owner);
        _changed(info, new DialogState(visible, Frame(hwnd), GetForegroundWindow() == hwnd));
    }

    private void Forget(IntPtr hwnd)
    {
        if (!_dialogs.Remove(hwnd, out var info)) return;
        if (!_dialogs.Values.Any(d => d.Pid == info.Pid) && _perProgram.Remove(info.Pid, out var hook)) Native.UnhookWinEvent(hook);
        _gone(hwnd);
    }

    /// <summary>The window as seen: without Windows' invisible resize borders.</summary>
    private static ScreenBox Frame(IntPtr hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, 9 /*EXTENDED_FRAME_BOUNDS*/, out var r, 16) != 0 && !GetWindowRect(hwnd, out r)) return default;
        return new ScreenBox(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    private delegate bool EnumProc(IntPtr hwnd, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr l);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Rect value, int size);
}
