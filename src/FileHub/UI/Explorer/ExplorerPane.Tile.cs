/// <summary>An Explorer pane as a tile of the window's snap layout: its chrome, the active mark, its ✕, and going back to its folder when the shown file goes.</summary>
using System.Windows;
using System.Windows.Threading;
using FileHub.Core.Settings;
using FileHub.UI.Controls;

namespace FileHub.UI.Explorer;

public partial class ExplorerPane
{
    /// <summary>A tile has no side pane: it shows its folder (Closed) or its viewer (Full, Fullscreen), and no
    /// navigation tree, command bar or status bar.</summary>
    public bool IsTile { get; private set; }
    private bool _tileActive;
    private DispatcherTimer? _goneTimer;

    public void SetTile(bool on)
    {
        if (on == IsTile) return;
        IsTile = on;
        Media.SetTile(on);
        if (on)
        {
            if (_viewerState == ViewerState.Split) SetViewerState(ViewerState.Closed, animate: false);
            _beforeFull = ViewerState.Closed;
        }
        else
        {
            _goneTimer?.Stop();
            SetTileActive(false, line: false);
            SetListFrame(true);
            if (IsFull(_viewerState)) _beforeFull = AppSettings.Current.Explorer.ShowPreviewPane ? ViewerState.Split : ViewerState.Closed;
        }
        TileCloseBtn.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        FwdBtn.Visibility = RefreshBtn.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        if (_viewerState != ViewerState.Closed) Divider.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        ApplyChrome();
        _compact = null;
        ApplyCompact(ActualWidth);
    }

    /// <summary>The list card's outline: off where tiles meet with no lines, as it would read as one.</summary>
    public void SetListFrame(bool on) => ListBorder.BorderThickness = new Thickness(on ? 1 : 0);

    /// <summary>The tile is closing: nothing of it may still run.</summary>
    public void Retire() { StopSettle(); _goneTimer?.Stop(); Media.DropMedia(); }

    public void SetTileActive(bool active, bool line)
    {
        _tileActive = active;
        if (active) Media.Used();
        TileLine.Visibility = active && line ? Visibility.Visible : Visibility.Collapsed;
        Media.SetActiveLine(active && line);
    }

    /// <summary>The keys go to what the tile shows.</summary>
    public void TakeKeys() { if (IsFull(_viewerState)) Media.Focus(); else FocusList(); }

    private void TileClose_Click(object sender, RoutedEventArgs e) => CloseThisTile();
    private void CloseThisTile() => (Window.GetWindow(this) as ExplorerWindow)?.CloseTileOf(this);

    /// <summary>A tile whose file is deleted or renamed goes back to its folder, not to an empty "Select a file" page.
    /// After 300 ms: stepping and refreshing clear the selection for a moment.</summary>
    private void WatchGone()
    {
        if (MediaItem != null || !IsFull(_viewerState)) { _goneTimer?.Stop(); return; }
        if (_goneTimer == null)
        {
            _goneTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _goneTimer.Tick += (_, _) =>
            {
                if (Tab.IsLoading) return;
                _goneTimer.Stop();
                if (IsTile && MediaItem == null && IsFull(_viewerState)) SetViewerState(ViewerState.Closed);
            };
        }
        _goneTimer.Stop(); _goneTimer.Start();
    }

    /// <summary>For --viewer-state.</summary>
    public string TileMediaInfo() => Media.TileInfo();
}
