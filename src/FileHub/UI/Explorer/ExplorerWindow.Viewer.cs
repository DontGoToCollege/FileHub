using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FileHub.Core.Settings;
using FileHub.UI.Common;
using FileHub.UI.Controls;

namespace FileHub.UI.Explorer;

/// <summary>The Explorer window's side of the media viewer: its video players, Full window, frameless and fullscreen.</summary>
public partial class ExplorerWindow
{
    // ------------------------------------------------------------------ media viewer: Full window and fullscreen
    // Full window hides the tab strip and has the tile panel show this pane only. The pane never changes parent
    // (a native child window lives in it): it is only given the whole area.

    // ------------------------------------------------------------------ video players
    // One VideoHost (and mpv) per window; while tiled up to MaxPlayers, one for each tile that plays. MediaPane moves them.

    private const int MaxPlayers = 9;
    public List<VideoHost> Videos { get; } = new();
    private readonly List<Task> _quitting = new();   // players on their way out: the window may not close before they're gone
    private bool _playersClosing, _closeWaiting;

    /// <summary>The player a pane takes: its own, a free one, a new one, else the one whose pane was used longest ago.
    /// Null while the window is closing.</summary>
    public VideoHost? PlayerFor(MediaPane pane)
    {
        if (_playersClosing) return null;
        int i = TileLayout.PickPlayer(Videos.Select(h => (h.User == pane, h.User?.Needs(h) == true, h.User?.UsedAt ?? 0)).ToList(), _tiled ? MaxPlayers : pane.IsPreview ? 2 : 1);
        if (i >= 0) return Videos[i];
        var made = new VideoHost(this);
        Videos.Add(made);
        return made;
    }

    /// <summary>A player goes for good: mpv quits first, off this thread (destroying the host while mpv hangs would hang
    /// this window as long as mpv does), and only then its window.</summary>
    private void RetirePlayer(VideoHost h)
    {
        h.User?.LostVideo(h);
        h.User = null; h.Closing = true;
        h.Visibility = Visibility.Hidden;
        Videos.Remove(h);
        var quit = h.Player.Quit();
        _quitting.RemoveAll(t => t.IsCompleted);
        _quitting.Add(quit);
        quit.ContinueWith(_ => Dispatcher.BeginInvoke(() => { (h.Parent as Panel)?.Children.Remove(h); h.Dispose(); }), TaskScheduler.Default);
    }

    /// <summary>The quick preview has closed (it may have played two videos side by side): one player stays.</summary>
    public void KeepOnePlayer()
    {
        if (_tiled || _playersClosing || Videos.Count < 2) return;
        var keep = Videos.FirstOrDefault(h => h.User?.Needs(h) == true) ?? Videos[0];
        foreach (var h in Videos.Where(h => h != keep).ToList()) RetirePlayer(h);
    }

    private void QuitPlayersBeforeClose(System.ComponentModel.CancelEventArgs e)
    {
        _playersClosing = true;
        foreach (var h in Videos) { h.Closing = true; _quitting.Add(h.Player.Quit()); }
        _quitting.RemoveAll(t => t.IsCompleted);
        if (_quitting.Count == 0) return;
        e.Cancel = true;
        if (_closeWaiting) return;
        _closeWaiting = true;
        Task.WhenAll(_quitting).ContinueWith(_ => Dispatcher.BeginInvoke(() => { _closeWaiting = false; Close(); }), TaskScheduler.Default);
    }

    private void DisposePlayers()
    {
        foreach (var h in Videos) h.Dispose();
        Videos.Clear();
    }

    // A double-click in a viewer's top-left section closes it also where Windows has the mouse: the frameless window's
    // caption strip (still a caption everywhere else: drag to move, double-click to maximize).
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle)?.AddHook(CaptionHook);
    }

    private IntPtr CaptionHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != 0x00A3 /* WM_NCLBUTTONDBLCLK */ || wParam.ToInt64() != 2 /* HTCAPTION */) return IntPtr.Zero;
        long l = lParam.ToInt64();
        var at = new Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF));
        var panes = _tiled ? _shown.Select(t => t.Pane) : _fullPane is { } f ? new[] { f } : Enumerable.Empty<ExplorerPane>();
        handled = panes.Any(p => p.Media.CloseAtScreen(at));
        return IntPtr.Zero;
    }

    private sealed record ScreenSnapshot(WindowState State, Platform.Native.RECT Bounds, System.Windows.Shell.WindowChrome Chrome);
    private ScreenSnapshot? _screenSnap;
    private ExplorerPane? _fullPane;   // the pane in Full window or fullscreen, if any

    private void OnViewerState(ExplorerPane pane, ViewerState old, ViewerState s)
    {
        if (_tiled) { if (pane.IsTile) { ApplyFrameless(); UpdateTitle(); } return; }
        bool full = s is ViewerState.Full or ViewerState.Fullscreen;
        if (full && _fullPane == null && SlotOf(pane) >= 0) EnterFull(pane);
        if (pane != _fullPane) return;   // a pane not on screen changes nothing here
        if (s == ViewerState.Fullscreen) EnterFullscreen(); else LeaveFullscreen();
        if (!full) LeaveFull();
        ApplyFrameless();
        UpdateTitle();
    }

    private System.Windows.Shell.WindowChrome? _framedChrome;   // the normal chrome while frameless is on

    /// <summary>Frameless (T, remembered): Full window with no caption row or frame. The window keeps its size and resize
    /// border, and the top 32 px stay a caption (drag to move; VideoHost passes them through). Fullscreen has its own chrome.</summary>
    private void ApplyFrameless()
    {
        // no lines between tiles wherever they have no frame either: frameless, and fullscreen
        Tiles.Seamless = _tiled && (_tilesFullscreen || AppSettings.Current.Viewer.Frameless) && _shown.Any(t => Viewing(t.Pane));
        foreach (var t in _shown) t.Pane.SetListFrame(!Tiles.Seamless);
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
        UpdateTitle();
    }

    private void LeaveFull()
    {
        if (_fullPane == null) return;
        TabRow.Visibility = Visibility.Visible;
        Tiles.Only = null;
        _fullPane = null;
        UpdateTitle();
    }

    private void OnMediaItem(ExplorerPane pane)
    {
        if (pane == (_tiled ? _active?.Pane : _fullPane)) UpdateTitle();
    }

    /// <summary>The one place the window's title and caption are set. While the viewer is what the window shows (Full window,
    /// fullscreen, the active tile) the title names the viewer and the file (WindowTitles) and the caption the file; else
    /// both are the folder's name.</summary>
    public void UpdateTitle()
    {
        if (_active is not { } active) return;
        var p = _tiled ? active.Pane : _fullPane;
        var viewed = p?.ViewerState is ViewerState.Full or ViewerState.Fullscreen ? p.MediaItem : null;
        string folder = active.Tab.WindowTitle;   // the other pane or tile keeps off it
        Title = WindowTitles.For(folder, viewed);
        CaptionTitle.Text = viewed?.Name ?? folder;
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
