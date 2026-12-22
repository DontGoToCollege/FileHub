/// <summary>The Explorer window's snap layout: pictures and videos side by side with their folders, one tile per tab (add, close, swap, which tile has the keys, fullscreen, and leaving the layout).</summary>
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
    private bool TilesFit(int count) => TileLayout.Fits(count, Tiles.RenderSize, 5, TileLayout.Upright(Tiles.RenderSize));

    /// <summary>A tab can be added without pushing a tile out; says so when it can't.</summary>
    private bool RoomForTile()
    {
        if (!_tiled || TilesFit(_shown.Count + 1)) return true;
        Note(WindowFull);
        return false;
    }

    /// <summary>Snap left / right: the shown picture or video goes to that side and its folder opens on the other. False
    /// when this pane has no picture or video filling it, so the key keeps its usual meaning.</summary>
    public bool Snap(ExplorerPane pane, bool left)
    {
        var entry = Tabs.FirstOrDefault(t => t.Pane == pane);
        if (entry == null || !Viewing(pane) || pane.MediaItem is not { } item || !(MediaPane.IsPicture(item) || MediaPane.IsVideo(item))) return false;
        if (!TilesFit(_tiled ? _shown.Count + 1 : 2)) { Note(WindowFull); return true; }
        // the file's own folder (also from search results); the Recycle Bin's files sit elsewhere on disk
        string? dir = pane.Tab.Path == RecycleBin.Path ? RecycleBin.Path : Path.GetDirectoryName(item.FullPath);
        if (dir == null) return false;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (!_tiled) EnterTiles(entry);
        var folder = new TabEntry(new ExplorerTab(dir));
        folder.Pane.SetTile(true);
        Tabs.Insert(Tabs.IndexOf(entry) + 1, folder);
        TileLayout.Snap(_shown, entry, folder, left);
        ShowTiles();
        folder.Tab.RequestSelect(item.FullPath);
        FocusTile(folder);
        Dispatcher.BeginInvoke(() => Log.Info($"Snap: {_shown.Count} tiles in {clock.ElapsedMilliseconds} ms"), DispatcherPriority.ContextIdle);
        return true;
    }

    private void EnterTiles(TabEntry source)
    {
        _tilesFullscreen = source.Pane.ViewerState == ViewerState.Fullscreen;
        _tiled = true;
        _fullPane = null;   // the window looks after every tile now
        _dual = false; _slot = 0; DualToggle.IsChecked = false;
        Tiles.Only = null; Tiles.MinTile = TileLayout.MinTile; Tiles.AutoRows = true;
        TabRow.Visibility = Visibility.Collapsed;
        _shown.Clear(); _shown.Add(source);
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
        Tiles.MinTile = default; Tiles.AutoRows = false;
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
        Tiles.Show(_shown.Select(t => (UIElement)t.Pane).ToList(), even: true);
        foreach (var t in _shown) t.Pane.Media.Sharing = _shown.Count;   // one picture memory budget between them
        ApplyFrameless();
    }

    /// <summary>Activate while tiled: a tab that isn't a tile becomes one after the active tile, or takes its place when the window is full.</summary>
    private void ActivateTile(TabEntry entry)
    {
        _active?.Pane.PersistColumns();
        if (!_shown.Contains(entry))
        {
            int at = _active == null ? -1 : _shown.IndexOf(_active);
            bool fits = TilesFit(_shown.Count + 1);
            entry.Pane.SetTile(true);
            if (fits || at < 0) _shown.Insert(at + 1, entry);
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
    private (TileDrop Drop, int Target) _drop;
    private Rect _shape;            // the drop shape's strong part, in the panel
    private bool _saidFull;

    private (IReadOnlyList<Rect> Tiles, int From) DragTiles(MediaPane m) =>
        _tiled ? (Tiles.Rects(), _shown.FindIndex(t => t.Pane.Media == m)) : (new[] { new Rect(Tiles.RenderSize) }, 0);

    /// <summary>The top-middle zone and the pane's own tile in screen pixels (null: not tiled), for a press to know where
    /// it started.</summary>
    public (Rect? Top, Rect? Tile) SnapZonesOnScreen(MediaPane m)
    {
        var (tiles, from) = DragTiles(m);
        if (!_tiled || from < 0) return (null, null);
        Rect OnScreen(Rect r) => new(Tiles.PointToScreen(r.TopLeft), Tiles.PointToScreen(r.BottomRight));
        return (OnScreen(TileLayout.OnlyZone(tiles)), OnScreen(tiles[from]));
    }

    public bool SnapOverOther(MediaPane m, Point screen)
    {
        var (tiles, from) = DragTiles(m);
        return TileLayout.DropAt(tiles, from, Tiles.PointFromScreen(screen), m.SnapTopCounts).Drop is TileDrop.Swap or TileDrop.Only;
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
        bool fits = TilesFit(tiles.Count + 1);
        var at = Tiles.PointFromScreen(screen);
        _drop = SnapDrag.Target(tiles, from, at, fits, m.SnapTopCounts, m.SnapSideCounts);
        if (_drop.Drop == TileDrop.None)
        {
            _preview!.Away();
            if (!fits && !_saidFull && TileLayout.DropAt(tiles, from, at, m.SnapTopCounts, m.SnapSideCounts).Drop != TileDrop.None) { _saidFull = true; Note(WindowFull); }
            return;
        }
        Rect faint;
        if (_drop.Drop == TileDrop.Only) _shape = faint = new Rect(Tiles.RenderSize);   // the whole window
        else if (_drop.Drop == TileDrop.Swap) { _shape = tiles[_drop.Target]; faint = tiles[from]; }
        else
        {
            // the layout it really makes: the folder goes in beside the dragged tile (TileLayout.Snap)
            var after = Tiles.Preview(tiles.Count + 1);
            int mine = _drop.Drop == TileDrop.Before ? from : from + 1;
            _shape = after[mine]; faint = after[mine == from ? from + 1 : from];
        }
        _preview!.ShowAt(new Rect(Tiles.PointToScreen(default), Tiles.PointToScreen(new Point(Tiles.ActualWidth, Tiles.ActualHeight))), _shape, faint);
    }

    public void SnapDragDrop(MediaPane m, Point screen)
    {
        SnapDragOver(m, screen);
        var (drop, target) = _drop;
        SnapDragEnd(m);
        var entry = Tabs.FirstOrDefault(t => t.Pane.Media == m);
        if (entry == null || drop == TileDrop.None) return;
        if (drop == TileDrop.Only) KeepOnly(entry);
        else if (drop == TileDrop.Swap) { SwapTiles(_shown.IndexOf(entry), target); FocusTile(entry); }
        else Snap(entry.Pane, left: drop == TileDrop.Before);
    }

    /// <summary>The top-middle drop: every other tile closes (unsaved PDF changes ask first; cancel leaves all as it was)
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
            ["dragging"] = _dragPane != null, ["drop"] = _drop.Drop.ToString(), ["target"] = _drop.Target,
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
