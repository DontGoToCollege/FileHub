using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace FileHub.UI.Controls;

/// <summary>
/// The video's edge arrow (EdgeSwipe). WPF can't draw over mpv's window (airspace), so the arrow is a tiny see-through
/// window of its own: owned by the Explorer window (it stays just above it and goes behind whatever covers it), click-through
/// (the mouse stays the video host's) and never activated or shown in the taskbar or Alt+Tab.
/// </summary>
internal sealed class EdgeArrowWindow : Window
{
    private readonly System.Windows.Controls.Border _left = PictureView.EdgeArrow(-1), _right = PictureView.EdgeArrow(1);
    private readonly IntPtr _hwnd;
    private int _dir;

    public EdgeArrowWindow(Window owner)
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false; ShowActivated = false; Topmost = false; Focusable = false;
        Width = Height = EdgeSwipe.ArrowSize;
        Owner = owner;
        Content = new System.Windows.Controls.Grid { Children = { _left, _right } };
        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        Closed += (_, _) => Gone = true;   // its owner closing closes it first: nothing may touch it after
        SetWindowLongPtrW(_hwnd, -20 /* GWL_EXSTYLE */, (IntPtr)((long)GetWindowLongPtrW(_hwnd, -20) | 0x08000000 /* NOACTIVATE */ | 0x20 /* TRANSPARENT */ | 0x80 /* TOOLWINDOW */));
        // Windows hides owned windows with a minimized owner and shows them again on restore: the arrow stays hidden until hovered
        HwndSource.FromHwnd(_hwnd).AddHook((IntPtr h, int msg, IntPtr wp, IntPtr lp, ref bool handled) => { handled = msg == 0x0018 && wp != IntPtr.Zero && lp == (IntPtr)3 /* SW_PARENTOPENING */; return IntPtr.Zero; });
    }

    public IntPtr Handle => _hwnd;
    public bool Gone { get; private set; }
    /// <summary>The arrow shown (-1 left, +1 right, 0 none or fading out).</summary>
    public int Dir => _dir;

    /// <summary>That arrow, fading in, centred on (<paramref name="x"/>, <paramref name="y"/>) in screen pixels.</summary>
    public void ShowAt(int dir, int x, int y, double s)
    {
        int half = (int)Math.Round(EdgeSwipe.ArrowSize * s / 2);
        if (!IsVisible) Show();   // both arrows are see-through until the fade, so its first place never shows
        SetWindowPos(_hwnd, IntPtr.Zero, x - half, y - half, 0, 0, 0x0001 /* NOSIZE */ | 0x0004 /* NOZORDER */ | 0x0010 /* NOACTIVATE */);
        if (dir == _dir) return;
        if (_dir != 0) { var old = _dir < 0 ? _left : _right; old.BeginAnimation(OpacityProperty, null); old.Opacity = 0; }
        _dir = dir;
        PictureView.Fade(dir < 0 ? _left : _right, true);
    }

    /// <summary>Fades out (<paramref name="now"/>: gone at once: the video hid, the window moved).</summary>
    public void Away(bool now = false)
    {
        if (Gone || _dir == 0 && !now) return;
        var a = _dir < 0 ? _left : _right; _dir = 0;
        if (now || !IsVisible) { _left.BeginAnimation(OpacityProperty, null); _right.BeginAnimation(OpacityProperty, null); _left.Opacity = _right.Opacity = 0; Hide(); return; }
        PictureView.Fade(a, false, () => { if (_dir == 0 && !Gone) Hide(); });
    }

    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
}
