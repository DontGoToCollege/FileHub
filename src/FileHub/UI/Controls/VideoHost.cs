using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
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
    public MediaPane? User { get => _user; set { if (value != _user) DropDrag(); _user = value; } }
    private MediaPane? _user;
    /// <summary>Its window is closing: mpv is quitting, nothing may load.</summary>
    public bool Closing { get; set; }

    private IntPtr _hwnd;
    private bool _tracking, _swallowUp, _noMenu;

    public VideoHost(Window owner)
    {
        OwnerWindow = owner;
        Focusable = false;
        Player.FirstFrame += (path, ms, warm) => Dispatcher.BeginInvoke(() => User?.OnFirstFrame(this, path, ms, warm));
        Player.LoadFailed += (path, why) => Dispatcher.BeginInvoke(() => User?.OnLoadFailed(this, path, why));
        Player.Stopped += why => Dispatcher.BeginInvoke(() => User?.OnStopped(this, why));
        Player.LoopChanged += on => Dispatcher.BeginInvoke(() => User?.OnLoopChanged(on));
        Player.MuteChanged += muted => Dispatcher.BeginInvoke(() => User?.OnMuteChanged(this, muted));
        Player.VolumeChanged += volume => Dispatcher.BeginInvoke(() => User?.OnVolumeChanged(this, volume));
        Player.ClientMessage += args => Dispatcher.BeginInvoke(() => User?.OnClientMessage(this, args));
        Retheme();
        ThemeManager.Changed += OnTheme;
        // hidden (another file, the tab or viewer gone): no arrow, and the video back in place for the next one
        IsVisibleChanged += (_, _) => { if (!IsVisible) { DropDrag(); HideArrow(now: true); _edge.Cancel(); ResetPan(); } };
    }

    /// <summary>This player is hidden or leaves its pane: a drag from it is off, and its release is no click.</summary>
    private void DropDrag()
    {
        if (_user?.SnapDragging != true) return;
        _user.SnapCancel();
        _swallowUp = true;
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
        CloseArrow(); _panTimer?.Stop(); _panBack?.Stop();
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
            case 0x0084 when PassToFrame(x, y) || OnSeam(x, y):   // WM_NCHITTEST at the window's resize border or a tile seam
                handled = true;
                return new IntPtr(-1);   // HTTRANSPARENT: the window underneath (FileHub's, same thread) answers
            case 0x0200:   // WM_MOUSEMOVE
                if (!_tracking)
                {
                    var t = new TRACKMOUSEEVENT { cbSize = Marshal.SizeOf<TRACKMOUSEEVENT>(), dwFlags = 2 /* TME_LEAVE */, hwndTrack = hwnd };
                    _tracking = TrackMouseEvent(ref t);
                    Player.Input("keydown MOUSE_ENTER"); Player.Input("keyup MOUSE_ENTER");   // hover: keypress didn't set it, keydown did
                }
                if (_edge.Pressed != 0) { EdgeMove(x, y); break; }   // a press in an edge zone is ours, not uosc's
                if (User is { SnapArmed: true } dragger)
                {
                    bool was = dragger.SnapDragging;
                    if (dragger.SnapMove(Screen(x, y)))
                    {
                        // it's a drag now: uosc gets the button back and hears no more of it
                        if (!was) { HideArrow(); Key("keyup", "MBTN_LEFT"); }
                        break;
                    }
                }
                Hover(x, y);
                Player.Input($"mouse {x} {y}");   // physical pixels, as mpv's own window and osd-dimensions are
                handled = true;
                break;
            case 0x02A3:   // WM_MOUSELEAVE: uosc hides its controls
                _tracking = false;
                HideArrow();
                Key("keypress", "MOUSE_LEAVE");
                break;
            case 0x0201 when EdgeDown(x, y, dbl: false): Down(); break;   // an edge zone: an arrow click or a swipe, never uosc's
            case 0x0202 when _edge.Pressed != 0: EdgeUp(x, y); Up(); break;
            case 0x0203 when EdgeDown(x, y, dbl: true): Down(); break;     // a second click on an arrow steps again (no Full window)
            case 0x0215 when lParam != hwnd:   // WM_CAPTURECHANGED: a swipe goes back in place, a drag is off
                User?.SnapLost();
                if (_edge.Pressed != 0) { _edge.Cancel(); PanTo(0, 150); }
                break;
            case 0x0201:
                Down(); _downAt = (x, y); _swallowUp = false; Key("keydown", "MBTN_LEFT");
                // in the middle (clear of the edge zones and uosc's controls and menus) a drag snaps the video
                var z = Edge();
                if (User is { } u && SnapDrag.CanArm(1, x >= z.LeftEnd && x < z.RightStart && y >= 0 && y < z.Bottom, Player.Prop("user-data/uosc/menu/type") is { ValueKind: System.Text.Json.JsonValueKind.String }, false, false))
                    u.SnapDown(Screen(x, y));
                break;
            case 0x0202:
                bool dragged = User?.SnapUp(Screen(x, y)) == true;
                Up();
                if (_swallowUp) { _swallowUp = false; handled = true; }
                else if (!dragged)
                {
                    Key("keyup", "MBTN_LEFT");
                    if (Math.Abs(x - _downAt.x) < 5 && Math.Abs(y - _downAt.y) < 5) CenterClick(x, y);
                }
                break;
            case 0x0203:   // WM_LBUTTONDBLCLK: FileHub's (close, expand or fullscreen), never mpv's
                Down(); _swallowUp = true; handled = true;
                // its first click paused or played: put that back, so a double-click only changes the view
                if (Environment.TickCount64 - _pausedByClickAt < 1000) { _pausedByClickAt = 0; User?.OnVideoCenterClick(); }
                if (User?.CloseAt(new Point(x, y), _w, _h, GetDpiForWindow(_hwnd) / 96.0) != true) User?.OnVideoDoubleClick();
                break;
            case 0x0207 or 0x0209: Down(); Key("keydown", "MBTN_MID"); break;
            case 0x0208: Up(); Key("keyup", "MBTN_MID"); break;
            case 0x020B or 0x020D or 0x020C:   // WM_XBUTTONDOWN / DBLCLK / UP
                if (msg != 0x020C) Down(); else Up();
                Key(msg == 0x020C ? "keyup" : "keydown", ((wParam.ToInt64() >> 16) & 0xFFFF) == 1 ? "MBTN_BACK" : "MBTN_FORWARD");
                return new IntPtr(1);
            case 0x0204 or 0x0206 when User is { SnapDragging: true } d: d.SnapCancel(); _noMenu = true; break;   // a right click cancels a drag
            case 0x0204 or 0x0206: Down(); _noMenu = false; handled = true; break;   // WM_RBUTTONDOWN / DBLCLK
            case 0x0205 when _noMenu: _noMenu = false; break;   // the left button still has the mouse
            case 0x0205:   // WM_RBUTTONUP: FileHub's menu
                Up(); handled = true;
                User?.OnVideoRightClick();
                break;
            case 0x020A:   // WM_MOUSEWHEEL
                handled = true;
                User?.OnVideoWheel((short)((wParam.ToInt64() >> 16) & 0xFFFF), Player.Flag("user-data/filehub/over-volume") == true);
                break;
        }
        return IntPtr.Zero;

        // the pane takes the keys (WPF keeps keyboard focus; this window never takes it), and a drag keeps the mouse
        void Down() { User?.OnVideoClick(); SetCapture(hwnd); }
        void Up() { if (GetCapture() == hwnd) ReleaseCapture(); }
    }

    /// <summary>A click (no drag) clear of the arrows' bands, uosc's top bar and control bar: play/pause.</summary>
    private void CenterClick(int x, int y)
    {
        var z = Edge();
        if (User?.IsSearchingSubtitles == true) return;   // picking a result doesn't pause
        if (x <= Math.Max(_w * 0.1, z.ArrowLeftEnd) || x >= Math.Min(_w * 0.9, z.ArrowRightStart) || y <= _h * 0.15 || y >= _h * 0.75) return;
        _pausedByClickAt = Environment.TickCount64; User?.OnVideoCenterClick();
    }

    /// <summary>A client point in screen pixels.</summary>
    private Point Screen(int x, int y) => GetWindowRect(_hwnd, out var r) ? new Point(r.Left + x, r.Top + y) : default;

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

    /// <summary>The point (screen pixels) is where two tiles meet with no line: the divider under it gets the mouse.</summary>
    private bool OnSeam(int x, int y) => User is { } u && Window.GetWindow(u) is UI.Explorer.ExplorerWindow w && w.OnSeam(new Point(x, y));

    // ------------------------------------------------------------------ edge arrows and swipes (EdgeSwipe)

    private readonly EdgeSwipe _edge = new();
    private EdgeArrowWindow? _arrow;
    private Window? _arrowOwner;   // kept apart from _arrow.Owner, which is null once that window has closed
    private int _hoverZone;
    private bool _canPrev, _canNext;
    private double _pan;   // px the video is moved by (mpv's video-pan-x) while a swipe drags it
    private DispatcherTimer? _panTimer, _panBack;

    /// <summary>Zones in this window's pixels; uosc's timeline and control bar (the volume slider in it) stay uosc's.</summary>
    private EdgeSwipe Edge()
    {
        double s = GetDpiForWindow(_hwnd) / 96.0, ui = Player.Number("display-hidpi-scale") ?? s;
        return _edge.Layout(_w, _h, s, 0, Math.Max(_h * 0.25, 110 * ui));
    }

    private void Hover(int x, int y)
    {
        int z = Edge().Zone(x, y);
        if (z == _hoverZone) return;
        _hoverZone = z;
        if (z == 0 || User?.CanStep(z) != true) { _arrow?.Away(); return; }
        if (Window.GetWindow(this) is not { } w || !GetWindowRect(_hwnd, out var r)) return;
        if (_arrow is not { Gone: false } || _arrowOwner != w)   // first hover, its window closed, or the player moved to another window
        {
            CloseArrow();
            _arrow = new EdgeArrowWindow(w); _arrowOwner = w;
            w.LocationChanged += OwnerMoved; w.StateChanged += OwnerMoved;
        }
        _arrow.ShowAt(z, r.Left + (int)_edge.ArrowX(z), r.Top + (int)_edge.ArrowY, GetDpiForWindow(_hwnd) / 96.0);
    }

    private void OwnerMoved(object? sender, EventArgs e) => HideArrow(now: true);
    private void HideArrow(bool now = false) { _hoverZone = 0; _arrow?.Away(now); }

    private void CloseArrow()
    {
        if (_arrowOwner is { } w) { w.LocationChanged -= OwnerMoved; w.StateChanged -= OwnerMoved; }
        if (_arrow is { Gone: false } a) a.Close();
        _arrow = null; _arrowOwner = null;
    }

    private bool EdgeDown(int x, int y, bool dbl)
    {
        int z = Edge().Zone(x, y);
        if (z == 0 || User is not { } u || dbl && !_edge.OnArrow(z, x, y)) return false;   // a double-click off the arrow is still Full window
        // an open uosc menu reaching into the wide zone keeps its own presses
        if (!_edge.InBand(z, x) && Player.Prop("user-data/uosc/menu/type") is { ValueKind: System.Text.Json.JsonValueKind.String }) return false;
        _canPrev = u.CanStep(-1); _canNext = u.CanStep(1);
        if (!_canPrev && !_canNext) return false;   // one file: the edges stay uosc's
        _edge.Down(z, x, y, Environment.TickCount64);
        return true;
    }

    private void EdgeMove(int x, int y)
    {
        if (!_edge.Move(x, y, Environment.TickCount64)) return;
        HideArrow();
        PanTo(_edge.Follow(_edge.Way > 0 ? _canNext : _canPrev), 0);
    }

    private void EdgeUp(int x, int y)
    {
        int z = _edge.Pressed; bool swiped = _edge.Swiping;
        int r = _edge.Up(x, y, Environment.TickCount64, out bool click);
        if (click)
        {
            if (_edge.OnArrow(z, x, y) && (z > 0 ? _canNext : _canPrev)) User?.StepFromEdge(z);
            else { Player.Input($"mouse {x} {y}"); Player.Input("keydown MBTN_LEFT"); Player.Input("keyup MBTN_LEFT"); CenterClick(x, y); }   // uosc gets the click it was held back from; off the arrow's band it pauses too
            return;
        }
        if (r == 0 || !(r > 0 ? _canNext : _canPrev)) { if (swiped) PanTo(0, 150); return; }
        // the video slides out the way it was dragged (until its far edge leaves the window), then the next file shows
        PanTo(-r * (_w + VideoWidth()) / 2, 120, () =>
        {
            User?.StepFromEdge(r);   // the host hides at once (ResetPan), or this brings it back
            _panBack ??= new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Normal, (_, _) => { _panBack!.Stop(); if (IsVisible && _pan != 0) PanTo(0, 150); }, Dispatcher);
            _panBack.Stop(); _panBack.Start();
        });
    }

    /// <summary>The video's width on screen (pixels): mpv's window less its black bars.</summary>
    private double VideoWidth() => Player.Prop("osd-dimensions") is { ValueKind: System.Text.Json.JsonValueKind.Object } o && o.TryGetProperty("w", out var w)
        && o.TryGetProperty("ml", out var ml) && o.TryGetProperty("mr", out var mr) && w.GetDouble() - ml.GetDouble() - mr.GetDouble() is > 1 and var v ? v : Math.Max(1, _w);

    /// <summary>Moves the video by <paramref name="px"/>, eased over <paramref name="ms"/> (0: at once), through mpv's input connection (never its window).</summary>
    private void PanTo(double px, double ms, Action? done = null)
    {
        _panTimer?.Stop();
        void Send(double p) { _pan = p; Player.Input(FormattableString.Invariant($"no-osd set video-pan-x {p / VideoWidth():0.#####}")); }
        if (ms <= 0) { Send(px); done?.Invoke(); return; }
        double from = _pan; long t0 = Environment.TickCount64;
        var t = new DispatcherTimer(DispatcherPriority.Render, Dispatcher) { Interval = TimeSpan.FromMilliseconds(15) };
        t.Tick += (_, _) =>
        {
            double k = Math.Min(1, (Environment.TickCount64 - t0) / ms);
            Send(from + (px - from) * (1 - Math.Pow(1 - k, 3)));
            if (k >= 1) { t.Stop(); done?.Invoke(); }
        };
        _panTimer = t; t.Start();
    }

    /// <summary>Back in place at once: on both of mpv's connections, so no drag value still on its way can land after it.</summary>
    internal void ResetPan()
    {
        _panTimer?.Stop(); _panBack?.Stop();
        if (_pan == 0) return;
        _pan = 0; Player.Input("no-osd set video-pan-x 0"); Player.SetProperty("video-pan-x", 0);
    }

    /// <summary>For --viewer-state.</summary>
    internal object EdgeInfo() => new Dictionary<string, object?>
    {
        ["arrow"] = _arrow?.Dir ?? 0, ["overlay"] = _arrow?.Handle.ToInt64() ?? 0, ["overlayVisible"] = _arrow?.IsVisible == true,
        ["overlayForeground"] = _arrow != null && GetForegroundWindow() == _arrow.Handle, ["pan"] = Math.Round(_pan), ["pressed"] = _edge.Pressed, ["swiping"] = _edge.Swiping,
        ["zones"] = $"{Edge().LeftEnd:0}|{_edge.RightStart:0}-{_edge.RightEnd:0} of {_w}, bottom {_edge.Bottom:0}",
    };

    /// <summary>--viewer pointer: posts the mouse message to this window (the real input path), at a fraction of its size.</summary>
    internal void TestPointer(string act, double fx, double fy)
    {
        int x = (int)(fx * _w), y = (int)(fy * _h);
        int msg = act switch { "move" => 0x0200, "down" or "altdown" => 0x0201, "up" => 0x0202, "dbl" => 0x0203, "leave" => 0x02A3, "wheelup" or "wheeldown" => 0x020A, "rdown" => 0x0204, "rup" => 0x0205, "capture" => 0x0215, _ => 0 };
        if (msg == 0) return;
        _tracking = act != "leave";   // posted moves skip TrackMouseEvent: with the real mouse elsewhere its leave would come at once
        PostMessageW(_hwnd, msg, (IntPtr)(act == "wheelup" ? 120 << 16 : act == "wheeldown" ? -120 << 16 : act is "down" or "dbl" || act == "move" && _edge.Pressed != 0 ? 1 : 0), (IntPtr)((y << 16) | (x & 0xFFFF)));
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
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
}
