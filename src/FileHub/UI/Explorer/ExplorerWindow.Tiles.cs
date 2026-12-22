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
    }

    /// <summary>One tile left: the window is its usual self again, with that tab's picture in Full window or its folder.</summary>
    private void LeaveTiles()
    {
        var keep = _shown[0];
        bool viewing = Viewing(keep.Pane);
        _tiled = false;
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
        if (viewing) { OnMediaItem(keep.Pane); return; }
        ResetCaption();
        if (AppSettings.Current.Explorer.ShowPreviewPane) keep.Pane.SetViewerState(ViewerState.Split, animate: false);
    }

    private void ShowTiles()
    {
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
        UpdateTileCaption();
    }

    /// <summary>The caption names the active tile's file, else it's the window's title (the active tile's folder).</summary>
    private void UpdateTileCaption()
    {
        if (_active?.Pane is { } p && Viewing(p) && p.MediaItem is { } item) CaptionTitle.Text = item.Name;
        else ResetCaption();
    }

    private void ResetCaption() => CaptionTitle.SetBinding(System.Windows.Documents.Run.TextProperty,
        new System.Windows.Data.Binding(nameof(Title)) { Source = this, Mode = System.Windows.Data.BindingMode.OneWay });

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
