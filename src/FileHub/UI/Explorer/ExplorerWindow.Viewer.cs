using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FileHub.Core.Settings;
using FileHub.UI.Common;
using FileHub.UI.Controls;

namespace FileHub.UI.Explorer;

/// <summary>The Explorer window's side of the media viewer: Full window, frameless and fullscreen.</summary>
public partial class ExplorerWindow
{
    // ------------------------------------------------------------------ media viewer: Full window and fullscreen
    // Full window collapses the tab strip and, in dual pane, the other pane and the splitter. The pane never changes
    // host (a native child window will live in it): its siblings collapse, and a snapshot puts them back exactly.

    private sealed record FullSnapshot(Visibility TabRow, GridLength Left, GridLength SplitW, GridLength Right, Visibility Splitter, Visibility Host, Visibility Host2, bool InRight);
    private sealed record ScreenSnapshot(WindowState State, Platform.Native.RECT Bounds, System.Windows.Shell.WindowChrome Chrome);
    private FullSnapshot? _fullSnap;
    private ScreenSnapshot? _screenSnap;
    private ExplorerPane? _fullPane;   // the pane in Full window or fullscreen, if any

    private void OnViewerState(ExplorerPane pane, ViewerState old, ViewerState s)
    {
        bool full = s is ViewerState.Full or ViewerState.Fullscreen;
        if (full && _fullPane == null && (Host.Content == pane || Host2.Content == pane)) EnterFull(pane);
        if (pane != _fullPane) return;   // a pane not on screen changes nothing here
        if (s == ViewerState.Fullscreen) EnterFullscreen(); else LeaveFullscreen();
        if (!full) LeaveFull();
        ApplyFrameless();
    }

    private System.Windows.Shell.WindowChrome? _framedChrome;   // the normal chrome while frameless is on

    /// <summary>Frameless (T, remembered): Full window with no caption row or frame. The window keeps its size and resize
    /// border, and the top 32 px stay a caption (drag to move; VideoHost passes them through). Fullscreen has its own chrome.</summary>
    private void ApplyFrameless()
    {
        if (_screenSnap != null) return;
        bool on = AppSettings.Current.Viewer.Frameless && _fullPane?.ViewerState == ViewerState.Full;
        if (on)
        {
            _framedChrome ??= System.Windows.Shell.WindowChrome.GetWindowChrome(this);
            CaptionRow.Height = new GridLength(0);
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome
                { CaptionHeight = 32, GlassFrameThickness = new Thickness(0), ResizeBorderThickness = new Thickness(6), UseAeroCaptionButtons = false, CornerRadius = default });
        }
        else if (_framedChrome is { } c)
        {
            _framedChrome = null;
            CaptionRow.Height = new GridLength(32);
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, c);
        }
    }

    /// <summary>Puts a Full window or fullscreen pane back to Split (or Closed, if it was) at once (tab switch, close, tear-off, dual pane, window closing).</summary>
    private void EndFull() => _fullPane?.SetViewerState(_fullPane.BeforeFull, animate: false);

    private void EnterFull(ExplorerPane pane)
    {
        bool right = Host2.Content == pane;
        _fullPane = pane;
        _fullSnap = new(TabRow.Visibility, LeftCol.Width, SplitCol.Width, RightCol.Width, Split.Visibility, Host.Visibility, Host2.Visibility, right);
        TabRow.Visibility = Visibility.Collapsed;
        Split.Visibility = Visibility.Collapsed;
        (right ? Host : Host2).Visibility = Visibility.Collapsed;
        LeftCol.Width = right ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        SplitCol.Width = new GridLength(0);
        RightCol.Width = right ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        OnMediaItem(pane);
    }

    private void LeaveFull()
    {
        if (_fullSnap is not { } f) return;
        TabRow.Visibility = f.TabRow;
        LeftCol.Width = f.Left; SplitCol.Width = f.SplitW; RightCol.Width = f.Right;
        Split.Visibility = f.Splitter; Host.Visibility = f.Host; Host2.Visibility = f.Host2;
        _fullSnap = null; _fullPane = null;
        CaptionTitle.SetBinding(System.Windows.Documents.Run.TextProperty, new System.Windows.Data.Binding(nameof(Title)) { Source = this, Mode = System.Windows.Data.BindingMode.OneWay });
    }

    /// <summary>In Full window the caption names the shown file; the window's Title (what AutoHotkey reads) stays the folder's name.</summary>
    private void OnMediaItem(ExplorerPane pane)
    {
        if (pane == _fullPane) CaptionTitle.Text = pane.MediaItem?.Name ?? Title;
    }

    /// <summary>Fullscreen: the caption row goes too and the window covers its whole monitor (restored to Normal first,
    /// then sized in physical pixels: a maximized WindowChrome window hangs off the edges). Test windows stay where
    /// they are, off-screen: only the layout changes.</summary>
    private void EnterFullscreen()
    {
        if (_screenSnap != null) return;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var mon = System.Windows.Forms.Screen.FromHandle(hwnd).Bounds;   // the monitor it's on now, before un-maximizing
        var state = WindowState;
        if (!App.TestMode && state != WindowState.Normal) WindowState = WindowState.Normal;
        Platform.Native.GetWindowRect(hwnd, out var r);
        _screenSnap = new(state, r, System.Windows.Shell.WindowChrome.GetWindowChrome(this));
        CaptionRow.Height = new GridLength(0);
        // no caption strip, frame or caption buttons: the client area is the whole window
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome
            { CaptionHeight = 0, GlassFrameThickness = new Thickness(0), ResizeBorderThickness = new Thickness(0), UseAeroCaptionButtons = false, CornerRadius = default });
        if (!App.TestMode) Platform.Native.SetWindowBounds(hwnd, new Platform.Native.RECT { Left = mon.Left, Top = mon.Top, Right = mon.Right, Bottom = mon.Bottom });
    }

    private void LeaveFullscreen()
    {
        if (_screenSnap is not { } s) return;
        _screenSnap = null;
        CaptionRow.Height = new GridLength(32);
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, s.Chrome);
        if (App.TestMode) return;
        Platform.Native.SetWindowBounds(new System.Windows.Interop.WindowInteropHelper(this).Handle, s.Bounds);
        if (s.State == WindowState.Maximized) WindowState = WindowState.Maximized;
    }
}
