using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FileHub.Core.Settings;
using FileHub.UI.Common;
using FileHub.UI.Controls;

namespace FileHub.UI.Explorer;

public sealed class TabEntry : ObservableObject
{
    private bool _isActive;
    public ExplorerTab Tab { get; }
    public ExplorerPane Pane { get; }
    public string Title => Tab.Title;
    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }

    public TabEntry(ExplorerTab tab)
    {
        Tab = tab;
        Pane = new ExplorerPane(tab);
        tab.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ExplorerTab.Title)) OnPropertyChanged(nameof(Title)); };
    }
}

public partial class ExplorerWindow : Window
{
    public ObservableCollection<TabEntry> Tabs { get; } = new();
    private TabEntry? _active;
    private static ExplorerWindow? _lastUsed;

    /// <summary>The Explorer window in front, else the one used last, else the newest (for scripts asking what's selected).</summary>
    public static ExplorerWindow? Front => Application.Current.Windows.OfType<ExplorerWindow>().FirstOrDefault(w => w.IsActive) ?? (_lastUsed?.IsLoaded == true ? _lastUsed : null)
                                         ?? Application.Current.Windows.OfType<ExplorerWindow>().LastOrDefault(w => w.IsLoaded);
    public ExplorerPane? ActivePane => _active?.Pane;
    /// <summary>The media pane's Split width for this window's panes (dragging a divider sets it and the setting).</summary>
    public double MediaWidth { get; set; } = AppSettings.Current.Explorer.MediaPaneWidth;
    private Platform.ShellWindow? _shellWindow;
    /// <summary>This window's video host and its one mpv (made the first time a video shows here; MediaPane moves it between panes).</summary>
    public VideoHost? Video { get; set; }
    /// <summary>A pane went to another folder: Windows' window list follows the active one.</summary>
    public void PaneNavigated(ExplorerPane pane) { if (pane == ActivePane) _shellWindow?.Located(); }
    private readonly Stack<string> _closed = new();   // Ctrl+Shift+T

    public ExplorerWindow(string? path = null, bool restoreTabs = false, TabEntry? adopt = null)
    {
        InitializeComponent();
        DataContext = this;
        // every tab's pane, however it arrives (opened, adopted, dropped in from another window) or leaves
        Tabs.CollectionChanged += (_, e) =>
        {
            foreach (TabEntry t in e.OldItems ?? Array.Empty<TabEntry>()) { t.Pane.ViewerStateChanged -= OnViewerState; t.Pane.MediaItemChanged -= OnMediaItem; }
            foreach (TabEntry t in e.NewItems ?? Array.Empty<TabEntry>()) { t.Pane.ViewerStateChanged += OnViewerState; t.Pane.MediaItemChanged += OnMediaItem; }
        };
        ThemeManager.ApplyToWindow(this);
        CaptionPrefix.Text = App.TitlePrefix;
        Activated += (_, _) => _lastUsed = this;
        Platform.ShellDrag.ShowImagesOver(this);
        // on Windows' list of open Explorer windows, so other programs' "Explorer sort order" follows this one
        SourceInitialized += (_, _) => _shellWindow = Platform.ShellWindow.Register(this);
        Closed += (_, _) => { _shellWindow?.Revoke(); Video?.Dispose(); Video = null; };
        // a maximized window hangs its frame off the screen's edges: keep the content inside. Hooked up before
        // RestorePlace, so a window that opens maximized gets it too (it used to lose its bottom edge and status bar)
        void FitMaximized()
        {
            var t = SystemParameters.WindowResizeBorderThickness;
            Root.Margin = WindowState == WindowState.Maximized ? new Thickness(t.Left + 4, t.Top + 4, t.Right + 4, t.Bottom + 4) : default;
        }
        StateChanged += (_, _) => FitMaximized();
        RestorePlace(AppSettings.Current.Explorer.LastWindow);
        FitMaximized();
        var ex = AppSettings.Current.Explorer;
        var last = restoreTabs && path == null && ex.RestoreTabs
            ? ex.LastTabs.Where(p => p.StartsWith("::") || ExplorerTab.FolderExists(p)).ToList() : new List<string>();
        if (adopt != null) { Tabs.Add(adopt); Activate(adopt); }
        else if (last.Count == 0) OpenTab(path);
        else
        {
            foreach (var p in last) OpenTab(p, activate: false);
            Activate(Tabs[Math.Clamp(ex.LastActiveTab, 0, Tabs.Count - 1)]);
        }
        // mpv quits first, off this thread: destroying the video host while mpv hangs would hang this window as long as mpv does
        Closing += (_, e) =>
        {
            if (Video is not { Player.Alive: true } v || App.Exiting) return;   // ExitApp kills every mpv first
            e.Cancel = true;
            if (v.Closing) return;
            v.Closing = true;
            Task.Run(v.Player.Shutdown).ContinueWith(_ => Dispatcher.BeginInvoke(Close), TaskScheduler.Default);
        };
        Closing += (_, e) =>
        {
            if (e.Cancel) return;
            EndFull();   // before the bounds are saved
            foreach (var t in Tabs) { t.Pane.PersistColumns(); t.Tab.CancelLoads(); }
            if (Tabs.Count > 0)   // a window whose last tab was dragged into another one leaves the saved tabs alone
            {
                ex.LastTabs = Tabs.Select(t => t.Tab.Path).ToList();
                ex.LastActiveTab = _active == null ? 0 : Tabs.IndexOf(_active);
                ex.LastTabsOpenAtExit = App.Exiting;
            }
            if (!App.TestMode)   // test windows sit off-screen
            {
                var b = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
                if (!b.IsEmpty && b.Width > 0) ex.LastWindow = new SavedWindow { Left = b.Left, Top = b.Top, Width = b.Width, Height = b.Height,
                                                                                Maximized = WindowState == WindowState.Maximized || (WindowState == WindowState.Minimized && ex.LastWindow?.Maximized == true) };
            }
            AppSettings.Current.Save();
        };
    }

    /// <summary>Opens where the last window closed, at its size; each window already open moves this one 30 px down and right.</summary>
    private void RestorePlace(SavedWindow? w)
    {
        if (w == null || w.Width < MinWidth || w.Height < MinHeight) return;
        Width = w.Width; Height = w.Height;
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        int open = Application.Current.Windows.OfType<ExplorerWindow>().Count(x => x != this && x.IsLoaded);
        var r = new Rect(w.Left + 30 * open, w.Top + 30 * open, w.Width, w.Height);
        if (!screen.Contains(r.TopLeft) || r.Right > screen.Right || r.Bottom > screen.Bottom) r.Location = new Point(w.Left, w.Top);
        if (screen.IntersectsWith(r))   // the monitor it was on may be gone: then centred on this one, at the saved size
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = r.Left; Top = r.Top;
        }
        if (w.Maximized && !App.TestMode) WindowState = WindowState.Maximized;   // a maximized test window would land on a real screen
    }

    public TabEntry OpenTab(string? path = null, bool activate = true)
    {
        var entry = new TabEntry(new ExplorerTab(path));
        Tabs.Add(entry);
        if (activate) Activate(entry);
        return entry;
    }

    public void NavigateActive(string path)
    {
        if (_active == null) OpenTab(path); else { _active.Tab.Navigate(path); }
        if (!App.TestMode) { Activate(); Focus(); }
    }

    // dual pane: _left/_right are the tabs shown in each pane; _active is the one that has focus
    private bool _dual, _rightFocused;
    private TabEntry? _left, _right;

    private void Activate(TabEntry entry)
    {
        if (entry.Pane != _fullPane) EndFull();
        if (_active != null) { _active.IsActive = false; _active.Pane.PersistColumns(); }
        if (!_dual) _left = entry;
        else if (_rightFocused) { if (entry == _left) _left = _right; _right = entry; }   // a tab shown in the other pane swaps over
        else { if (entry == _right) _right = _left; _left = entry; }
        ShowPanes();
        SetActive(entry);
        Dispatcher.BeginInvoke(() => entry.Pane.FocusList(), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void SetActive(TabEntry entry)
    {
        if (_active != null && _active != entry) _active.IsActive = false;
        _active = entry;
        entry.IsActive = true;
        Title = entry.Tab.WindowTitle;
        _shellWindow?.Located();
    }

    private void ShowPanes()
    {
        var right = _dual ? _right?.Pane : null;
        // a pane can only have one parent: detach whatever moves before attaching it on the other side
        if (Host.Content != _left?.Pane) Host.Content = null;
        if (Host2.Content != right) Host2.Content = null;
        Host.Content = _left?.Pane;
        Host2.Content = right;
    }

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

    private void ToggleDual() => SetDual(!_dual);

    private void SetDual(bool on)
    {
        if (_active == null || on == _dual) return;
        EndFull();   // the window snapshot holds the dual-pane columns
        _dual = on;
        if (_dual)
        {
            if (Tabs.Count < 2) OpenTab(_active.Tab.Path, activate: false);
            int i = Tabs.IndexOf(_active);
            _left = _active; _right = Tabs[(i + 1) % Tabs.Count]; _rightFocused = false;
        }
        else { _left = _active; _right = null; _rightFocused = false; }
        SplitCol.Width = _dual ? GridLength.Auto : new GridLength(0);
        RightCol.Width = _dual ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Split.Visibility = _dual ? Visibility.Visible : Visibility.Collapsed;
        DualToggle.IsChecked = _dual;
        ShowPanes();
    }

    // Checked/Unchecked, not Click: the button can also be switched by keyboard or accessibility tools
    private void DualToggle_Changed(object sender, RoutedEventArgs e) => SetDual(DualToggle.IsChecked == true);

    private void Host_PreviewMouseDown(object sender, MouseButtonEventArgs e) => PaneFocused(sender == Host2);
    private void Host_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => PaneFocused(sender == Host2);

    /// <summary>Clicking or tabbing into a pane makes its tab the active one (tab strip highlight, title, shortcuts).</summary>
    private void PaneFocused(bool right)
    {
        if (!_dual) return;
        _rightFocused = right;
        if ((right ? _right : _left) is { } t && t != _active) SetActive(t);
    }

    /// <summary>Closes a tab, or with moving: hands it over to another window (its folder and history go with it).</summary>
    private void CloseTab(TabEntry entry, bool moving = false)
    {
        int idx = Tabs.IndexOf(entry);
        if (idx < 0) return;
        if (entry.Pane == _fullPane) EndFull();   // a moved tab never lands elsewhere with half its layout hidden
        entry.Pane.PersistColumns();
        if (!moving) { entry.Tab.CancelLoads(); _closed.Push(entry.Tab.Path); }
        Tabs.Remove(entry);
        if (moving)   // a pane can only have one parent
        {
            entry.IsActive = false;
            if (Host.Content == entry.Pane) Host.Content = null;
            if (Host2.Content == entry.Pane) Host2.Content = null;
        }
        if (Tabs.Count == 0) { Close(); return; }
        if (_dual && Tabs.Count < 2) SetDual(false);
        if (_dual && (entry == _left || entry == _right))
        {
            var other = entry == _left ? _right : _left;
            var next = Tabs.Where(t => t != other).ElementAtOrDefault(Math.Min(idx, Tabs.Count - 2)) ?? Tabs.First(t => t != other);
            if (entry == _active) { Activate(next); return; }   // goes into the focused pane, the one that lost its tab
            if (entry == _left) _left = next; else _right = next;
            ShowPanes();
            return;
        }
        if (entry == _active) Activate(Tabs[Math.Min(idx, Tabs.Count - 1)]);
    }

    private void Tab_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement f && f.Tag is TabEntry t) { Activate(t); _dragTab = t; _dragFrom = e.GetPosition(TabStrip); _grab = e.GetPosition(f); }
    }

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
            || files.All(f => string.Equals(System.IO.Path.GetDirectoryName(f), target, StringComparison.OrdinalIgnoreCase)))   // already there
            return DragDropEffects.None;
        return Core.Shell.FileOperations.DropEffect(files, target, e.KeyStates);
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

    private void Tab_MiddleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && sender is FrameworkElement f && f.Tag is TabEntry t) { CloseTab(t); e.Handled = true; }
    }

    private void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement f && f.Tag is TabEntry t) CloseTab(t);
        e.Handled = true;
    }

    private void NewTab_Click(object sender, RoutedEventArgs e) => OpenTab(_active?.Tab.Path);

    /// <summary>The owner's sort hotkeys (Sort options): "sort:&lt;key&gt;" or "sortdir:asc/desc", or null.</summary>
    private static string? SortHotkeyCommand(Key key)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return null;
        // in a text box, Ctrl+Alt is AltGr (typing characters) and plain keys are typing
        var mods = Keyboard.Modifiers;
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase && (mods == ModifierKeys.None || mods.HasFlag(ModifierKeys.Control | ModifierKeys.Alt) || mods == ModifierKeys.Shift)) return null;
        string g = ListEditorWindow.FormatGesture(mods, key);
        foreach (var (k, v) in AppSettings.Current.Explorer.SortHotkeys)
            if (string.Equals(v, g, StringComparison.OrdinalIgnoreCase))
                return k == "Ascending" ? "sortdir:asc" : k == "Descending" ? "sortdir:desc" : "sort:" + k;
        return null;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control), shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;   // with Alt held WPF reports Key.System
        var pane = _active?.Pane;
        // Hub → Shortcuts bindings; in a text box plain, Shift and AltGr keys are typing, and Ctrl+Z there undoes the typing
        bool inText = Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase;
        var mods = Keyboard.Modifiers;
        bool typing = inText && ((mods is ModifierKeys.None or ModifierKeys.Shift) && key is not (>= Key.F1 and <= Key.F24 or Key.BrowserBack or Key.BrowserForward) || mods.HasFlag(ModifierKeys.Control | ModifierKeys.Alt));   // Ctrl+Alt is AltGr
        string? bound = typing ? null
            : Shortcuts.Match(ListEditorWindow.FormatGesture(mods, key), "reopentab", "newtab", "closetab", "nexttab", "prevtab", "undo", "dual", "newfolder",
                "newwindow", "address", "search", "preview", "copypath", "refresh", "back", "forward", "up",
                "tab1", "tab2", "tab3", "tab4", "tab5", "tab6", "tab7", "tab8", "tab9", "view1", "view2", "view3", "view4", "view5", "view6",
                "address2", "search2", "undo2", "back2", "forward2", "help", "collapsegroups", "expandgroups");
        if (bound == "undo" && inText && mods == ModifierKeys.Control) bound = null;
        bool viewerFull = pane?.ViewerState is ViewerState.Full or ViewerState.Fullscreen;
        if (viewerFull && bound is "back" or "back2") bound = "viewerleave";   // Alt+Left leaves Full window instead of going back a folder
        string g = ListEditorWindow.FormatGesture(mods, key is >= Key.NumPad0 and <= Key.NumPad9 ? Key.D0 + (key - Key.NumPad0) : key);   // numpad digits act as top-row ones
        if (pane != null && !inText && (bound == "viewerleave" ? RunMediaShortcut(bound, pane) : bound == null && MediaKey(pane, g, pane.Media.IsKeyboardFocusWithin, pane.FileList.IsKeyboardFocusWithin)))
        { e.Handled = true; base.OnPreviewKeyDown(e); return; }
        if (pane != null && SortHotkeyCommand(key) is { } sortCmd) { pane.Execute(sortCmd); e.Handled = true; }
        else if (bound != null) { RunShortcut(bound, pane); e.Handled = true; }
        base.OnPreviewKeyDown(e);
    }

    // video ids first: with a video shown ← → seek, with a picture they step (each returns false when it doesn't apply)
    private static readonly string[] MediaIds =
    {
        "viewerplay", "viewerplay2", "viewerseekfwd", "viewerseekback", "viewerjumpfwd", "viewerjumpback", "viewernextfile", "viewerprevfile",
        "viewervolup", "viewervoldown", "viewerframe", "viewerframeback", "viewerfaster", "viewerslower", "viewermute", "viewersubs", "viewernextsub",
        "viewernextaudio", "viewershot",
        "viewerfull", "viewerfullscreen", "viewerframeless", "viewerleave", "viewernext", "viewerprev", "viewerfit", "viewer100", "viewerrotate", "viewerrotateleft", "viewerinfo", "viewercopy", "viewerhud",
        "viewerzoomin", "viewerzoomin2", "viewerzoomout", "viewerzoomout2", "viewerfliph", "viewerflipv",
    };

    /// <summary>A key for the media viewer: in Full window and fullscreen always, in Split only while the viewer has the
    /// keys, except play/pause (Space), which also works from the list unless the user is typing a name to jump to it.
    /// True when it was used.</summary>
    public static bool MediaKey(ExplorerPane pane, string gesture, bool viewerFocused, bool listFocused)
    {
        if (pane.ViewerState is ViewerState.Full or ViewerState.Fullscreen || viewerFocused)
        {
            foreach (var id in MediaIds)
                if (Shortcuts.Is(id, gesture) && RunMediaShortcut(id, pane)) return true;
            return false;
        }
        return pane.ViewerState == ViewerState.Split && listFocused && !pane.FileList.TypingAhead && (pane.Media.IsVideoShown || pane.Media.IsAudioShown)
               && gesture == "Space" && Shortcuts.Is("viewerplay", gesture) && pane.Media.VideoCommand("toggle");
    }

    /// <summary>A "Media viewer" key; false when it does nothing here (Esc in Split keeps its usual meaning).</summary>
    public static bool RunMediaShortcut(string id, ExplorerPane pane)
    {
        var m = pane.Media;
        if (id is "viewernextfile" or "viewerprevfile")
        {
            if (!m.IsVideoShown && !m.IsAudioShown) return false;
            m.MarkAudioStep();   // a playing audio file: the next one plays too
            return pane.StepMedia(id == "viewernextfile" ? 1 : -1, inSplit: true);
        }
        // a video key with no video or audio file keeps its usual meaning (the audio player takes the ones it has)
        bool V(string cmd, double arg = 0) => (m.IsVideoShown || m.IsAudioShown) && m.VideoCommand(cmd, arg);
        switch (id)
        {
            case "viewerplay" or "viewerplay2": return V("toggle");
            case "viewerseekfwd": return V("seekby", 5);
            case "viewerseekback": return V("seekby", -5);
            case "viewerjumpfwd": return V("seekby", 10);
            case "viewerjumpback": return V("seekby", -10);
            case "viewervolup": return V("volumeby", 5);
            case "viewervoldown": return V("volumeby", -5);
            case "viewerframe": return V("frame");
            case "viewerframeback": return V("frameback");
            case "viewerfaster": return V("speedby", 1.1);
            case "viewerslower": return V("speedby", 1 / 1.1);
            case "viewermute": return V("mute");
            case "viewersubs": return V("subs");
            case "viewernextsub": return V("nextsub");
            case "viewernextaudio": return V("nextaudio");
            case "viewershot": return V("screenshot");
            // F: Split → Full window; in Full window and fullscreen it toggles fullscreen, like F11 (owner, 2026-12-21)
            case "viewerfull": if (pane.ViewerState is ViewerState.Full or ViewerState.Fullscreen) { pane.ToggleFullscreen(); return true; } if (pane.ViewerState != ViewerState.Split) return false; pane.SetViewerState(ViewerState.Full); return true;
            case "viewerfullscreen": pane.ToggleFullscreen(); return true;
            case "viewerframeless":
                if (pane.ViewerState is not (ViewerState.Full or ViewerState.Fullscreen)) return false;
                AppSettings.Current.Viewer.Frameless = !AppSettings.Current.Viewer.Frameless; AppSettings.Current.Save();
                (GetWindow(pane) as ExplorerWindow)?.ApplyFrameless();
                pane.Media.ApplyChrome();
                return true;
            case "viewerleave": return pane.LeaveViewer();
            case "viewernext": pane.StepMedia(1); return pane.ViewerState is ViewerState.Full or ViewerState.Fullscreen;
            case "viewerprev": pane.StepMedia(-1); return pane.ViewerState is ViewerState.Full or ViewerState.Fullscreen;
            // pictures only: with none shown the key keeps its usual meaning (Ctrl+C copies the file)
            case "viewerfit": return pane.Media.PictureCommand("fit");
            case "viewer100": return pane.Media.PictureCommand("actual");
            case "viewerrotate": return pane.Media.PictureCommand("rotate");
            case "viewerrotateleft": return pane.Media.PictureCommand("rotateleft");
            case "viewerzoomin" or "viewerzoomin2": return pane.Media.PictureCommand("zoomin");
            case "viewerzoomout" or "viewerzoomout2": return pane.Media.PictureCommand("zoomout");
            case "viewerfliph": return pane.Media.PictureCommand("fliph");
            case "viewerflipv": return pane.Media.PictureCommand("flipv");
            case "viewerinfo": return pane.Media.PictureCommand("info");
            case "viewercopy": return pane.Media.PictureCommand("copy");
            case "viewerhud": return pane.Media.ToggleHud();
        }
        return false;
    }

    /// <summary>Test mode (--window-command): a window shortcut id (newtab, closetab, nexttab, dual…), or tearoff, focusleft, focusright.</summary>
    public void TestCommand(string id)
    {
        switch (id)
        {
            case "tearoff": if (_active != null) TearOff(_active); break;
            case "focusleft" or "focusright": PaneFocused(id == "focusright"); break;
            default: RunShortcut(id, ActivePane); break;
        }
    }

    private void RunShortcut(string id, ExplorerPane? pane)
    {
        switch (id)
        {
            case "reopentab": if (_closed.Count > 0) OpenTab(_closed.Pop()); break;
            case "newtab": OpenTab(_active?.Tab.Path); break;
            case "closetab": if (_active != null) CloseTab(_active); break;
            case "nexttab": case "prevtab":
                if (Tabs.Count > 1 && _active != null)
                {
                    int i = Tabs.IndexOf(_active);
                    Activate(Tabs[(i + (id == "prevtab" ? Tabs.Count - 1 : 1)) % Tabs.Count]);
                }
                break;
            case "dual": ToggleDual(); break;
            case ['t', 'a', 'b', var d] when char.IsDigit(d): if (d - '1' < Tabs.Count) Activate(Tabs[d - '1']); break;
            case ['v', 'i', 'e', 'w', var v] when char.IsDigit(v): pane?.Execute("view:" + ContextMenuBuilder.ViewModes[v - '1'].Mode); break;
            case "address2": pane?.BeginAddressEdit(); break;
            case "search2": pane?.FocusSearch(); break;
            case "undo2": pane?.Execute("undo"); break;
            case "back2": pane?.Execute("back"); break;
            case "forward2": pane?.Execute("forward"); break;
            case "help": App.ShowHub(null, "help"); break;
            case "newwindow": App.ShowExplorer(_active?.Tab.Path, newWindow: true); break;
            case "address": pane?.BeginAddressEdit(); break;
            case "search": pane?.FocusSearch(); break;
            case "preview": pane?.TogglePreview(); break;
            default: pane?.Execute(id); break;   // undo, newfolder, copypath, refresh, back, forward, up, collapse/expand groups
        }
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1) { _active?.Pane.Execute("back"); e.Handled = true; }
        else if (e.ChangedButton == MouseButton.XButton2) { _active?.Pane.Execute("forward"); e.Handled = true; }
        base.OnPreviewMouseDown(e);
    }
}
