using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using FileHub.Core.Shell;
using FileHub.UI.Common;

namespace FileHub.UI.Controls;

/// <summary>
/// The child window an Explorer window's mpv draws into (<c>--wid</c>), one per window, moved by WPF between that window's
/// media panes (dual pane) and parked while none shows a video. It lives on FileHub's UI thread and never touches mpv's
/// own window (the player's worker thread resizes that). mpv disables its window under --wid, so the mouse lands here:
/// moves and buttons go to mpv over the input connection (uosc's controls), while double-click (Full window),
/// right-click (FileHub's menu) and the wheel (volume) are FileHub's. Its <see cref="User"/> is the pane it's shown in.
/// </summary>
public sealed class VideoHost : HwndHost
{
    public MpvPlayer Player { get; } = new();
    /// <summary>The Explorer window whose player this is (a pane torn off into a window with none brings it along).</summary>
    public Window OwnerWindow { get; set; }
    /// <summary>The media pane that last started a video with it.</summary>
    public MediaPane? User { get; set; }
    /// <summary>Its window is closing: mpv is quitting, nothing may load.</summary>
    public bool Closing { get; set; }

    private IntPtr _hwnd;
    private bool _tracking, _swallowUp;

    public VideoHost(Window owner)
    {
        OwnerWindow = owner;
        Focusable = false;
        Player.FirstFrame += (path, ms, warm) => Dispatcher.BeginInvoke(() => User?.OnFirstFrame(this, path, ms, warm));
        Player.LoadFailed += (path, why) => Dispatcher.BeginInvoke(() => User?.OnLoadFailed(this, path, why));
        Player.Stopped += why => Dispatcher.BeginInvoke(() => User?.OnStopped(this, why));
        Player.LoopChanged += on => Dispatcher.BeginInvoke(() => User?.OnLoopChanged(on));
        Player.ClientMessage += args => Dispatcher.BeginInvoke(() => User?.OnClientMessage(this, args));
        Retheme();
        ThemeManager.Changed += OnTheme;
    }

    /// <summary>uosc in FileHub's colours: a running mpv takes them at once (uosc re-reads its options when
    /// <c>script-opts</c> changes), and uosc.conf gets them at the next mpv start.</summary>
    private void OnTheme() { Retheme(); Player.Command("change-list", "script-opts", "append", "uosc-color=" + Mpv.UoscColors); }

    private static void Retheme()
    {
        static string Hex(string key) => Application.Current?.TryFindResource(key) is SolidColorBrush { Color: var c } ? $"{c.R:x2}{c.G:x2}{c.B:x2}" : "808080";
        Mpv.UoscColors = $"foreground={Hex("AccentBrush")},foreground_text={Hex("AccentTextBrush")},background={Hex("MenuBackgroundBrush")}," +
                         $"background_text={Hex("TextBrush")},curtain={Hex("WindowBackgroundBrush")}";
    }

    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        if (_atom == 0)
        {
            var wc = new WNDCLASSEX
            {
                cbSize = Marshal.SizeOf<WNDCLASSEX>(), style = 0x0008 /* CS_DBLCLKS */, lpszClassName = "FileHubVideoHost",
                lpfnWndProc = GetProcAddress(GetModuleHandleW("user32.dll"), "DefWindowProcW"),   // HwndHost subclasses it with WndProc below
                hInstance = GetModuleHandleW(null), hCursor = LoadCursorW(IntPtr.Zero, 32512 /* IDC_ARROW */), hbrBackground = GetStockObject(4 /* BLACK_BRUSH */),
            };
            _atom = RegisterClassExW(ref wc);
        }
        _hwnd = CreateWindowExW(0, "FileHubVideoHost", "", 0x40000000 /* CHILD */ | 0x10000000 /* VISIBLE */ | 0x02000000 /* CLIPCHILDREN */,
                                0, 0, 1, 1, parent.Handle, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
        Player.Host = _hwnd;
        return new HandleRef(this, _hwnd);
    }

    protected override void DestroyWindowCore(HandleRef hwnd) => DestroyWindow(hwnd.Handle);

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        ThemeManager.Changed -= OnTheme;
        Player.Dispose();
    }

    private int _w, _h;
    private (int x, int y) _downAt;
    private long _pausedByClickAt;

    protected override IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        int x = (short)(lParam.ToInt64() & 0xFFFF), y = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
        void Key(string action, string key) => Player.Input($"{action} {key}");
        handled = msg is >= 0x0200 and <= 0x020D or 0x02A3;   // every mouse message is ours (mpv never gets them itself)
        switch (msg)
        {
            case 0x0005:   // WM_SIZE
                _w = x & 0xFFFF; _h = y & 0xFFFF;
                Player.Resize(_w, _h);
                break;
            case 0x0084 when PassToFrame(x, y):   // WM_NCHITTEST at the window's resize border
                handled = true;
                return new IntPtr(-1);   // HTTRANSPARENT: the window underneath (FileHub's, same thread) answers
            case 0x0200:   // WM_MOUSEMOVE
                if (!_tracking)
                {
                    var t = new TRACKMOUSEEVENT { cbSize = Marshal.SizeOf<TRACKMOUSEEVENT>(), dwFlags = 2 /* TME_LEAVE */, hwndTrack = hwnd };
                    _tracking = TrackMouseEvent(ref t);
                    Player.Input("keydown MOUSE_ENTER"); Player.Input("keyup MOUSE_ENTER");   // hover: keypress didn't set it, keydown did
                }
                Player.Input($"mouse {x} {y}");   // physical pixels, as mpv's own window and osd-dimensions are
                handled = true;
                break;
            case 0x02A3:   // WM_MOUSELEAVE: uosc hides its controls
                _tracking = false;
                Key("keypress", "MOUSE_LEAVE");
                break;
            case 0x0201: Down(); _downAt = (x, y); Key("keydown", "MBTN_LEFT"); break;
            case 0x0202:
                Up();
                if (_swallowUp) { _swallowUp = false; handled = true; }
                else
                {
                    Key("keyup", "MBTN_LEFT");
                    // a click (no drag) in the middle, away from uosc's top bar, control bar and volume edge: play/pause
                    if (Math.Abs(x - _downAt.x) < 5 && Math.Abs(y - _downAt.y) < 5 && x > _w * 0.1 && x < _w * 0.9 && y > _h * 0.15 && y < _h * 0.75)
                    { _pausedByClickAt = Environment.TickCount64; User?.OnVideoCenterClick(); }
                }
                break;
            case 0x0203:   // WM_LBUTTONDBLCLK: Full window, not mpv's fullscreen
                Down(); _swallowUp = true; handled = true;
                // its first click paused or played: put that back, so a double-click only changes the view
                if (Environment.TickCount64 - _pausedByClickAt < 1000) { _pausedByClickAt = 0; User?.OnVideoCenterClick(); }
                User?.OnVideoDoubleClick();
                break;
            case 0x0207 or 0x0209: Down(); Key("keydown", "MBTN_MID"); break;
            case 0x0208: Up(); Key("keyup", "MBTN_MID"); break;
            case 0x020B or 0x020D or 0x020C:   // WM_XBUTTONDOWN / DBLCLK / UP
                if (msg != 0x020C) Down(); else Up();
                Key(msg == 0x020C ? "keyup" : "keydown", ((wParam.ToInt64() >> 16) & 0xFFFF) == 1 ? "MBTN_BACK" : "MBTN_FORWARD");
                return new IntPtr(1);
            case 0x0204 or 0x0206: Down(); handled = true; break;   // WM_RBUTTONDOWN / DBLCLK
            case 0x0205:   // WM_RBUTTONUP: FileHub's menu
                Up(); handled = true;
                User?.OnVideoRightClick();
                break;
            case 0x020A:   // WM_MOUSEWHEEL
                handled = true;
                User?.OnVideoWheel((short)((wParam.ToInt64() >> 16) & 0xFFFF));
                break;
        }
        return IntPtr.Zero;

        // the pane takes the keys (WPF keeps keyboard focus; this window never takes it), and a drag keeps the mouse
        void Down() { User?.OnVideoClick(); SetCapture(hwnd); }
        void Up() { if (GetCapture() == hwnd) ReleaseCapture(); }
    }

    /// <summary>The point (screen pixels) is within the top-level window's resize border (WindowChrome's, 6 DIP): the
    /// window must stay resizable where the video touches its edge.</summary>
    private bool PassToFrame(int x, int y)
    {
        if (Window.GetWindow(this) is not { WindowState: WindowState.Normal, ResizeMode: ResizeMode.CanResize or ResizeMode.CanResizeWithGrip } w
            || WindowChrome.GetWindowChrome(w) is not { } chrome || !GetWindowRect(new WindowInteropHelper(w).Handle, out var r)) return false;
        var b = chrome.ResizeBorderThickness; double s = GetDpiForWindow(_hwnd) / 96.0;
        // the caption strip too: only frameless Full window has the video there (its top 32 px drag the window)
        return x < r.Left + b.Left * s || x >= r.Right - b.Right * s || y < r.Top + Math.Max(b.Top, chrome.CaptionHeight) * s || y >= r.Bottom - b.Bottom * s;
    }

    // ------------------------------------------------------------------ native

    private static ushort _atom;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public int cbSize; public uint style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACKMOUSEEVENT { public int cbSize; public uint dwFlags; public IntPtr hwndTrack; public uint dwHoverTime; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(int exStyle, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr inst, int id);
    [DllImport("gdi32.dll")] private static extern IntPtr GetStockObject(int obj);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT t);
    [DllImport("user32.dll")] private static extern IntPtr SetCapture(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetCapture();
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
}
