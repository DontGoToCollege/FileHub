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
    public static ExplorerWindow? Front => Application.Current.Windows.OfType<ExplorerWindow>().FirstOrDefault(w => w.IsActive && !w.IsSpare) ?? (_lastUsed?.IsLoaded == true ? _lastUsed : null)
                                         ?? Application.Current.Windows.OfType<ExplorerWindow>().LastOrDefault(w => w.IsLoaded && !w.IsSpare);
    public ExplorerPane? ActivePane => _active?.Pane;
    /// <summary>The media pane's Split width for this window's panes (dragging a divider sets it and the setting).</summary>
    public double MediaWidth { get; set; } = AppSettings.Current.Explorer.MediaPaneWidth;
    private Platform.ShellWindow? _shellWindow;
    /// <summary>A pane went to another folder: Windows' window list follows the active one.</summary>
    public void PaneNavigated(ExplorerPane pane) { if (pane == ActivePane) _shellWindow?.Located(); }
    private readonly Stack<string> _closed = new();   // Ctrl+Shift+T

    /// <summary>Built ahead and hidden (App.SpareWindow.cs): not an open window for anything until <see cref="Use"/>.</summary>
    public bool IsSpare { get; private set; }
    private bool _gone;

    /// <summary>The spare becomes a window on <paramref name="path"/>; the caller shows it.</summary>
    public ExplorerTab Use(string? path)
    {
        IsSpare = false;
        RestorePlace(AppSettings.Current.Explorer.LastWindow);
        var tab = _active!.Tab;
        tab.Navigate(path ?? AppSettings.Current.Explorer.StartLocation, record: false);
        ListWithWindows();
        Dispatcher.BeginInvoke(() => _active?.Pane.FocusList(), System.Windows.Threading.DispatcherPriority.Loaded);
        return tab;
    }

    /// <summary>On Windows' list of open Explorer windows, so other programs' "Explorer sort order" follows this one. Once it's
    /// drawn: that is a round trip to Windows' Explorer, and what waits for the entry ("show in folder") waits up to 20 s.</summary>
    private void ListWithWindows() => Dispatcher.BeginInvoke(() => { if (!_gone) _shellWindow ??= Platform.ShellWindow.Register(this); }, System.Windows.Threading.DispatcherPriority.Background);

    public ExplorerWindow(string? path = null, bool restoreTabs = false, TabEntry? adopt = null, bool spare = false)
    {
        IsSpare = spare;
        InitializeComponent();
        Platform.OpenLog.Lap("window");
        DataContext = this;
        // every tab's pane, however it arrives (opened, adopted, dropped in from another window) or leaves
        Tabs.CollectionChanged += (_, e) =>
        {
            foreach (TabEntry t in e.OldItems ?? Array.Empty<TabEntry>())
            {
                t.Pane.ViewerStateChanged -= OnViewerState; t.Pane.MediaItemChanged -= OnMediaItem;
                t.Pane.PreviewMouseDown -= Pane_PreviewMouseDown; t.Pane.GotKeyboardFocus -= Pane_GotKeyboardFocus;
            }
            foreach (TabEntry t in e.NewItems ?? Array.Empty<TabEntry>())
            {
                t.Pane.ViewerStateChanged += OnViewerState; t.Pane.MediaItemChanged += OnMediaItem;
                t.Pane.PreviewMouseDown += Pane_PreviewMouseDown; t.Pane.GotKeyboardFocus += Pane_GotKeyboardFocus;
            }
        };
        ThemeManager.ApplyToWindow(this);
        CaptionPrefix.Text = App.TitlePrefix;
        Activated += (_, _) => _lastUsed = this;
        Platform.ShellDrag.ShowImagesOver(this);
        SourceInitialized += (_, _) => { Platform.OpenLog.Lap("window handle"); if (!IsSpare) ListWithWindows(); };
        Closed += (_, _) => { _gone = true; _shellWindow?.Revoke(); WatchTiles(false); DisposePlayers(); };
        // a maximized window hangs its frame off the screen's edges: keep the content inside. Hooked up before
        // RestorePlace, so a window that opens maximized gets it too (it used to lose its bottom edge and status bar)
        void FitMaximized()
        {
            var t = SystemParameters.WindowResizeBorderThickness;
            Root.Margin = WindowState == WindowState.Maximized ? new Thickness(t.Left + 4, t.Top + 4, t.Right + 4, t.Bottom + 4) : default;
        }
        StateChanged += (_, _) => FitMaximized();
        SourceInitialized += (_, _) => { if (_restoreTo is { } px) ScreenFit.Place(this, px); _restoreTo = null; };   // before Attach: it sizes for the monitor it lands on
        ScreenFit.Attach(this);
        RestorePlace(AppSettings.Current.Explorer.LastWindow);
        FitMaximized();
        var ex = AppSettings.Current.Explorer;
        var last = restoreTabs && path == null && ex.RestoreTabs
            ? ex.LastTabs.Where(p => p.StartsWith("::") || ExplorerTab.FolderExists(p)).ToList() : new List<string>();
        Platform.OpenLog.Lap("place");
        if (adopt != null) { Tabs.Add(adopt); Activate(adopt); }
        else if (spare) { var blank = new TabEntry(new ExplorerTab(blank: true)); Tabs.Add(blank); Activate(blank); }
        else if (last.Count == 0) OpenTab(path);
        else
        {
            foreach (var p in last) OpenTab(p, activate: false);
            Activate(Tabs[Math.Clamp(ex.LastActiveTab, 0, Tabs.Count - 1)]);
        }
        Closing += (_, e) => { if (!_pdfAsked && AskBeforeClosing(Tabs.Select(t => t.Pane).ToList(), () => { _pdfAsked = true; Close(); })) e.Cancel = true; };
        Closing += (_, e) => { if (!App.Exiting && !e.Cancel) QuitPlayersBeforeClose(e); };   // ExitApp kills every mpv first
        Closing += (_, e) =>
        {
            if (e.Cancel || IsSpare) return;
            if (_tilesFullscreen) LeaveFullscreen();
            EndFull();   // before the bounds are saved
            foreach (var t in Tabs) { t.Pane.PersistColumns(); t.Tab.CancelLoads(); }
            if (Tabs.Count > 0 && !_forPick)   // a window whose last tab was dragged into another one leaves the saved tabs alone
            {
                ex.LastTabs = Tabs.Select(t => t.Tab.Path).ToList();
                ex.LastActiveTab = _active == null ? 0 : Tabs.IndexOf(_active);
                ex.LastTabsOpenAtExit = App.Exiting;
            }
            if (!App.TestMode && !_forPick)   // test windows sit off-screen
            {
                var b = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
                if (!b.IsEmpty && b.Width > 0) ex.LastWindow = new SavedWindow { Left = b.Left, Top = b.Top, Width = b.Width, Height = b.Height,
                                                                                Maximized = WindowState == WindowState.Maximized || (WindowState == WindowState.Minimized && ex.LastWindow?.Maximized == true) };
            }
            AppSettings.Current.Save();
        };
    }

    private Rect? _restoreTo;   // pixels: where a window without a handle yet goes once it has one

    /// <summary>A fullscreen, frameless or tiled window is never re-fitted when the displays change.</summary>
    internal bool KeepsItsPlace => _tiled || _screenSnap != null || _framedChrome != null;

    /// <summary>Opens where the last window closed, at its size, inside a monitor's work area (Sizing.Restore).</summary>
    private void RestorePlace(SavedWindow? w)
    {
        if (w == null || w.Width < MinWidth || w.Height < MinHeight) return;
        Width = w.Width; Height = w.Height;
        if (App.TestMode) return;   // test windows are put off-screen; a maximized one would land on a real screen
        int open = Application.Current.Windows.OfType<ExplorerWindow>().Count(x => x != this && x.IsLoaded && !x.IsSpare);
        var (px, scale) = Sizing.Restore(new Rect(w.Left, w.Top, w.Width, w.Height), open, ScreenFit.Monitors());
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = px.Width / scale; Height = px.Height / scale; Left = px.X / scale; Top = px.Y / scale;
        if (new System.Windows.Interop.WindowInteropHelper(this).Handle != IntPtr.Zero) ScreenFit.Place(this, px);   // the spare
        else _restoreTo = px;
        if (w.Maximized) WindowState = WindowState.Maximized;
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

    // _shown: the tabs on screen, left to right (one, or two in dual pane); _slot: the place a picked tab goes; _active has focus
    private bool _dual;
    private readonly List<TabEntry> _shown = new();
    private int _slot;

    private void Activate(TabEntry entry)
    {
        if (_tiled) { ActivateTile(entry); return; }
        if (entry.Pane != _fullPane) EndFull();
        if (_active != null) { _active.IsActive = false; _active.Pane.PersistColumns(); }
        if (!_dual) { _shown.Clear(); _shown.Add(entry); }
        else
        {
            int at = _shown.IndexOf(entry);
            if (at >= 0) _shown[at] = _shown[_slot];   // a tab shown in the other pane swaps over
            _shown[_slot] = entry;
        }
        ShowPanes();
        SetActive(entry);
        if (!IsSpare) Dispatcher.BeginInvoke(() => entry.Pane.FocusList(), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void SetActive(TabEntry entry)
    {
        if (_active != null && _active != entry) { _active.IsActive = false; _active.Pane.CloseQuickPreview(keys: false); KeepOnePlayer(); }
        _active = entry;
        entry.IsActive = true;
        UpdateTitle();
        MarkTiles();
        _shellWindow?.Located();
    }

    private void ShowPanes() => Tiles.Show(_shown.Select(t => t.Pane).ToList());

    private void ToggleDual() => SetDual(!_dual);

    private void SetDual(bool on)
    {
        if (_tiled || _active == null || on == _dual) return;
        EndFull();
        _dual = on;
        if (_dual && Tabs.Count < 2) OpenTab(_active.Tab.Path, activate: false);
        _shown.Clear(); _shown.Add(Tabs.Contains(_active) ? _active : Tabs[0]); _slot = 0;   // a tab being closed never goes back on screen
        if (_dual) _shown.Add(Tabs[(Tabs.IndexOf(_active) + 1) % Tabs.Count]);
        DualToggle.IsChecked = _dual;
        ShowPanes();
    }

    // Checked/Unchecked, not Click: the button can also be switched by keyboard or accessibility tools
    private void DualToggle_Changed(object sender, RoutedEventArgs e) => SetDual(DualToggle.IsChecked == true);

    private void Pane_PreviewMouseDown(object sender, MouseButtonEventArgs e) => PaneFocused(SlotOf(sender));
    private void Pane_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => PaneFocused(SlotOf(sender));
    private int SlotOf(object pane) => _shown.FindIndex(t => t.Pane == pane);

    /// <summary>Clicking or tabbing into a pane makes its tab the active one (tab strip highlight, title, shortcuts).</summary>
    private void PaneFocused(int slot)
    {
        if (!(_dual || _tiled) || slot < 0 || slot >= _shown.Count) return;
        _slot = slot;
        if (_shown[slot] != _active) SetActive(_shown[slot]);
    }

    /// <summary>Closes a tab, or with moving: hands it over to another window (its folder and history go with it).</summary>
    private void CloseTab(TabEntry entry, bool moving = false, bool asked = false)
    {
        if (!moving && !asked && Tabs.Contains(entry) && AskBeforeClosing(new[] { entry.Pane }, () => CloseTab(entry, false, true))) return;
        if (_tiled) { if (!moving) CloseTile(entry); return; }
        int idx = Tabs.IndexOf(entry);
        if (idx < 0) return;
        if (entry.Pane == _fullPane) EndFull();   // a moved tab never lands elsewhere with half its layout hidden
        entry.Pane.PersistColumns();
        if (!moving) { entry.Tab.CancelLoads(); _closed.Push(entry.Tab.Path); }
        Tabs.Remove(entry);
        if (moving)   // a pane can only have one parent
        {
            entry.IsActive = false;
            Tiles.Release(entry.Pane);
        }
        if (Tabs.Count == 0) { Close(); return; }
        if (_dual && Tabs.Count < 2) SetDual(false);
        if (_dual && _shown.IndexOf(entry) is var at and >= 0)
        {
            var other = _shown[1 - at];
            var next = Tabs.Where(t => t != other).ElementAtOrDefault(Math.Min(idx, Tabs.Count - 2)) ?? Tabs.First(t => t != other);
            if (entry == _active) { Activate(next); return; }   // goes into the focused pane, the one that lost its tab
            _shown[at] = next;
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
        "snapleft", "snapright", "viewerfull", "viewerfullscreen", "viewerframeless", "viewerleave", "viewernext", "viewerprev", "viewerfit", "viewerfitpage", "viewer100", "viewerrotate", "viewerrotateleft", "viewerinfo", "viewercopy", "viewerprint", "viewerhud",
        "viewerzoomin", "viewerzoomin2", "viewerzoomout", "viewerzoomout2", "viewerfliph", "viewerflipv",
        "viewersave", "viewersaveas", "viewerredo", "viewermarkup", "viewerslideshow",
    };
}
