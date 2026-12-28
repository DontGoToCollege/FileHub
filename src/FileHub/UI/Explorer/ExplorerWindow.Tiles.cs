/// <summary>The Explorer window's snap layout: pictures, videos and folders tiled, one tile per tab (add, close, move, swap, which tile has the keys, fullscreen, and leaving the layout).</summary>
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.Platform;
using FileHub.UI.Controls;

namespace FileHub.UI.Explorer;

public partial class ExplorerWindow
{
    // While tiled, _shown is the tiles in their order and _active the one that gets the keys. The tab strip is hidden;
    // tabs that aren't tiles wait in it. A tile is in its folder (Closed) or in the viewer (Full or Fullscreen).
    private bool _tiled, _tilesFullscreen, _escUsed;
    private const string WindowFull = "The window is full";

    public bool IsTiled => _tiled;
    /// <summary>Fullscreen belongs to the window while tiled: every tile in the viewer takes it, also one opened later.</summary>
    public bool TilesFullscreen => _tilesFullscreen;

    private static bool Viewing(ExplorerPane p) => p.ViewerState is ViewerState.Full or ViewerState.Fullscreen;

    private int ActiveTile => _active == null ? 0 : Math.Max(0, _shown.IndexOf(_active));

    // a new tile beside one of those there (Tiles.RoomFor says which); _shown stays in the layout's reading order
    private void AddTile(TabEntry t, (int At, TileSide Side) spot) => _shown.Insert(Tiles.Layout.Split(spot.At, spot.Side), t);

    /// <summary>A tab can be added without pushing a tile out; says so when it can't.</summary>
    private bool RoomForTile()
    {
        if (!_tiled || Tiles.RoomFor(ActiveTile, null) != null) return true;
        Note(WindowFull);
        return false;
    }

    /// <summary>Snap: the shown picture or video goes to that side and its folder opens in the other half. False
    /// when this pane has no picture or video filling it, so the key keeps its usual meaning.</summary>
    public bool Snap(ExplorerPane pane, TileSide side)
    {
        var entry = Tabs.FirstOrDefault(t => t.Pane == pane);
        if (entry == null || !Viewing(pane) || pane.MediaItem is not { } item || !(MediaPane.IsPicture(item) || MediaPane.IsVideo(item))) return false;
        if (Tiles.RoomFor(_tiled ? _shown.IndexOf(entry) : 0, TileLayout.Opposite(side), lone: !_tiled) is not { } spot) { Note(WindowFull); return true; }
        // the file's own folder (also from search results); the Recycle Bin's files sit elsewhere on disk
        string? dir = pane.Tab.Path == RecycleBin.Path ? RecycleBin.Path : Path.GetDirectoryName(item.FullPath);
        if (dir == null) return false;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (!_tiled) EnterTiles(entry);
        var folder = new TabEntry(new ExplorerTab(dir));
        folder.Pane.SetTile(true);
        Tabs.Insert(Tabs.IndexOf(entry) + 1, folder);
        AddTile(folder, spot);
        ShowTiles();
        folder.Tab.RequestSelect(item.FullPath);
        FocusTile(folder);
        Dispatcher.BeginInvoke(() => Log.Info($"Snap: {_shown.Count} tiles in {clock.ElapsedMilliseconds} ms"), DispatcherPriority.ContextIdle);
        return true;
    }

    /// <summary>A dragged tile onto the side of another: it moves there and that one gives up the half.</summary>
    private void MoveTile(TabEntry entry, int target, TileSide side)
    {
        int from = _shown.IndexOf(entry);
        if (!_tiled || from < 0 || target < 0 || target >= _shown.Count || target == from) return;
        int to = Tiles.Layout.MoveTile(from, target, side);
        _shown.RemoveAt(from);
        _shown.Insert(to, entry);
        ShowTiles();
        FocusTile(entry);
    }

    private void EnterTiles(TabEntry source)
    {
        _tilesFullscreen = source.Pane.ViewerState == ViewerState.Fullscreen;
        _tiled = true;
        _fullPane = null;   // the window looks after every tile now
        _dual = false; _slot = 0; DualToggle.IsChecked = false;
        Tiles.Only = null; Tiles.MinTile = TileLayout.MinTile;
        TabRow.Visibility = Visibility.Collapsed;
        _shown.Clear(); _shown.Add(source);
        Tiles.Show(new UIElement[] { source.Pane });   // one tile to split, also out of a dual pane
        source.Pane.SetTile(true);
        WatchTiles(true);
    }

    /// <summary>One tile left: the window is its usual self again, with that tab's picture in Full window or its folder.</summary>
    private void LeaveTiles()
    {
        CancelSnapDrag();
        var keep = _shown[0];
        bool viewing = Viewing(keep.Pane);
        _tiled = false;
        WatchTiles(false);
        // one player stays: the remaining tile's, else one that shows nothing
        var spare = Videos.FirstOrDefault(h => h.User == keep.Pane.Media) ?? Videos.FirstOrDefault(h => h.User?.Needs(h) != true) ?? Videos.LastOrDefault();
        foreach (var h in Videos.Where(h => h != spare).ToList()) RetirePlayer(h);
        Tiles.MinTile = default;
        keep.Pane.SetTile(false);
        if (viewing) { _fullPane = keep.Pane; Tiles.Only = keep.Pane; }
        else
        {
            if (_tilesFullscreen) LeaveFullscreen();
            TabRow.Visibility = Visibility.Visible;
        }
        _tilesFullscreen = false;
        ApplyFrameless();
        ShowPanes();
        FocusTile(keep);
        UpdateTitle();
        if (viewing) return;
        if (AppSettings.Current.Explorer.ShowPreviewPane) keep.Pane.SetViewerState(ViewerState.Split, animate: false);
    }

    private void ShowTiles()
    {
        CancelSnapDrag();
        Tiles.Show(_shown.Select(t => (UIElement)t.Pane).ToList());
        foreach (var t in _shown) t.Pane.Media.Sharing = _shown.Count;   // one picture memory budget between them
        ApplyFrameless();
    }

    /// <summary>Activate while tiled: a tab that isn't a tile becomes one beside the active tile (or the largest with room), or takes the active one's place when the window is full.</summary>
    private void ActivateTile(TabEntry entry)
    {
        _active?.Pane.PersistColumns();
        if (!_shown.Contains(entry))
        {
            int at = ActiveTile;
            var spot = Tiles.RoomFor(at, null);
            entry.Pane.SetTile(true);
            if (spot is { } s) AddTile(entry, s);
            else
            {
                _shown[at].Pane.SetViewerState(ViewerState.Closed, animate: false);
                _shown[at].Pane.SetTile(false);
                _shown[at] = entry;
            }
            ShowTiles();
        }
        FocusTile(entry);
    }

    private void CloseTile(TabEntry entry)
    {
        if (!Tabs.Contains(entry)) return;
        int at = _shown.IndexOf(entry);
        entry.Pane.PersistColumns();
        entry.Tab.CancelLoads();
        _closed.Push(entry.Tab.Path);
        entry.Pane.Retire();
        Tabs.Remove(entry);
        foreach (var h in Videos.Where(h => h.User == entry.Pane.Media).ToList()) RetirePlayer(h);   // the tile's mpv goes with it
        if (at < 0) return;
        Tiles.Layout.Remove(at);
        _shown.RemoveAt(at);
        if (entry == _active) _active = null;
        if (_shown.Count == 1) { LeaveTiles(); return; }
        ShowTiles();
        if (_active == null) FocusTile(_shown[TileLayout.AfterClose(at, _shown.Count)]); else MarkTiles();
    }

    public void CloseTileOf(ExplorerPane pane) { if (Tabs.FirstOrDefault(t => t.Pane == pane) is { } t) CloseTab(t); }

    private void SwapTiles(int a, int b)
    {
        if (!_tiled || a == b || a < 0 || b < 0 || a >= _shown.Count || b >= _shown.Count) return;
        CancelSnapDrag();
        (_shown[a], _shown[b]) = (_shown[b], _shown[a]);
        Tiles.Show(_shown.Select(t => (UIElement)t.Pane).ToList());
    }

    /// <summary>Makes a tile the active one and gives it the keys.</summary>
    private void FocusTile(TabEntry t)
    {
        SetActive(t);
        // tests drive a window that must not take focus
        if (!App.TestMode) Dispatcher.BeginInvoke(() => t.Pane.TakeKeys(), DispatcherPriority.Loaded);
    }

    private void MarkTiles()
    {
        if (!_tiled) return;
        foreach (var t in _shown) t.Pane.SetTileActive(t == _active, line: _framedChrome == null);   // frameless: no mark
        UpdateTitle();
    }

    public void ToggleTilesFullscreen()
    {
        if (!_tiled) return;
        _tilesFullscreen = !_tilesFullscreen;
        if (_tilesFullscreen) EnterFullscreen(); else LeaveFullscreen();
        foreach (var t in _shown.Where(t => Viewing(t.Pane))) t.Pane.SetViewerState(ViewerState.Full, animate: false);   // the pane takes the window's state
        ApplyFrameless();
    }

    /// <summary>Esc on a tile: from the viewer back to its folder, from its folder the tile closes.</summary>
    public void TileEsc()
    {
        if (!_tiled || _active is not { } t) return;
        if (!Viewing(t.Pane)) CloseTab(t);
        else if (!t.Pane.Media.PdfScroll("Esc")) t.Pane.LeaveViewer();   // the PDF's find bar or properties close first
    }

    // ------------------------------------------------------------------ the snap drag (SnapDrag; MediaPane forwards the mouse)
    // Also from a single Full window: then its one tile is the whole panel.

    private MediaPane? _dragPane;   // the pane being dragged, once the press has become a drag
    private SnapPreview? _preview;
    private (TileDrop Drop, int Target, TileSide Side) _drop;
    private Rect _shape;            // the drop shape's strong part, in the panel
    private bool _saidFull;

    private (IReadOnlyList<Rect> Tiles, int From) DragTiles(MediaPane m) =>
        _tiled ? (Tiles.Rects(), _shown.FindIndex(t => t.Pane.Media == m)) : (new[] { new Rect(Tiles.RenderSize) }, 0);

    /// <summary>The top strip (null: not tiled) and the pane's own tile in screen pixels, for a press to know where it
    /// started.</summary>
    public (Rect? Top, Rect? Tile) SnapZonesOnScreen(MediaPane m)
    {
        var (tiles, from) = DragTiles(m);
        if (from < 0) return (null, null);
        Rect OnScreen(Rect r) => new(Tiles.PointToScreen(r.TopLeft), Tiles.PointToScreen(r.BottomRight));
        return (_tiled ? OnScreen(TileLayout.OnlyZone(tiles)) : null, OnScreen(tiles[from]));
    }

    public void SnapDragOver(MediaPane m, Point screen)
    {
        if (_dragPane != m)
        {
            CancelSnapDrag();
            _dragPane = m; _saidFull = false;
            if (_preview == null)
            {
                // the window changing under the shape ends the drag
                Deactivated += (_, _) => CancelSnapDrag();
                LocationChanged += (_, _) => CancelSnapDrag();
                SizeChanged += (_, _) => CancelSnapDrag();
                StateChanged += (_, _) => CancelSnapDrag();
            }
            if (_preview is not { Gone: false }) _preview = new SnapPreview(this);
        }
        var (tiles, from) = DragTiles(m);
        if (from < 0) return;
        _drop = TileLayout.DropAt(tiles, from, Tiles.PointFromScreen(screen), m.SnapTopCounts, m.SnapSideCounts);
        bool own = _drop.Drop == TileDrop.Edge && _drop.Target == from;
        if (own && !m.CanSnapDrag) _drop = (TileDrop.None, -1, default);   // a folder on itself
        Rect faint = default;
        if (_drop.Drop == TileDrop.Only) _shape = faint = new Rect(Tiles.RenderSize);   // the whole window
        else if (_drop.Drop == TileDrop.Swap) { _shape = tiles[_drop.Target]; faint = tiles[from]; }
        else if (_drop.Drop == TileDrop.Edge)
        {
            // the layout it really makes: onto itself the folder takes the other half, onto another tile it splits that one
            var two = own ? Tiles.Trial(-1, from, TileLayout.Opposite(_drop.Side), lone: !_tiled) : Tiles.Trial(from, _drop.Target, _drop.Side);
            if (two is { } t) (_shape, faint) = own ? (t.Kept, t.Moved) : (t.Moved, t.Kept);
            else
            {
                _drop = (TileDrop.None, -1, default);
                if (!_saidFull) { _saidFull = true; Note(WindowFull); }
            }
        }
        if (_drop.Drop == TileDrop.None) { _preview!.Away(); return; }
        _preview!.ShowAt(new Rect(Tiles.PointToScreen(default), Tiles.PointToScreen(new Point(Tiles.ActualWidth, Tiles.ActualHeight))), _shape, faint);
    }

    public void SnapDragDrop(MediaPane m, Point screen)
    {
        SnapDragOver(m, screen);
        var (drop, target, side) = _drop;
        SnapDragEnd(m);
        var entry = Tabs.FirstOrDefault(t => t.Pane.Media == m);
        if (entry == null || drop == TileDrop.None) return;
        if (drop == TileDrop.Only) KeepOnly(entry);
        else if (drop == TileDrop.Swap) { SwapTiles(_shown.IndexOf(entry), target); FocusTile(entry); }
        else if (!_tiled || target == _shown.IndexOf(entry)) Snap(entry.Pane, side);
        else MoveTile(entry, target, side);
    }

    /// <summary>The top strip's drop: every other tile closes (unsaved PDF changes ask first; cancel leaves all as it was)
    /// and this one fills the window, its video playing on. Tabs that aren't tiles stay.</summary>
    private void KeepOnly(TabEntry keep, bool asked = false)
    {
        if (!_tiled || !_shown.Contains(keep)) return;
        var others = _shown.Where(t => t != keep).ToList();
        if (!asked && AskBeforeClosing(others.Select(t => t.Pane).ToList(), () => KeepOnly(keep, true))) return;
        FocusTile(keep);
        foreach (var t in others) CloseTab(t, asked: true);
    }

    public void SnapDragEnd(MediaPane m)
    {
        if (_dragPane != m) return;
        _dragPane = null; _drop = default;
        _preview?.Away();
    }

    /// <summary>True when there was a drag to cancel.</summary>
    public bool CancelSnapDrag()
    {
        if (_dragPane is not { } m) return false;
        m.SnapCancel();
        return true;
    }

    /// <summary>--viewer-state: the drag's drop and shape (window coordinates, as the tiles are given).</summary>
    public object SnapInfo()
    {
        var at = Tiles.TranslatePoint(_shape.TopLeft, this);
        return new Dictionary<string, object?>
        {
            ["dragging"] = _dragPane != null, ["drop"] = _drop.Drop == TileDrop.Edge ? _drop.Side.ToString() : _drop.Drop.ToString(), ["target"] = _drop.Target,
            ["shape"] = _preview?.On == true ? $"{at.X:0.##},{at.Y:0.##} {_shape.Width:0.##}x{_shape.Height:0.##}" : null,
            ["overlay"] = _preview?.Handle.ToInt64() ?? 0, ["overlayVisible"] = _preview?.IsVisible == true,
            ["overlayForeground"] = _preview != null && Native.GetForegroundWindow() == _preview.Handle,
        };
    }

    /// <summary>A short note over the window (a popup, so it shows over a video too).</summary>
    private void Note(string text)
    {
        Log.Info("Window note: " + text);
        if (App.TestMode) return;
        var tip = new ToolTip { Content = text, PlacementTarget = Tiles, Placement = System.Windows.Controls.Primitives.PlacementMode.Center, IsOpen = true };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => { timer.Stop(); tip.IsOpen = false; };
        timer.Start();
    }

    /// <summary>--viewer-state: the tiles in their order.</summary>
    public object? TileInfo() => !_tiled ? null : _shown.Select(t =>
    {
        var o = t.Pane.TranslatePoint(default, this);
        return $"{(t == _active ? "*" : "")}{t.Tab.Path} [{t.Pane.ViewerState}] {o.X:0.##},{o.Y:0.##} {t.Pane.ActualWidth:0.##}x{t.Pane.ActualHeight:0.##} "
             + $"file={(Viewing(t.Pane) ? t.Pane.MediaItem?.Name : "")} selected={t.Pane.FileList.SelectedItem?.Name} {t.Pane.TileMediaInfo()}";
    }).ToList();
}
