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
    // Full window hides the tab strip and has the tile panel show this pane only. The pane never changes parent
    // (a native child window lives in it): it is only given the whole area.

    private sealed record ScreenSnapshot(WindowState State, Platform.Native.RECT Bounds, System.Windows.Shell.WindowChrome Chrome);
    private ScreenSnapshot? _screenSnap;
    private ExplorerPane? _fullPane;   // the pane in Full window or fullscreen, if any

    private void OnViewerState(ExplorerPane pane, ViewerState old, ViewerState s)
    {
        if (_tiled) { if (pane.IsTile) { ApplyFrameless(); UpdateTileCaption(); } return; }
        bool full = s is ViewerState.Full or ViewerState.Fullscreen;
        if (full && _fullPane == null && SlotOf(pane) >= 0) EnterFull(pane);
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
        // tiled: only while a tile is in the viewer, so a window of nothing but folders is never left without its caption
        bool on = AppSettings.Current.Viewer.Frameless && (_tiled ? _shown.Any(t => Viewing(t.Pane)) : _fullPane?.ViewerState == ViewerState.Full);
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
        if (!_tiled) return;
        foreach (var t in _shown) t.Pane.Media.ApplyChrome();
        MarkTiles();
    }

    /// <summary>Puts a Full window or fullscreen pane back to Split (or Closed, if it was) at once (tab switch, close, tear-off, dual pane, window closing).</summary>
    private void EndFull() => _fullPane?.SetViewerState(_fullPane.BeforeFull, animate: false);

    private void EnterFull(ExplorerPane pane)
    {
        _fullPane = pane;
        TabRow.Visibility = Visibility.Collapsed;
        Tiles.Only = pane;
        OnMediaItem(pane);
    }

    private void LeaveFull()
    {
        if (_fullPane == null) return;
        TabRow.Visibility = Visibility.Visible;
        Tiles.Only = null;
        _fullPane = null;
        ResetCaption();
    }

    /// <summary>In Full window the caption names the shown file; the window's Title (what AutoHotkey reads) stays the folder's name.</summary>
    private void OnMediaItem(ExplorerPane pane)
    {
        if (_tiled) { if (pane == _active?.Pane) UpdateTileCaption(); return; }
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
