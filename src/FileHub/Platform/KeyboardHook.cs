using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace FileHub.Platform;

/// <summary>
/// Low-level keyboard hook that lets FileHub take over the Start menu (Win key tap), Win+E and the
/// Hub hotkey with priority over other programs (Windows Start, StartIsBack, apps that registered
/// the same hotkey such as Claude desktop).
///
/// Win key: the physical Win press is swallowed so neither Windows nor any other start-menu tool
/// ever sees a bare Win tap. If another key is pressed while Win is held, FileHub replays
/// "Win down + that key" through SendInput so every Win+X shortcut keeps working normally.
/// Win+L cannot be replayed (secure shortcut) so it calls LockWorkStation directly.
///
/// The hook runs on its own thread with its own message loop, so a busy UI thread can never delay
/// keyboard input. It re-installs itself periodically so it stays first in the hook chain even if
/// another tool (e.g. StartIsBack after an Explorer restart) installs its own hook later.
/// </summary>
public sealed class KeyboardHook : IDisposable
{
    private const ushort VK_NOOP = 0xE8;           // unassigned VK; breaks "bare modifier tap" detection
    private const uint VK_L = 0x4C;
    private const uint ReinstallMs = 30_000;

    private readonly Dispatcher _dispatcher;
    private Native.LowLevelKeyboardProc? _proc;    // keep delegate alive
    private IntPtr _hook;
    private Thread? _thread;
    private uint _threadId;

    // settings (written by UI thread, read by hook thread)
    private volatile bool _replaceStart;
    private volatile (uint Mods, uint Vk, Action Raise)[] _chords = Array.Empty<(uint, uint, Action)>();
    private volatile (uint Mods, uint Vk)[] _appKeys = Array.Empty<(uint, uint)>();
    private const uint WM_FRONT = 0x8001;           // WM_APP + 1: re-install the hook now

    // key state (hook thread only)
    private bool _winDown;          // physical Win is held
    private bool _winSwallowed;     // the system has not seen this Win press
    private bool _winInjected;      // we replayed a Win down for a chord
    private bool _chord;            // another key was pressed while Win was held
    private ushort _winVk, _winScan;
    private uint _lastWinTime;
    private uint _chordVk, _chordTime;   // a global chord's key while it is held
    private uint _swallowUpVk;      // key-up to swallow because we consumed its key-down
    private uint _appUpVk;          // key-up of a FileHub shortcut taken from the chain and posted to FileHub's window
    private static readonly uint OwnPid = (uint)Environment.ProcessId;
    private bool _recWin, _recChord; // recording: Win held / another key pressed with it

    /// <summary>A bare Win tap opens FileHub's Start menu.</summary>
    public bool ReplaceStartMenu { get => _replaceStart; set => _replaceStart = value; }

    private volatile Action<System.Windows.Input.ModifierKeys, System.Windows.Input.Key>? _record;
    /// <summary>Hub → Shortcuts recording: the next key pressed (with its modifiers, Win included) is swallowed and
    /// handed to it on the UI thread, once; a bare Win tap comes as (Windows, Key.None).</summary>
    public Action<System.Windows.Input.ModifierKeys, System.Windows.Input.Key>? Record { get => _record; set => _record = value; }

    /// <summary>Recording only to say what a key does: Alt+Tab and Alt+Esc still switch windows.</summary>
    public volatile bool Probing;

    public static bool SwitchesWindows(uint vk, bool alt) => alt && vk is 0x09 or 0x1B;   // Tab, Esc

    /// <summary>When a key other than Alt last went down with Alt held (message time). Another program's Alt+key hotkey keeps
    /// that key from FileHub's windows, and Alt's release alone would read as a tap.</summary>
    public static volatile int AltChordAt;

    private volatile Action<uint, string>? _keyCapture;
    /// <summary>While set, plain keys (no Ctrl, Alt or Win held) are swallowed and handed to it on the UI thread with
    /// the text they type: the Classic Start menu reads the keyboard this way while the taskbar keeps the foreground.</summary>
    public Action<uint, string>? KeyCapture { get => _keyCapture; set => _keyCapture = value; }
    public event Action? StartMenuRequested;
    public bool IsInstalled => _hook != IntPtr.Zero;

    public KeyboardHook(Dispatcher dispatcher) => _dispatcher = dispatcher;

    /// <summary>Key combinations the hook takes before any other program (RegisterHotKey-style modifiers), with what each raises on the UI thread.</summary>
    public void SetChords(IEnumerable<(uint Mods, uint Vk, Action Raise)> chords) => _chords = chords.ToArray();

    /// <summary>FileHub's own shortcuts: while one of its windows is in front, each is taken before any other program
    /// (AutoHotkey, PeaceKeys, RegisterHotKey owners) can see it and posted straight to that window, which handles it as typed.</summary>
    public void SetAppKeys(IEnumerable<(uint Mods, uint Vk)> keys) => _appKeys = keys.ToArray();

    /// <summary>Goes to the front of Windows' hook chain now (a FileHub window just came to the front).</summary>
    public void MoveToFront() { if (_thread != null) Native.PostThreadMessageW(_threadId, WM_FRONT, IntPtr.Zero, IntPtr.Zero); }

    public void Install()
    {
        if (_thread != null) return;
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() => HookThread(ready)) { IsBackground = true, Name = "FileHub.KeyboardHook", Priority = ThreadPriority.Highest };
        _thread.Start();
        ready.Wait(3000);
    }

    public void Uninstall()
    {
        var t = _thread;
        if (t == null) return;
        Native.PostThreadMessageW(_threadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        t.Join(2000);
        _thread = null;
    }

    private void HookThread(ManualResetEventSlim ready)
    {
        _threadId = Native.GetCurrentThreadId();
        _proc = Callback;
        _hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _proc, Native.GetModuleHandleW(null), 0);
        if (_hook == IntPtr.Zero) Log.Warn("Keyboard hook install failed: " + Marshal.GetLastWin32Error());
        Native.SetTimer(IntPtr.Zero, UIntPtr.Zero, ReinstallMs, IntPtr.Zero);
        ready.Set();
        try
        {
            while (Native.GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                if ((msg.message == Native.WM_TIMER || msg.message == WM_FRONT) && msg.hwnd == IntPtr.Zero) { Reinstall(); continue; }
                Native.TranslateMessage(ref msg);
                Native.DispatchMessageW(ref msg);
            }
        }
        finally
        {
            if (_hook != IntPtr.Zero) Native.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }

    /// <summary>Installs a fresh hook (which goes to the front of the chain) before removing the old one, so there is no gap.</summary>
    private void Reinstall()
    {
        var fresh = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _proc!, Native.GetModuleHandleW(null), 0);
        if (fresh == IntPtr.Zero) return;
        var old = _hook;
        _hook = fresh;
        if (old != IntPtr.Zero) Native.UnhookWindowsHookEx(old);
    }

    private static bool IsModifier(uint vk) => vk is 0x10 or 0x11 or 0x12 or (>= 0xA0 and <= 0xA5) or 0x5B or 0x5C or 0x14 or 0x90 or 0x91;

    [DllImport("user32.dll")] private static extern int ToUnicodeEx(uint vk, uint scan, byte[] state, [Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder buf, int n, uint flags, IntPtr hkl);
    [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")] private static extern short GetKeyState(int vk);

    /// <summary>The text a key types with Shift and Caps Lock as they are now, in the foreground window's layout.
    /// shortcut: no dead keys or IME (flag 4 leaves the dead-key state alone); upgrade if someone types accents here.</summary>
    private static string KeyText(uint vk, uint scan)
    {
        var state = new byte[256];
        if (Native.IsKeyDown(0x10)) state[0x10] = 0x80;
        if ((GetKeyState(0x14) & 1) != 0) state[0x14] = 1;
        var sb = new System.Text.StringBuilder(8);
        uint thread = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out _);
        int n = ToUnicodeEx(vk, scan, state, sb, sb.Capacity, 4, GetKeyboardLayout(thread));
        return n > 0 ? sb.ToString(0, n) : "";
    }

    private void Raise(Action? handler)
    {
        if (handler != null) _dispatcher.BeginInvoke(handler);
    }

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0) return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
        try
        {
            var info = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            if (((int)wParam is Native.WM_KEYDOWN or Native.WM_SYSKEYDOWN) && info.vkCode is not (0x12 or 0xA4 or 0xA5) && Native.IsKeyDown(Native.VK_MENU))
                AltChordAt = (int)info.time;
            if ((info.flags & Native.LLKHF_INJECTED) != 0) return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
            int msg = (int)wParam;
            bool down = msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN;
            bool up = msg == Native.WM_KEYUP || msg == Native.WM_SYSKEYUP;
            uint vk = info.vkCode;
            bool isWin = vk == Native.VK_LWIN || vk == Native.VK_RWIN;

            // ---------------------------------------------------------- recording a shortcut (Hub → Shortcuts)
            var rec = _record;
            if (rec != null || _recWin)
            {
                if (isWin)
                {
                    if (down) { if (!_recWin) { _recWin = true; _recChord = false; } return (IntPtr)1; }
                    if (up)
                    {
                        bool tap = _recWin && !_recChord;
                        _recWin = false;
                        if (tap && rec != null) { _record = null; _dispatcher.BeginInvoke(() => rec(System.Windows.Input.ModifierKeys.Windows, System.Windows.Input.Key.None)); }
                        return (IntPtr)1;
                    }
                }
                else if (rec != null && down && !IsModifier(vk) && !(Probing && SwitchesWindows(vk, Native.IsKeyDown(Native.VK_MENU))))
                {
                    _recChord = true; _record = null; _swallowUpVk = vk;
                    var mods = System.Windows.Input.ModifierKeys.None;
                    if (Native.IsKeyDown(Native.VK_CONTROL)) mods |= System.Windows.Input.ModifierKeys.Control;
                    if (Native.IsKeyDown(Native.VK_MENU)) mods |= System.Windows.Input.ModifierKeys.Alt;
                    if (Native.IsKeyDown(Native.VK_SHIFT)) mods |= System.Windows.Input.ModifierKeys.Shift;
                    if (_recWin) mods |= System.Windows.Input.ModifierKeys.Windows;
                    var key = System.Windows.Input.KeyInterop.KeyFromVirtualKey((int)vk);
                    _dispatcher.BeginInvoke(() => rec(mods, key));
                    return (IntPtr)1;
                }
            }

            if (up && vk == _chordVk) _chordVk = 0;

            // ---------------------------------------------------------- Win key itself
            if (isWin)
            {
                if (down)
                {
                    // new press (or a lost key-up: no auto-repeat for 1.5 s means it is a fresh press)
                    if (!_winDown || info.time - _lastWinTime > 1500)
                    {
                        _winDown = true; _chord = false; _winInjected = false;
                        _winSwallowed = _replaceStart;
                        _winVk = (ushort)vk; _winScan = (ushort)info.scanCode;
                    }
                    _lastWinTime = info.time;
                    if (_winSwallowed && !_winInjected) return (IntPtr)1;
                    return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
                }
                if (up)
                {
                    bool wasDown = _winDown;
                    _winDown = false;
                    if (_winSwallowed)
                    {
                        _winSwallowed = false;
                        if (_winInjected) { _winInjected = false; return Native.CallNextHookEx(_hook, nCode, wParam, lParam); }
                        if (wasDown && !_chord) Raise(StartMenuRequested);
                        return (IntPtr)1;   // the system never saw the press, so it must not see the release
                    }
                }
                return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
            }

            // ---------------------------------------------------------- keys the Start menu reads while it isn't active
            var capture = _keyCapture;
            if (capture != null && !_winDown && !IsModifier(vk) && !Native.IsKeyDown(0x11) && !Native.IsKeyDown(0x12))   // Ctrl, Alt
            {
                if (down) { string text = KeyText(vk, info.scanCode); _dispatcher.BeginInvoke(() => capture(vk, text)); }
                return (IntPtr)1;
            }

            // ---------------------------------------------------------- FileHub's own shortcuts while it is in front
            if (up && _appUpVk != 0 && vk == _appUpVk)
            {
                _appUpVk = 0;
                if (OwnForeground(out var fgUp)) Native.PostMessageW(fgUp, (uint)msg, (IntPtr)vk, KeyLParam(info, msg, true));
                return (IntPtr)1;
            }
            if (down && !_winDown && _appKeys.Length > 0 && OwnForeground(out var fg))
            {
                bool winHeldApp = Native.IsKeyDown(Native.VK_LWIN) || Native.IsKeyDown(Native.VK_RWIN);
                foreach (var k in _appKeys)
                {
                    if (vk != k.Vk || !ModifiersMatch(k.Mods, winHeldApp)) continue;
                    _appUpVk = vk;
                    Native.PostMessageW(fg, (uint)msg, (IntPtr)vk, (IntPtr)((long)KeyLParam(info, msg, false) | Hand(k.Mods)));
                    return (IntPtr)1;
                }
            }

            // ---------------------------------------------------------- key-up of a key we consumed
            if (up && _swallowUpVk != 0 && vk == _swallowUpVk)
            {
                _swallowUpVk = 0;
                return (IntPtr)1;
            }

            if (down)
            {
                bool winHeld = _winDown || Native.IsKeyDown(Native.VK_LWIN) || Native.IsKeyDown(Native.VK_RWIN);

                // ------------------------------------------------------ FileHub's global shortcuts (beat RegisterHotKey owners and Windows' own Win+ keys)
                foreach (var c in _chords)
                {
                    if (vk != c.Vk || !ModifiersMatch(c.Mods, winHeld)) continue;
                    // autorepeat (as for the Win key, none for 1.5 s means a key-up went missing)
                    bool held = vk == _chordVk && info.time - _chordTime <= 1500;
                    _chordVk = vk; _chordTime = info.time;
                    if (held) return (IntPtr)1;
                    if (_winDown) _chord = true;
                    _swallowUpVk = vk;
                    Native.SendKey(VK_NOOP);   // a Win or Alt that reached the system must not act on its own release
                    Raise(c.Raise);
                    return (IntPtr)1;
                }

                if (_winDown)
                {
                    _chord = true;

                    // Win was held back: replay Win + this key so the shortcut still works
                    if (_winSwallowed && !_winInjected)
                    {
                        if (vk == VK_L)
                        {
                            _swallowUpVk = vk;
                            Native.LockWorkStation();
                            return (IntPtr)1;
                        }
                        _winInjected = true;
                        Native.SendKeysDown((_winVk, _winScan, true), ((ushort)vk, (ushort)info.scanCode, (info.flags & Native.LLKHF_EXTENDED) != 0));
                        return (IntPtr)1;
                    }
                }
            }
        }
        catch { }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO { public int cbSize, flags; public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret; public int l, t, r, b; }
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hwnd, System.Text.StringBuilder name, int max);

    /// <summary>A FileHub window (WPF's own, not a shell dialog FileHub opened, like Properties) is in front;
    /// hwnd is where its keys go (the focused child, such as a preview handler, else the window).</summary>
    private static bool OwnForeground(out IntPtr hwnd)
    {
        hwnd = Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return false;
        uint thread = Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (thread == 0 || pid != OwnPid) return false;
        var cls = new System.Text.StringBuilder(32);
        GetClassNameW(hwnd, cls, cls.Capacity);
        if (!cls.ToString().StartsWith("HwndWrapper", StringComparison.Ordinal)) return false;
        var gui = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        if (GetGUIThreadInfo(thread, ref gui) && gui.hwndFocus != IntPtr.Zero) hwnd = gui.hwndFocus;
        return true;
    }

    /// <summary>Ctrl, Shift and Alt (RegisterHotKey's flags) in the four bits of a key message's lParam that Windows leaves
    /// unused: 25 says the hook set them.</summary>
    public static long Hand(uint mods) => (mods & Native.MOD_WIN) != 0 ? 0
        : (1L | ((mods & Native.MOD_CONTROL) != 0 ? 2L : 0L) | ((mods & Native.MOD_SHIFT) != 0 ? 4L : 0L) | ((mods & Native.MOD_ALT) != 0 ? 8L : 0L)) << 25;

    /// <summary>The modifiers <see cref="Hand"/> put in, or null for a key that came the usual way.</summary>
    public static System.Windows.Input.ModifierKeys? Handed(long lParam) => (lParam >> 25 & 1) == 0 ? null
        : ((lParam >> 26 & 1) != 0 ? System.Windows.Input.ModifierKeys.Control : 0) | ((lParam >> 27 & 1) != 0 ? System.Windows.Input.ModifierKeys.Shift : 0)
          | ((lParam >> 28 & 1) != 0 ? System.Windows.Input.ModifierKeys.Alt : 0);

    /// <summary>The lParam Windows gives a key message: repeat 1, scan code, extended key, Alt held, and up/down bits.</summary>
    private static IntPtr KeyLParam(Native.KBDLLHOOKSTRUCT info, int msg, bool up)
    {
        long l = 1 | ((long)(info.scanCode & 0xFF) << 16);
        if ((info.flags & Native.LLKHF_EXTENDED) != 0) l |= 1L << 24;
        if (msg == Native.WM_SYSKEYDOWN || msg == Native.WM_SYSKEYUP) l |= 1L << 29;
        if (up) l |= (1L << 30) | (1L << 31);
        return (IntPtr)l;
    }

    private static bool ModifiersMatch(uint mods, bool winHeld)
    {
        bool ctrl = Native.IsKeyDown(Native.VK_CONTROL), alt = Native.IsKeyDown(Native.VK_MENU), shift = Native.IsKeyDown(Native.VK_SHIFT);
        return ctrl == ((mods & Native.MOD_CONTROL) != 0)
            && alt == ((mods & Native.MOD_ALT) != 0)
            && shift == ((mods & Native.MOD_SHIFT) != 0)
            && winHeld == ((mods & Native.MOD_WIN) != 0);
    }

    public void Dispose() => Uninstall();
}
