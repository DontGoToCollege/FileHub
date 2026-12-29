using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Platform;
using FileHub.UI.Explorer;

namespace FileHub.UI.Controls;

// The viewer's edge arrows and swipes (EdgeSwipe): what the picture view and the video host ask the pane, and their test hooks.
public partial class MediaPane
{
    /// <summary>There's a file to step to that way (+1 next, -1 previous): only then does that edge's arrow show.</summary>
    internal bool CanStep(int dir) => Neighbor?.Invoke(dir) != null;

    /// <summary>An edge arrow or swipe: previous/next, where the toolbar's and uosc's buttons go.</summary>
    internal void StepFromEdge(int dir) => VideoMessage?.Invoke(new[] { dir > 0 ? "next" : "prev" });

    // ------------------------------------------------------------------ the snap drag (SnapDrag): a press in the picture,
    // the video or the tile's bar, dragged. The press's owner keeps the mouse and forwards it here (screen pixels).

    private readonly SnapDrag _snap = new();
    private ExplorerWindow? _snapWindow;

    /// <summary>A picture or video filling the pane (Full window, fullscreen), not the side pane.</summary>
    internal bool CanSnapDrag => !IsCropping && IsFull(_state) && _current is { } i && (IsPicture(i) || IsVideo(i));
    internal bool SnapArmed => _snap.State != SnapDrag.Phase.Idle;
    internal bool SnapTopCounts => _snap.TopCounts;
    internal bool SnapSideCounts => _snap.SideCounts;
    internal bool SnapDragging => _snap.State is SnapDrag.Phase.Dragging or SnapDrag.Phase.Cancelled;

    internal void SnapDown(Point screen)
    {
        SnapLost();
        if ((CanSnapDrag || _tile && _state == ViewerState.Closed) && (_snapWindow = Window.GetWindow(this) as ExplorerWindow) != null)   // or a folder tile, by its toolbar
        {
            var (top, tile) = _snapWindow.SnapZonesOnScreen(this);
            _snap.Arm(screen, top, tile);
        }
    }

    /// <summary>True when the move belongs to the drag: the press's own handling leaves it alone.</summary>
    internal bool SnapMove(Point screen)
    {
        if (!SnapArmed || _snapWindow is not { } w) return false;
        if (!_snap.Move(screen, VisualTreeHelper.GetDpi(this).DpiScaleX)) return false;
        if (_snap.State == SnapDrag.Phase.Dragging) w.SnapDragOver(this, screen);
        return true;
    }

    /// <summary>True when the press had become a drag: it drops (unless cancelled) and is no click.</summary>
    internal bool SnapUp(Point screen)
    {
        bool drop = _snap.State == SnapDrag.Phase.Dragging;
        if (!_snap.Up()) return false;
        if (drop) _snapWindow?.SnapDragDrop(this, screen);
        return true;
    }

    /// <summary>The drag is off (Esc, right click, another file, the layout changed): nothing will happen at the release.</summary>
    internal void SnapCancel()
    {
        bool dragging = _snap.State == SnapDrag.Phase.Dragging;
        _snap.Cancel();
        if (dragging) _snapWindow?.SnapDragEnd(this);
    }

    /// <summary>The mouse capture went: no release is coming.</summary>
    internal void SnapLost() { SnapCancel(); _snap.Reset(); }

    /// <summary>A tile's bar drags the tile: the viewer's header row (its empty part: buttons keep their own presses), also
    /// with a zoomed picture, and a folder tile's toolbar, from where <paramref name="empty"/> says.</summary>
    internal void WireBarDrag(FrameworkElement bar, Func<object, bool>? empty = null)
    {
        Point At(MouseEventArgs e) => bar.PointToScreen(e.GetPosition(bar));
        bool noMenu = false;
        bar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 1 || empty?.Invoke(e.OriginalSource) == false) return;
            SnapDown(At(e));
            if (SnapArmed) { bar.CaptureMouse(); e.Handled = true; }
        };
        bar.MouseMove += (_, e) => { if (SnapArmed) SnapMove(At(e)); };
        bar.MouseLeftButtonUp += (_, e) => { if (!SnapArmed) return; SnapUp(At(e)); bar.ReleaseMouseCapture(); e.Handled = true; };
        bar.LostMouseCapture += (_, _) => SnapLost();
        bar.PreviewMouseRightButtonDown += (_, e) => { noMenu = SnapDragging; if (noMenu) { SnapCancel(); e.Handled = true; } };
        bar.PreviewMouseRightButtonUp += (_, e) => { if (noMenu) e.Handled = true; noMenu = false; };
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    /// <summary>For --viewer-state: the shown stage's arrows and swipe.</summary>
    private object? EdgeInfo() => IsVideoShown && _host is { IsVisible: true } h ? h.EdgeInfo() : _view is { IsVisible: true } v ? v.EdgeInfo() : null;

    /// <summary>--viewer pointer move|down|altdown|dbl|up|leave|rdown|rup|capture fx fy, and --viewer drag|holddrag|bardrag
    /// fx0 fy0 fx1 fy1 ms (fractions of the stage, past its edges too): the mouse over the video (posted to its window, as
    /// real input arrives) or the picture (its handlers), without the real mouse. holddrag keeps the button down; bardrag
    /// drags the tile's bar (its logic, not its WPF events; a folder tile: fractions of the whole pane).</summary>
    public void TestPointer(string cmd, string[] a)
    {
        double F(int i) => double.Parse(a[i], CultureInfo.InvariantCulture);
        void At(string act, double fx, double fy)
        {
            _tipPointer = act == "leave" ? null : new Point(fx, fy);
            if (act == "ncdbl")   // a double-click on the frameless window's caption strip: posted only where it's the viewer's
            {
                var s = StageHost.PointToScreen(new Point(fx * StageHost.ActualWidth, fy * StageHost.ActualHeight));
                bool ours = CloseAtScreen(s, act: false);
                Log.Info($"Test caption double-click {fx},{fy}: {(ours ? "the viewer's" : "Windows'")}");
                if (ours && Window.GetWindow(this) is { } w) PostMessageW(new System.Windows.Interop.WindowInteropHelper(w).Handle, 0x00A3 /* WM_NCLBUTTONDBLCLK */, 2 /* HTCAPTION */, (IntPtr)(((int)s.Y << 16) | ((int)s.X & 0xFFFF)));
            }
            else if (IsAudioShown) { if (act == "dbl") CloseAt(new Point(fx * _audio!.ActualWidth, fy * _audio.ActualHeight), _audio.ActualWidth, _audio.ActualHeight); }
            else if (IsPdfShown) _pdf!.TestPointer(act, fx, fy);
            else if (IsVideoShown && _host is { IsVisible: true } h) h.TestPointer(act, fx, fy);
            else _view?.TestPointer(act, fx, fy);
        }
        if (cmd == "pointer") { At(a[0], F(1), F(2)); return; }
        double x0 = F(0), y0 = F(1), x1 = F(2), y1 = F(3); int ms = (int)F(4), steps = Math.Max(2, ms / 15), n = 0;
        if (cmd == "bardrag")
        {
            DependencyObject box = this;   // a folder tile has no stage
            while (box is not ExplorerPane && VisualTreeHelper.GetParent(box) is { } up) box = up;
            var of = StageHost.IsVisible ? StageHost : (FrameworkElement)box;
            Point P(double fx, double fy) => of.PointToScreen(new Point(fx * of.ActualWidth, fy * of.ActualHeight));
            SnapDown(P(x0, y0)); SnapMove(P(x1, y1)); SnapUp(P(x1, y1));
            return;
        }
        At("move", x0, y0); At("down", x0, y0);
        var t = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(Math.Max(1, ms / steps)) };
        t.Tick += (_, _) =>
        {
            double k = (double)++n / steps;
            At("move", x0 + (x1 - x0) * k, y0 + (y1 - y0) * k);
            if (n >= steps) { t.Stop(); if (cmd == "drag") At("up", x1, y1); }
        };
        t.Start();
    }
}
