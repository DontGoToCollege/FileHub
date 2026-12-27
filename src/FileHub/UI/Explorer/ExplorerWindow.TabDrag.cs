using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FileHub.Core.Settings;
using FileHub.UI.Common;
using FileHub.UI.Controls;

namespace FileHub.UI.Explorer;

/// <summary>Dragging tabs (reorder, tear off, join another window) and files dragged onto a tab.</summary>
public partial class ExplorerWindow
{
    // ------------------------------------------------------------------ dragging tabs, like Chrome and Windows 11's Explorer:
    // along the strip the tab follows the mouse and the others make room; 32 px off the strip tears it into a window of
    // its own that keeps the tab under the mouse where it was grabbed; that window over another window's tabs joins
    // them at once, at the place under the mouse, and goes on as a drag along that strip (and can be torn out again).
    // A window's only tab drags the whole window.

    private const double TearDistance = 32;
    private TabEntry? _dragTab;
    private Point _dragFrom, _grab;   // _grab: where the tab was taken hold of, in the tab's own coordinates
    private bool _tabDragging;

    private void Tab_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragTab is not { } t || _tabDragging || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(TabStrip);
        if (Math.Abs(p.X - _dragFrom.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(p.Y - _dragFrom.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        if (Tabs.Count == 1) { _dragTab = null; TearOff(t, _grab); return; }
        _tabDragging = TabStrip.CaptureMouse();   // the strip, not the tab: a moved tab's container can be remade
        if (_tabDragging) FollowMouse(t, p.X);
    }

    private void TabStrip_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_tabDragging || _dragTab is not { } t) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndTabDrag(); return; }
        var p = e.GetPosition(TabStrip);
        double x = e.GetPosition(TabRow).X;
        if (p.Y < -TearDistance || p.Y > TabStrip.ActualHeight + TearDistance || x < -TearDistance || x > TabRow.ActualWidth + TearDistance)
        {
            var grab = _grab;
            EndTabDrag(); TearOff(t, grab); return;
        }
        FollowMouse(t, p.X);
    }

    /// <summary>Puts the dragged tab under the mouse (x in strip coordinates): it moves to the place its middle is over,
    /// then slides (a render offset) so the point it was grabbed at stays under the pointer.</summary>
    private void FollowMouse(TabEntry t, double x)
    {
        int from = Tabs.IndexOf(t);
        if (Container(from) is not { } c) return;
        double w = c.ActualWidth, left = Math.Clamp(x - _grab.X, 0, Math.Max(0, TabStrip.ActualWidth - w));
        // by its left edge against the others laid out without it: left past a tab's middle goes before it, and its right edge
        // past the next one's real middle (that same test) goes after. By its middle, a tab wider than the first never got first.
        int to = InsertIndex(left, t);
        if (to != from)
        {
            Tabs.Move(from, to);
            TabStrip.UpdateLayout();
            if (Container(to) is not { } moved) return;
            c = moved;
        }
        c.RenderTransform = new System.Windows.Media.TranslateTransform(left - System.Windows.Media.VisualTreeHelper.GetOffset(c).X, 0);
        Panel.SetZIndex(c, 1);
    }

    /// <summary>The place among the tabs (leaving <paramref name="skip"/> out, laid out without it) for x, strip coordinates:
    /// the number of tabs whose middle is left of x.</summary>
    private int InsertIndex(double mid, TabEntry? skip)
    {
        int to = 0;
        double acc = 0;
        for (int i = 0; i < Tabs.Count; i++)
        {
            if (Tabs[i] == skip || Container(i) is not { } o) continue;
            if (mid <= acc + o.ActualWidth / 2) break;
            acc += o.ActualWidth; to++;
        }
        return to;
    }

    private void TabStrip_MouseUp(object sender, MouseButtonEventArgs e) { if (_tabDragging) EndTabDrag(); _dragTab = null; }
    private void TabStrip_LostMouseCapture(object sender, MouseEventArgs e) { _tabDragging = false; _dragTab = null; SettleTabs(); }

    private void EndTabDrag()
    {
        _tabDragging = false; _dragTab = null;
        if (TabStrip.IsMouseCaptured) TabStrip.ReleaseMouseCapture();
        SettleTabs();
    }

    /// <summary>The dragged tab slides into its place.</summary>
    private void SettleTabs()
    {
        for (int i = 0; i < Tabs.Count; i++)
            if (Container(i) is { RenderTransform: System.Windows.Media.TranslateTransform tt } c)
            {
                c.ClearValue(Panel.ZIndexProperty);
                tt.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(120)));
            }
    }

    private FrameworkElement? Container(int i) => TabStrip.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement;

    /// <summary>The tab under x (strip coordinates): left of the first is the first, right of the last is the last.</summary>
    private int TabIndexAt(double x)
    {
        if (Tabs.Count == 0) return -1;
        if (x < 0) return 0;
        for (int i = 0; i < Tabs.Count; i++)
            if (Container(i) is { } c && x < c.TranslatePoint(default, TabStrip).X + c.ActualWidth) return i;
        return Tabs.Count - 1;
    }

    private void TearOff(TabEntry t, Point? grab = null)
    {
        if (_tiled) return;   // a tile can't be torn off
        var win = this;
        var at = grab ?? new Point(90, 17);
        if (Tabs.Count > 1)
        {
            var cursor = Platform.Native.CursorScreen();
            var dip = PresentationSource.FromVisual(this)?.CompositionTarget.TransformFromDevice.Transform(cursor) ?? default;
            CloseTab(t, moving: true);
            win = new ExplorerWindow(adopt: t);
            if (WindowState == WindowState.Normal) { win.Width = ActualWidth; win.Height = ActualHeight; }
            win.WindowState = WindowState.Normal;
            win._restoreTo = null;   // it goes under the mouse, not where the last window closed
            win.WindowStartupLocation = WindowStartupLocation.Manual;
            win.Left = dip.X - 8 - at.X; win.Top = dip.Y - 38 - at.Y;   // about right (tab row padding below the 32 px caption); PutTabUnder makes it exact
            App.AddExplorer(win);
            if (!App.TestMode) win.PutTabUnder(at);   // test windows stay off-screen
        }
        if (App.TestMode || grab == null) return;
        win.MoveWithMouse(at);
    }

    /// <summary>Moves this window (physical pixels, so any DPI) so its first tab's point <paramref name="grab"/> is under the mouse.</summary>
    private void PutTabUnder(Point grab)
    {
        if (WindowState != WindowState.Normal) return;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        for (int pass = 0; pass < 2; pass++)   // a second pass when the move put it on a monitor of another DPI (WPF rescales it)
        {
            UpdateLayout();
            if (Container(0) is not { } c || PresentationSource.FromVisual(c) == null || !Platform.Native.GetWindowRect(hwnd, out var r)) return;
            Point cursor = Platform.Native.CursorScreen(), now = c.PointToScreen(grab);
            double dx = cursor.X - now.X, dy = cursor.Y - now.Y;
            if (Math.Abs(dx) < 1 && Math.Abs(dy) < 1) return;
            Platform.Native.MoveWindowTo(hwnd, r.Left + dx, r.Top + dy);
        }
    }

    /// <summary>Windows' own move loop carries this one-tab window with the mouse (snap included); over another window's
    /// tabs it stops and the tab joins them, still in the drag. Let go anywhere else and it stays a window.</summary>
    private void MoveWithMouse(Point grab) => Dispatcher.BeginInvoke(() =>
    {
        if (Mouse.LeftButton != MouseButtonState.Pressed || !IsLoaded) return;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        ExplorerWindow? into = null;
        var watch = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };
        watch.Tick += (_, _) =>
        {
            if (StripUnderMouse() is not { } w) return;
            into = w; watch.Stop();
            SendMessage(hwnd, 0x001F, IntPtr.Zero, IntPtr.Zero);   // WM_CANCELMODE ends the move loop (as Chrome does), the button still down
            ReleaseCapture();
        };
        PutTabUnder(grab);   // the mouse moved on while this window was opening
        watch.Start();
        try { DragMove(); } catch (InvalidOperationException) { }
        watch.Stop();
        if ((into ?? StripUnderMouse()) is { } target) JoinInto(target, grab);
    }, System.Windows.Threading.DispatcherPriority.Input);

    /// <summary>Moves this window's only tab into <paramref name="w"/> at the place under the mouse (this window closes);
    /// with the button still down the drag goes on along w's strip.</summary>
    private void JoinInto(ExplorerWindow w, Point grab)
    {
        if (Tabs.Count != 1) return;
        var t = Tabs[0];
        double x = w.TabStrip.PointFromScreen(Platform.Native.CursorScreen()).X;
        int at = Math.Clamp(w.InsertIndex(x - grab.X, null), 0, w.Tabs.Count);   // by its left edge, as FollowMouse goes on to
        CloseTab(t, moving: true);   // closes this window
        w.Tabs.Insert(at, t);
        w.Activate(t);
        w.Activate();
        if (Mouse.LeftButton != MouseButtonState.Pressed) return;
        w.UpdateLayout();
        w._dragTab = t; w._grab = grab;
        w._tabDragging = w.TabStrip.CaptureMouse();
        if (w._tabDragging) w.FollowMouse(t, w.TabStrip.PointFromScreen(Platform.Native.CursorScreen()).X); else w._dragTab = null;
    }

    /// <summary>The Explorer window (not this one) whose tab row is under the mouse and not covered by another window there.</summary>
    private ExplorerWindow? StripUnderMouse()
    {
        var c = Platform.Native.CursorScreen();
        var self = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        for (IntPtr h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero; h = GetWindow(h, 2))   // GW_HWNDNEXT: front to back
        {
            if (h == self || !IsWindowVisible(h) || !Platform.Native.GetWindowRect(h, out var r) || c.X < r.Left || c.X >= r.Right || c.Y < r.Top || c.Y >= r.Bottom) continue;
            if (DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0) continue;   // DWMWA_CLOAKED: another desktop, a hidden app window
            if (((long)Platform.Native.GetWindowLongPtr(h, Platform.Native.GWL_EXSTYLE) & 0x20) != 0) continue;   // WS_EX_TRANSPARENT: clicks go through it
            var w = Application.Current.Windows.OfType<ExplorerWindow>().FirstOrDefault(x => new System.Windows.Interop.WindowInteropHelper(x).Handle == h);
            if (w == null || !w.IsLoaded || w.WindowState == WindowState.Minimized) return null;   // something else is in front there
            var p = w.TabRow.PointFromScreen(c);
            return p.X >= 0 && p.Y >= 0 && p.X <= w.TabRow.ActualWidth && p.Y <= w.TabRow.ActualHeight ? w : null;
        }
        return null;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);

    // ------------------------------------------------------------------ files dragged onto a tab: hovering switches to it
    // (like Explorer and Chrome), dropping puts them in its folder by the address bar's rules

    private FrameworkElement? _hoverTab;
    private System.Windows.Threading.DispatcherTimer? _hoverTimer;

    private static DragDropEffects TabDropEffect(string target, DragEventArgs e)
    {
        if (target.Length == 0 || target.StartsWith("::")) return DragDropEffects.None;   // This PC, a phone, the network
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return Core.Shell.VirtualDrop.Has(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files || Core.Shell.FileOperations.TargetInsideSource(files, target)
            || Core.Shell.FileOperations.AlreadyThere(files, target))
            return DragDropEffects.None;
        return Core.Shell.FileOperations.DropEffect(files, target, e);
    }

    private void Tab_DragOver(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement bd || bd.Tag is not TabEntry t) return;
        e.Effects = TabDropEffect(t.Tab.Path, e);
        DropHighlight.Show(e.Effects == DragDropEffects.None ? null : bd);
        e.Handled = true;
        if (bd == _hoverTab || t.IsActive) return;
        _hoverTab = bd;
        _hoverTimer ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(600), System.Windows.Threading.DispatcherPriority.Normal, (_, _) =>
        {
            _hoverTimer!.Stop();
            // still over it (DragLeave also fires between a tab's own parts, so the pointer decides)
            if (_hoverTab is { Tag: TabEntry h, IsVisible: true } b && Tabs.Contains(h)
                && b.PointFromScreen(Platform.Native.CursorScreen()) is var p && p.X >= 0 && p.Y >= 0 && p.X < b.ActualWidth && p.Y < b.ActualHeight)
                Activate(h);
            _hoverTab = null;
        }, Dispatcher);
        _hoverTimer.Stop(); _hoverTimer.Start();
    }

    private void Tab_DragLeave(object sender, DragEventArgs e) => DropHighlight.Show(null);

    private void Tab_Drop(object sender, DragEventArgs e)
    {
        DropHighlight.Show(null);
        _hoverTimer?.Stop(); _hoverTab = null;
        if (sender is not FrameworkElement { Tag: TabEntry t }) return;
        // decided again here: WPF hands Drop the source's allowed effects, not what DragOver chose
        var effect = TabDropEffect(t.Tab.Path, e);
        if (effect == DragDropEffects.None) return;
        t.Pane.DropOnTab(e, effect == DragDropEffects.Move);
        e.Effects = effect;
        e.Handled = true;
    }
}
