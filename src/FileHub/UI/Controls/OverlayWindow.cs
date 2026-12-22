/// <summary>A see-through window drawn over an Explorer window (WPF can't draw over mpv's): owned by it, click-through, never activated, never in the taskbar or Alt+Tab.</summary>
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace FileHub.UI.Controls;

internal class OverlayWindow : Window
{
    private readonly IntPtr _hwnd;

    protected OverlayWindow(Window owner, double size)
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false; ShowActivated = false; Topmost = false; Focusable = false;
        Width = Height = size;
        Owner = owner;
        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        Closed += (_, _) => Gone = true;   // its owner closing closes it first: nothing may touch it after
        SetWindowLongPtrW(_hwnd, -20 /* GWL_EXSTYLE */, (IntPtr)((long)GetWindowLongPtrW(_hwnd, -20) | 0x08000000 /* NOACTIVATE */ | 0x20 /* TRANSPARENT */ | 0x80 /* TOOLWINDOW */));
        // Windows hides owned windows with a minimized owner and shows them again on restore: an overlay stays hidden until asked for
        HwndSource.FromHwnd(_hwnd).AddHook((IntPtr h, int msg, IntPtr wp, IntPtr lp, ref bool handled) => { handled = msg == 0x0018 && wp != IntPtr.Zero && lp == (IntPtr)3 /* SW_PARENTOPENING */; return IntPtr.Zero; });
    }

    public IntPtr Handle => _hwnd;
    public bool Gone { get; private set; }

    /// <summary>Screen pixels.</summary>
    protected void Place(int x, int y) => SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0, 0x0001 /* NOSIZE */ | 0x0004 /* NOZORDER */ | 0x0010 /* NOACTIVATE */);
    protected void Place(int x, int y, int w, int h) => SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, 0x0004 | 0x0010);

    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
}
