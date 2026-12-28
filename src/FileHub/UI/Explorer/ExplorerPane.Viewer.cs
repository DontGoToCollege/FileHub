using FileHub.Platform;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Core.Indexing;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.UI.Common;
using FileHub.UI.Controls;

namespace FileHub.UI.Explorer;

/// <summary>The Explorer pane's media pane: Closed / Split / Full window / fullscreen, and the divider's drag.</summary>
public partial class ExplorerPane
{
    // ------------------------------------------------------------------ media pane: Closed / Split / Full window

    private const double ListHideBelow = 120;   // the file list collapses rather than squeeze narrower than this
    private const double ListMinOnRelease = 200; // a release leaving the list narrower than this (or ListMinShare) goes Full window
    private const double ListMinShare = 0.15;
    private const double PaneMinOnRelease = 200; // a release leaving the pane narrower than this closes it
    private const double FlingSpeed = 1200;      // DIP/s
    private const double FlingMinMove = 24;      // DIP, for a leftward fling
    private const double VelocityWindowMs = 100;
    private const double SettleMs = 180;
    private const long SlowStateChangeMs = 100;

    private ViewerState _viewerState;
    public ViewerState ViewerState => _viewerState;

    private double _listOffset;
    /// <summary>Where leaving Full window goes back to: Closed when it was opened (a double-click) with the preview pane off, so the pane stays off.</summary>
    public ViewerState BeforeFull => _beforeFull;
    /// <summary>(pane, old, new): raised as a change starts, so the window can hide or show its own parts.</summary>
    public event Action<ExplorerPane, ViewerState, ViewerState>? ViewerStateChanged;

    private EventHandler? _settle;

    private static bool IsFull(ViewerState s) => s is ViewerState.Full or ViewerState.Fullscreen;
    private double SplitWidth => (Window.GetWindow(this) as ExplorerWindow)?.MediaWidth ?? AppSettings.Current.Explorer.MediaPaneWidth;
    /// <summary>Room for the list and the media pane together (laid-out widths).</summary>
    private double Avail() => ContentGrid.ActualWidth - NavCol.ActualWidth - NavSplitter.ActualWidth;
    private double PaneWidth => MediaCol.Width.IsAbsolute ? MediaCol.Width.Value : Media.ActualWidth;
    private double ClampSplit(double w) { double a = Avail(); return a > 0 ? Math.Max(0, Math.Min(w, a - ListMinOnRelease)) : w; }

    public void SetViewerState(ViewerState s, bool animate = true)
    {
        CloseQuickPreview(keys: false);
        var old = _viewerState;
        // a tile has no Split, and takes the window's fullscreen
        if (IsTile && s != ViewerState.Closed) s = !IsFull(s) ? ViewerState.Closed : (Window.GetWindow(this) as ExplorerWindow)?.TilesFullscreen == true ? ViewerState.Fullscreen : ViewerState.Full;
        PreviewToggle.IsChecked = s != ViewerState.Closed;
        if (s == old) return;
        _viewerState = s;
        if (IsFull(s) && !IsFull(old)) _beforeFull = old;
        if (!IsFull(s) && !IsTile) AppSettings.Current.Explorer.ShowPreviewPane = s != ViewerState.Closed;   // Full window isn't the user turning the preview pane on
        Media.SetState(s);
        var clock = animate ? System.Diagnostics.Stopwatch.StartNew() : null;   // restores at load aren't timed: they wait on the whole window
        void Finished(bool animated)
        {
            if (clock == null) return;
            if (animated) LogSlow(); else Dispatcher.BeginInvoke(LogSlow, DispatcherPriority.ApplicationIdle);
            void LogSlow()
            {
                long ms = clock.ElapsedMilliseconds;
                if (ms - (animated ? SettleMs : 0) > SlowStateChangeMs) Log.Info($"Slow viewer state change {old}→{s}: {ms} ms");
            }
        }

        if (s != ViewerState.Closed)
        {
            Media.Visibility = Visibility.Visible; Divider.Visibility = IsTile ? Visibility.Collapsed : Visibility.Visible;
            if (old == ViewerState.Closed) UpdateSelectionStatus();
        }
        if (IsFull(s))
        {
            if (IsFull(old)) Finished(false);   // Full ⇄ fullscreen: the window does the rest
            else
            {
                _listOffset = FileList.ListScroll;   // squeezed to nothing, icon views rewrap into one column and lose their place
                EnterFullLayout();
                Media.Focus();
                Settle(PaneWidth, Avail(), animate, a => { FullColumns(); Finished(a); });
            }
        }
        else
        {
            if (IsFull(old)) LeaveFullLayout();
            // back where the list was, once it has its width again (mid-slide it's still narrow); then only as far as the shown file needs
            // revealing takes the keys: a tile that isn't the active one (its file was deleted) leaves them where they are
            bool reveal = IsFull(old) && (!IsTile || _tileActive);
            void Back(bool a) { if (reveal) RevealWhenListShows(); Finished(a); }
            if (s == ViewerState.Split) Settle(PaneWidth, ClampSplit(SplitWidth), animate, Back);
            else
            {
                Divider.Visibility = Visibility.Collapsed;
                Settle(PaneWidth, 0, animate, a => { Media.Visibility = Visibility.Collapsed; Back(a); });
            }
        }
        ViewerStateChanged?.Invoke(this, old, s);
    }

    /// <summary>Esc, Back, Alt+Left: fullscreen → Full window → Split. False when neither (Esc then does what it does in Split).</summary>
    public bool LeaveViewer()
    {
        if (!IsFull(_viewerState)) return false;
        SetViewerState(IsTile ? ViewerState.Closed : _viewerState == ViewerState.Fullscreen ? ViewerState.Full : _beforeFull);
        return true;
    }

    /// <summary>F11: Full window ⇄ fullscreen; from Split or Closed, Full window then fullscreen.</summary>
    public void ToggleFullscreen()
    {
        if (IsTile && IsFull(_viewerState)) { (Window.GetWindow(this) as ExplorerWindow)?.ToggleTilesFullscreen(); return; }
        if (_viewerState == ViewerState.Fullscreen) { SetViewerState(ViewerState.Full); return; }
        if (_viewerState != ViewerState.Full) SetViewerState(ViewerState.Full);
        SetViewerState(ViewerState.Fullscreen);
    }

    /// <summary>Next (+1) / previous (-1) in Full window or fullscreen: selects the next file in the hidden list, in
    /// on-screen order (folders, group headers and closed groups' files skipped); the media pane follows the selection.
    /// False with nowhere to go (the ends with Loop off, one file) or outside Full window (<paramref name="inSplit"/>: in Split too, scrolled into view: a video's buttons and keys).</summary>
    public bool StepMedia(int dir, bool inSplit = false)
    {
        bool split = inSplit && _viewerState == ViewerState.Split;
        if (!IsFull(_viewerState) && !split || MediaNeighbor(dir) is not { } f) return false;
        FileList.SelectItem(f, scroll: split);
        return true;
    }

    /// <summary>A viewer button's command from its key; false with nothing shown.</summary>
    public bool ViewerCommand(string cmd)
    {
        if (MediaItem == null) return false;
        VideoAction(cmd);
        return true;
    }

    /// <summary>uosc's FileHub buttons (<c>script-message filehub &lt;cmd&gt;</c>) and the video menu's window commands.</summary>
    private void VideoAction(string cmd)
    {
        switch (cmd)
        {
            case "back": SetViewerState(_beforeFull); break;
            case "full": SetViewerState(IsFull(_viewerState) ? _beforeFull : ViewerState.Full); break;
            case "fullscreen": ToggleFullscreen(); break;
            case "next" or "prev": StepMedia(cmd == "next" ? 1 : -1, inSplit: true); break;
            case "crop": Media.StartCrop(); break;
            case "showinfolder": if (MediaItem is { } s) ShowInFolder(s.FullPath); break;
            case "snapleft" or "snapright": (Window.GetWindow(this) as ExplorerWindow)?.Snap(this, cmd == "snapleft" ? TileSide.Left : TileSide.Right); break;
            case "openwith" or "properties": if (MediaItem is { } i) ExecuteFor(cmd, new[] { i }); break;
            default: Log.Info($"Viewer: unknown FileHub button '{cmd}'"); break;
        }
    }

    /// <summary>The file after (+1) or before (-1) the selected one in on-screen order (StepMedia, and the viewer's prefetch).</summary>
    private FileItem? MediaNeighbor(int dir)
    {
        var shown = FileList.Inner.Items;   // what the list shows, in order (FileList.Items also holds closed groups' files)
        int i = FileList.SelectedItem is { } cur ? shown.IndexOf(cur) : -1;
        // from a picture or video, the next picture or video: the .srt beside a video isn't something to view
        bool media = FileList.SelectedItem is FileItem c && MediaPane.IsMedia(c);
        bool slides = Media.IsSlideshow;   // pictures only, round and round
        int next = NextFile(shown.Count, i, dir, slides || AppSettings.Current.Viewer.LoopFiles,
            j => shown[j] is FileItem { IsDirectory: false } f && (slides ? MediaPane.IsPicture(f) : !media || MediaPane.IsMedia(f)));
        return next < 0 ? null : (FileItem)shown[next];
    }

    /// <summary>The first of <paramref name="count"/> places after <paramref name="i"/> going <paramref name="dir"/> that
    /// <paramref name="ok"/> takes; with <paramref name="loop"/> past an end it goes on from the other one. Never
    /// <paramref name="i"/> itself; -1: none. (i -1: nothing selected, so there's nothing to go round from.)</summary>
    public static int NextFile(int count, int i, int dir, bool loop, Func<int, bool> ok)
    {
        for (int step = 1; step <= (i < 0 ? count : count - 1); step++)
        {
            int j = i + dir * step;
            if (loop && i >= 0) j = (j % count + count) % count;
            if (j < 0 || j >= count) break;
            if (ok(j)) return j;
        }
        return -1;
    }

    /// <summary>The viewer's Show in folder: back to the list, in the picture's folder (from search results too), with it selected.</summary>
    private void ShowInFolder(string path)
    {
        if (IsFull(_viewerState)) SetViewerState(_beforeFull);
        string? folder = Path.GetDirectoryName(path);
        if (folder != null && (Tab.IsSearch || !string.Equals(folder.TrimEnd('\\'), Tab.Path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
        {
            Tab.Navigate(folder);
            Tab.RequestSelect(path);
        }
        else FileList.SelectPath(path);
    }

    private DependencyPropertyChangedEventHandler? _reveal;
    /// <summary>Back from Full window: once the list shows again (part way through the settle), the last viewed item is
    /// scrolled into view and gets the keys.</summary>
    private void RevealWhenListShows()
    {
        if (_reveal != null) ListBorder.IsVisibleChanged -= _reveal;
        _reveal = (_, _) =>
        {
            if (!ListBorder.IsVisible) return;
            ListBorder.IsVisibleChanged -= _reveal; _reveal = null;
            Dispatcher.BeginInvoke(() =>   // after the list's first layout
            {
                FileList.ListScroll = _listOffset;
                Dispatcher.BeginInvoke(FileList.RevealSelected, DispatcherPriority.Loaded);   // after that scroll is laid out: a no-op when the file shows
            }, DispatcherPriority.Loaded);
        };
        ListBorder.IsVisibleChanged += _reveal;
        if (ListBorder.IsVisible) _reveal(ListBorder, default);
    }

    /// <summary>What shows around the list and the media pane, worked out from the pane's state (nothing is remembered to
    /// put back). The media pane itself never moves in the visual tree.</summary>
    private void ApplyChrome()
    {
        bool full = IsFull(_viewerState), bare = full || IsTile;   // a tile showing its folder keeps the toolbar only
        ToolbarRow.Visibility = full ? Visibility.Collapsed : Visibility.Visible;
        CommandBar.Visibility = NavTree.Visibility = NavSplitter.Visibility = StatusBar.Visibility = bare ? Visibility.Collapsed : Visibility.Visible;
        LimitNav(ActualWidth);
        ContentGrid.Margin = bare ? default : new Thickness(8, 0, 8, 0);   // Full window is edge to edge (owner, 2026-12-21)
    }

    private void EnterFullLayout()
    {
        ApplyChrome();
        ContentGrid.UpdateLayout();
    }

    private void LeaveFullLayout()
    {
        double w = PaneWidth;
        ListCol.Width = new GridLength(1, GridUnitType.Star);
        MediaCol.Width = new GridLength(w);
        ApplyChrome();
        ContentGrid.UpdateLayout();
        SetPaneWidth(Math.Min(w, Math.Max(0, Avail())));
    }

    /// <summary>The settled Full window layout: the pane takes the whole content area and follows window resizes.</summary>
    private void FullColumns()
    {
        ListCol.Width = new GridLength(0);
        MediaCol.Width = new GridLength(1, GridUnitType.Star);
        ListBorder.Visibility = Visibility.Collapsed;
    }

    private void SetPaneWidth(double w)
    {
        w = Math.Max(0, w);
        MediaCol.Width = new GridLength(w);
        // the list hides rather than lays out a few pixels wide
        if (ContentGrid.ActualWidth > 0) ListBorder.Visibility = Avail() - w < ListHideBelow ? Visibility.Collapsed : Visibility.Visible;
    }

    private void StopSettle()
    {
        if (_settle != null) { CompositionTarget.Rendering -= _settle; _settle = null; }
    }

    /// <summary>Moves the pane's width to <paramref name="to"/>: 180 ms cubic ease-out, instant when Windows' animations are off.</summary>
    private void Settle(double from, double to, bool animate, Action<bool> done)
    {
        StopSettle();
        if (!animate || !IsLoaded || !SystemParameters.ClientAreaAnimation || Math.Abs(to - from) < 1) { SetPaneWidth(to); done(false); return; }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        EventHandler h = null!;
        h = (_, _) =>
        {
            double t = Math.Min(1, clock.Elapsed.TotalMilliseconds / SettleMs);
            SetPaneWidth(from + (to - from) * (1 - Math.Pow(1 - t, 3)));
            if (t < 1) return;
            CompositionTarget.Rendering -= h; _settle = null;
            done(true);
        };
        _settle = h;
        CompositionTarget.Rendering += h;
    }

    private void RememberSplitWidth(double w)
    {
        if (Window.GetWindow(this) is ExplorerWindow win) win.MediaWidth = w;
        AppSettings.Current.Explorer.MediaPaneWidth = w;
    }

    // ---- the divider: drag, fling, double-click

    private bool _dragging, _dragMoved;
    private double _dragStartX, _dragStartWidth;

    private static double NowMs() => System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    private void Divider_MouseEnter(object sender, MouseEventArgs e) => FadeGrip(1);
    private void Divider_MouseLeave(object sender, MouseEventArgs e) { if (!_dragging) FadeGrip(0); }

    private void FadeGrip(double to)
    {
        if (!SystemParameters.ClientAreaAnimation) { Grip.BeginAnimation(OpacityProperty, null); Grip.Opacity = to; }
        else Grip.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(to, TimeSpan.FromMilliseconds(120)));
    }

    private void Divider_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (e.ClickCount == 2) { SetViewerState(ViewerState.Full); return; }
        _dragStartX = e.GetPosition(ContentGrid).X;
        _dragStartWidth = PaneWidth;
        _dragMoved = false;
        _dragSamples.Clear();
        _dragging = Divider.CaptureMouse();
    }

    private void Divider_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        double x = e.GetPosition(ContentGrid).X;
        if (!_dragMoved)
        {
            if (Math.Abs(x - _dragStartX) < 1) return;
            _dragMoved = true;
            StopSettle();
            if (IsFull(_viewerState)) ListCol.Width = new GridLength(1, GridUnitType.Star);   // Full window's list column opens up for the drag
        }
        SetPaneWidth(Math.Clamp(_dragStartWidth + _dragStartX - x, 0, Math.Max(0, Avail())));
        double now = NowMs();
        _dragSamples.Add((now, x));
        _dragSamples.RemoveAll(p => now - p.T > VelocityWindowMs);
    }

    private void Divider_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => EndDrag(e.GetPosition(ContentGrid).X);
    private void Divider_LostMouseCapture(object sender, MouseEventArgs e) => EndDrag(e.GetPosition(ContentGrid).X);

    private void EndDrag(double x)
    {
        if (!_dragging) return;
        _dragging = false;
        Divider.ReleaseMouseCapture();
        if (!Divider.IsMouseOver) FadeGrip(0);
        if (!_dragMoved) return;

        double now = NowMs();
        _dragSamples.Add((now, x));
        _dragSamples.RemoveAll(p => now - p.T > VelocityWindowMs);
        var (t0, x0) = _dragSamples[0];
        double v = now - t0 > 0 ? (x - x0) * 1000 / (now - t0) : 0;
        double w = PaneWidth, avail = Avail(), list = avail - w;

        ViewerState target;
        if (v < -FlingSpeed && _dragStartX - x >= FlingMinMove) target = ViewerState.Full;
        else if (v > FlingSpeed) target = IsFull(_viewerState) ? ViewerState.Split : ViewerState.Closed;   // Split at the remembered width
        else if (list < ListMinOnRelease || list < avail * ListMinShare) target = ViewerState.Full;
        else if (w < PaneMinOnRelease) target = ViewerState.Closed;
        else { target = ViewerState.Split; RememberSplitWidth(w); }

        if (target == ViewerState.Split && _viewerState == ViewerState.Split) return;   // already there
        if (target == ViewerState.Full && IsFull(_viewerState)) { Settle(w, avail, true, _ => FullColumns()); return; }
        SetViewerState(target);
    }
}
