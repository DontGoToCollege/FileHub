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

    // video ids first: with a video shown ← → seek, with a picture they step (each returns false when it doesn't apply)
    private static readonly string[] MediaIds =
    {
        "viewerplay", "viewerplay2", "viewerseekfwd", "viewerseekback", "viewerjumpfwd", "viewerjumpback", "viewernextfile", "viewerprevfile",
        "viewervolup", "viewervoldown", "viewerframe", "viewerframeback", "viewerfaster", "viewerslower", "viewermute", "viewersubs", "viewernextsub",
        "viewernextaudio", "viewershot",
        "viewerfull", "viewerfullscreen", "viewerframeless", "viewerleave", "viewernext", "viewerprev", "viewerfit", "viewerfitpage", "viewer100", "viewerrotate", "viewerrotateleft", "viewerinfo", "viewercopy", "viewerprint", "viewerhud",
        "viewerzoomin", "viewerzoomin2", "viewerzoomout", "viewerzoomout2", "viewerfliph", "viewerflipv",
    };
}
