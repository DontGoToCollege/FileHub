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

public partial class ExplorerPane : UserControl
{
    public ExplorerTab Tab { get; }
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(70) };
    private readonly ObservableCollection<NavNode> _navRoots = new();
    private bool _suppressNav;
    private string? _pendingSelect;
    private List<string>? _pendingAlso;   // added to the selection once _pendingSelect is selected
    private double _navWidth = 220;

    private sealed record Crumb(string Name, string Path, bool HasNext);

    public ExplorerPane(ExplorerTab tab)
    {
        InitializeComponent();
        Tab = tab;
        DataContext = tab;
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); _ = Tab.SearchAsync(SearchBox.Text); };

        FileList.ItemActivated += OnItemActivated;
        FileList.ContextMenuRequested += OnContextMenu;
        FileList.SelectionChanged += UpdateSelectionStatus;
        FileList.SortRequested += key => Tab.SetSort(key);
        FileList.RenameCommitted += OnRename;
        FileList.FilesDropped += OnFilesDropped;
        FileList.CommandRequested += Execute;

        Tab.PropertyChanged += Tab_PropertyChanged;
        Tab.Navigated += () => { UpdateCrumbs(); UpdateNavSelection(); FileList.SetCollapsedGroups(CollapsedHere()); (Window.GetWindow(this) as ExplorerWindow)?.PaneNavigated(this); };
        Tab.SelectAfterLoad += (p, also) => { _pendingSelect = p; _pendingAlso = also?.ToList(); };

        BuildNavTree();
        NavTree.ItemsSource = _navRoots;
        UpdateCrumbs();
        ApplyTabState();
        IndexingStatus.Subscribe(OnIndexStatus);
        OnIndexStatus();
        SyncIndexToggles();
        // tab switches unload/reload the pane: (re)subscribe on every Loaded so status and toggles stay live
        Loaded += (_, _) =>
        {
            IndexingStatus.Unsubscribe(OnIndexStatus); IndexingStatus.Subscribe(OnIndexStatus);
            App.IndexControlChanged -= SyncIndexToggles; App.IndexControlChanged += SyncIndexToggles;
            OnIndexStatus(); SyncIndexToggles();
        };
        Unloaded += (_, _) => App.IndexControlChanged -= SyncIndexToggles;
        Loaded += (_, _) => { Tags.Changed -= RefreshTags; Tags.Changed += RefreshTags; };
        Unloaded += (_, _) => Tags.Changed -= RefreshTags;
        Loaded += (_, _) => { Core.Shell.WpdService.DevicesChanged -= RefreshDevices; Core.Shell.WpdService.DevicesChanged += RefreshDevices; };
        Unloaded += (_, _) => Core.Shell.WpdService.DevicesChanged -= RefreshDevices;
        Loaded += (_, _) => { App.SavedSearchesChanged -= RefreshSavedSearches; App.SavedSearchesChanged += RefreshSavedSearches; RefreshSavedSearches(); };
        Unloaded += (_, _) => App.SavedSearchesChanged -= RefreshSavedSearches;
        SizeChanged += (_, e) => ApplyCompact(e.NewSize.Width);
        Media.BackRequested += () => SetViewerState(_beforeFull);
        Media.ExpandRequested += () => SetViewerState(ViewerState.Full);
        Media.Neighbor = MediaNeighbor;
        Media.ShowInFolderRequested += ShowInFolder;
        Media.VideoMessage += a => { if (a.Length > 0) VideoAction(a[0]); };
        // a smaller window or dual pane: the Split pane gives way so the list keeps its room (the remembered width is kept)
        ContentGrid.SizeChanged += (_, _) => { if (_viewerState == ViewerState.Split && !_dragging && _settle == null) SetPaneWidth(ClampSplit(SplitWidth)); };
        Loaded += (_, _) => { UpdateNavSelection(); if (AppSettings.Current.Explorer.ShowPreviewPane && _viewerState == ViewerState.Closed) SetViewerState(ViewerState.Split, animate: false); if (!AppSettings.Current.Explorer.ShowNavigationPane) { NavToggle.IsChecked = false; ToggleNav(false); } };
        Unloaded += (_, _) => IndexingStatus.Unsubscribe(OnIndexStatus);
        _sleepTimer.Tick += (_, _) => RefreshDriveSleep();
        Loaded += (_, _) => { RefreshDriveSleep(); _sleepTimer.Start(); };
        Unloaded += (_, _) => _sleepTimer.Stop();
    }

    private void OnIndexStatus()
    {
        Dispatcher.BeginInvoke(() => IndexStatusText.Text = IndexingStatus.Compact);
    }

    private void SyncIndexToggles()
    {
        PauseToggle.IsChecked = App.IndexingPaused;
        RealTimeToggle.IsChecked = App.RealTimeIndexing;
    }

    private void PauseToggle_Click(object sender, RoutedEventArgs e) => App.SetIndexingPaused(PauseToggle.IsChecked == true);
    private void RealTimeToggle_Click(object sender, RoutedEventArgs e) => App.SetRealTimeIndexing(RealTimeToggle.IsChecked == true);

    // ------------------------------------------------------------------ tab state -> UI

    private void Tab_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ExplorerTab.Items):
                if (Tab.IsInPlaceUpdate) FileList.ReplaceItems(Tab.Items); else FileList.Items = Tab.Items;
                FileList.CurrentFolder = Tab.IsVirtual ? null : Tab.Path;
                FileList.ShowLocationColumn = Tab.IsSearch;
                FileList.RecycleBinView = InBin;
                UpdateSelectionStatus();
                // a listing can arrive in parts (index first, then the disk): keep trying until the file is there or loading ends
                if (_pendingSelect != null && FileList.SelectPath(_pendingSelect)) _pendingSelect = null;
                if (_pendingSelect == null) _pendingAlso?.RemoveAll(p => FileList.SelectPath(p, add: true));
                break;
            case nameof(ExplorerTab.IsLoading):
                Busy.Visibility = Tab.IsLoading ? Visibility.Visible : Visibility.Collapsed;
                if (!Tab.IsLoading && (_pendingSelect != null || _pendingAlso != null))
                {
                    if (_pendingSelect != null && !FileList.SelectPath(_pendingSelect)) Log.Info("Couldn't select " + _pendingSelect + ": not in the folder's listing");
                    else _pendingAlso?.RemoveAll(p => FileList.SelectPath(p, add: true));
                    _pendingSelect = null; _pendingAlso = null;
                }
                break;
            case nameof(ExplorerTab.Status):
                StatusText.Text = Tab.Status; break;
            case nameof(ExplorerTab.View):
                FileList.ViewMode = Tab.View; break;
            case nameof(ExplorerTab.Columns):
                FileList.Columns = Tab.Columns; break;
            case nameof(ExplorerTab.SortBy):
            case nameof(ExplorerTab.SortDescending):
                FileList.SetSort(Tab.SortBy, Tab.SortDescending); break;
            case nameof(ExplorerTab.GroupBy):
                ApplyGrouping(); break;
            case nameof(ExplorerTab.IsSearch):
                FileList.ShowLocationColumn = Tab.IsSearch;
                FileList.EmptyMessage = Tab.IsSearch ? "No results." : "This folder is empty.";
                if (!Tab.IsSearch && SearchBox.Text.Length > 0) { SearchBox.Text = ""; }
                break;
        }
    }

    // closed groups per folder and grouping, for as long as FileHub runs: coming back (Alt+Left) finds them as you left them
    private static readonly Dictionary<string, HashSet<string>> CollapsedByFolder = new(StringComparer.OrdinalIgnoreCase);

    private HashSet<string> CollapsedHere()
    {
        if (Tab.GroupBy.Length == 0) return new();
        string key = Tab.Path + "|" + Tab.GroupBy;
        if (!CollapsedByFolder.TryGetValue(key, out var set)) CollapsedByFolder[key] = set = new(StringComparer.Ordinal);
        return set;
    }

    private void ApplyGrouping()
    {
        FileList.SetCollapsedGroups(CollapsedHere());
        FileList.Grouping = FileGroups.For(Tab.GroupBy);
        GroupButtons.Visibility = FileList.Grouping != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyTabState()
    {
        ApplyGrouping();
        FileList.ViewMode = Tab.View;
        FileList.Columns = Tab.Columns;
        FileList.SetSort(Tab.SortBy, Tab.SortDescending);
        FileList.Items = Tab.Items;
        FileList.CurrentFolder = Tab.IsVirtual ? null : Tab.Path;
        StatusText.Text = Tab.Status;
    }

    private void UpdateCrumbs()
    {
        BackBtn.IsEnabled = Tab.CanGoBack; FwdBtn.IsEnabled = Tab.CanGoForward; UpBtn.IsEnabled = Tab.CanGoUp;
        var list = new List<Crumb>();
        if (Tab.IsVirtual) list.Add(new Crumb(Tab.Title, Tab.Path, false));
        else
        {
            list.Add(new Crumb("This PC", ExplorerTab.ThisPcPath, true));
            var parts = Tab.Path.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            string acc = "";
            for (int i = 0; i < parts.Length; i++)
            {
                acc = i == 0 ? parts[0] + "\\" : Path.Combine(acc, parts[i]);
                string name = i == 0 ? ExplorerTab.DriveLabel(acc) : parts[i];
                list.Add(new Crumb(name, acc, i < parts.Length - 1));
            }
        }
        Crumbs.ItemsSource = list;
        CrumbScroll.ScrollToRightEnd();
        Window.GetWindow(this)?.SetValue(Window.TitleProperty, Tab.WindowTitle);
    }

    private void UpdateSelectionStatus()
    {
        var sel = FileList.SelectedItems;
        if (sel.Count == 0) { SelectionText.Text = ""; }
        else
        {
            long size = sel.Where(i => !i.IsDirectory).Sum(i => i.Size);
            SelectionText.Text = sel.Count == 1 ? $"1 item selected  {sel[0].SizeText}" : $"{sel.Count} items selected  {(size > 0 ? Core.Search.SizeRange.Format(size) : "")}";
        }
        if (Media.Visibility != Visibility.Visible) return;
        MediaItem = sel.Count == 1 ? sel[0] : null;
        Media.Show(MediaItem);
        MediaItemChanged?.Invoke(this);
    }

    /// <summary>What the media pane shows (the window's caption names it in Full window).</summary>
    public FileItem? MediaItem { get; private set; }
    public event Action<ExplorerPane>? MediaItemChanged;

    // ------------------------------------------------------------------ toolbar

    private void Back_Click(object sender, RoutedEventArgs e) => Tab.Back();
    private void Forward_Click(object sender, RoutedEventArgs e) => Tab.Forward();
    private void Up_Click(object sender, RoutedEventArgs e) => Tab.Up();
    private void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();

    private void Refresh()
    {
        Tab.Refresh();
        foreach (var n in _navRoots) ReloadNode(n);
    }

    private static void ReloadNode(NavNode n) { n.Reload(); foreach (var c in n.Children) if (c.IsExpanded) ReloadNode(c); }

    private void Crumb_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string p) Tab.Navigate(p);
        e.Handled = true;
    }

    private void Address_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindAncestor<Button>(d) != null) return;
        BeginAddressEdit();
    }

    /// <summary>A double-click anywhere on the address bar (folder names too) shows the whole path, selected, like Explorer.</summary>
    private void Address_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount < 2) return;
        BeginAddressEdit();
        e.Handled = true;
    }

    public void BeginAddressEdit()
    {
        CrumbScroll.Visibility = Visibility.Collapsed;
        AddressBox.Text = Tab.IsVirtual ? Tab.Title : Tab.Path;
        AddressBox.Visibility = Visibility.Visible;
        AddressBox.Focus();
        AddressBox.SelectAll();
    }

    private void EndAddressEdit()
    {
        AddressBox.Visibility = Visibility.Collapsed;
        CrumbScroll.Visibility = Visibility.Visible;
    }

    private void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            string text = AddressBox.Text.Trim();
            EndAddressEdit();
            NavigateText(text);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape) { EndAddressEdit(); FileList.FocusList(); e.Handled = true; }
    }

    private void AddressBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e) { if (AddressBox.Visibility == Visibility.Visible) EndAddressEdit(); }

    private void NavigateText(string text)
    {
        if (text.Length == 0) return;
        if (text.Equals("Home", StringComparison.OrdinalIgnoreCase)) { Tab.Navigate(ExplorerTab.HomePath); return; }
        if (text.Equals("This PC", StringComparison.OrdinalIgnoreCase)) { Tab.Navigate(ExplorerTab.ThisPcPath); return; }
        if (text.Equals("Network", StringComparison.OrdinalIgnoreCase)) { Tab.Navigate(NetworkPlaces.NetworkPath); return; }
        string expanded = Environment.ExpandEnvironmentVariables(text);
        if (ExplorerTab.FolderExists(expanded) || NetworkPlaces.IsServer(expanded.TrimEnd('\\')) || ZipFolder.IsInside(expanded)) { Tab.Navigate(expanded); FileList.FocusList(); }
        else if (File.Exists(expanded)) ShellUtil.Open(expanded, Hwnd);
        else
        {
            // treat as a command or URL (like Explorer's address bar)
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(expanded) { UseShellExecute = true }); }
            catch { MessageBox.Show(Window.GetWindow(this), $"Windows can't find '{text}'.", "FileHub", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }
    }

    public void FocusSearch() { SearchBox.Focus(); SearchBox.SelectAll(); }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool has = SearchBox.Text.Length > 0;
        SearchHint.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        ClearSearchBtn.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        _searchTimer.Stop(); _searchTimer.Start();
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { SearchBox.Text = ""; FileList.FocusList(); e.Handled = true; }
        else if (e.Key == Key.Enter) { _searchTimer.Stop(); _ = Tab.SearchAsync(SearchBox.Text); FileList.FocusList(); e.Handled = true; }
        else if (e.Key == Key.Down) { FileList.FocusList(); e.Handled = true; }
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e) { SearchBox.Text = ""; FileList.FocusList(); }

    // ------------------------------------------------------------------ command bar

    private void Cmd_Click(object sender, RoutedEventArgs e) { if (sender is FrameworkElement f && f.Tag is string cmd) Execute(cmd); }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var f = new MenuItem { Header = "Folder", InputGestureText = "Ctrl+Shift+N" }; f.Click += (_, _) => Execute("newfolder"); menu.Items.Add(f);
        var t = new MenuItem { Header = "Text Document" }; t.Click += (_, _) => Execute("newfile"); menu.Items.Add(t);
        OpenFlyout(menu, (FrameworkElement)sender);
    }

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        ContextMenuBuilder.FillSortMenu(menu, Execute, Tab.SortChoices, Tab.SortBy, Tab.SortDescending);
        menu.Items.Add(new Separator());
        menu.Items.Add(ContextMenuBuilder.GroupByMenu(Execute, Tab.GroupBy));
        OpenFlyout(menu, (FrameworkElement)sender);
    }

    private void Group_Click(object sender, RoutedEventArgs e)
    {
        var sub = ContextMenuBuilder.GroupByMenu(Execute, Tab.GroupBy);
        var menu = new ContextMenu();
        while (sub.Items.Count > 0) { var it = sub.Items[0]; sub.Items.RemoveAt(0); menu.Items.Add(it); }
        OpenFlyout(menu, (FrameworkElement)sender);
    }

    /// <summary>Sort by → More… / Sort options → Choose sorts and hotkeys…: the large list, like Explorer's Choose Details.</summary>
    private void OpenSortWindow()
    {
        var ex = AppSettings.Current.Explorer;
        List<EditRow> Rows(IReadOnlyCollection<string> choices, IReadOnlyDictionary<string, string> keys)
        {
            string Key(string k) => keys.TryGetValue(k, out var g) ? g : "";
            var shown = choices.Where(SortFields.IsKnown).ToList();
            var rows = shown.Select(k => new EditRow { Id = k, Label = SortFields.Label(k), Hotkey = Key(k) })
                .Concat(SortFields.All.Where(f => !shown.Contains(f.Key, StringComparer.OrdinalIgnoreCase)).Select(f => new EditRow { Id = f.Key, Label = f.Label, Shown = false, Hotkey = Key(f.Key) }))
                .ToList();
            foreach (var d in new[] { "Ascending", "Descending" })
                rows.Add(new EditRow { Id = d, Label = d + " (order)", CanHide = false, Movable = false, Hotkey = Key(d) });
            return rows;
        }
        var win = new ListEditorWindow("Sort options",
            "Tick the sorts to show in Sort by and put them in order. Set a hotkey by clicking its box and pressing the keys "
            + "(pressing a sort's hotkey again flips the order). " + (ex.SortAllFolders ? "The list applies to all folders." : "The list applies to this folder; hotkeys work everywhere."),
            Array.Empty<(string, string)>(), null,
            _ => Rows(Tab.SortChoices, ex.SortHotkeys), _ => Rows(SortFields.DefaultChoices(), SortFields.DefaultHotkeys()), hotkeys: true)
        {
            Owner = Window.GetWindow(this),
            Validate = rows =>
            {
                if (!rows.Any(r => r.CanHide && r.Shown)) return "Tick at least one sort to show.";
                var dup = rows.Where(r => !string.IsNullOrEmpty(r.Hotkey)).GroupBy(r => r.Hotkey!, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
                return dup == null ? null : $"{dup.Key} is used by both {string.Join(" and ", dup.Select(r => r.Label))}.";
            },
        };
        if (win.ShowDialog() != true) return;
        ex.SortHotkeys = win.Rows.Where(r => !string.IsNullOrEmpty(r.Hotkey)).ToDictionary(r => r.Id, r => r.Hotkey!);
        AppSettings.Current.Save();
        Tab.SetSortChoices(win.Rows.Where(r => r.CanHide && r.Shown).Select(r => r.Id).ToList());
    }

    /// <summary>
    /// Picking the current sort again flips its order (like clicking a column header); another sort starts in
    /// SortFields.StartDescending's order.
    /// </summary>
    private void PickSort(string key)
    {
        bool desc = string.Equals(Tab.SortBy, key, StringComparison.OrdinalIgnoreCase) ? !Tab.SortDescending
                  : SortFields.StartDescending(key);
        Tab.SetSort(key, desc);
    }

    private void SetSortScope(bool allFolders)
    {
        var ex = AppSettings.Current.Explorer;
        ex.SortAllFolders = allFolders;
        if (allFolders) { ex.DefaultSortBy = Tab.SortBy; ex.DefaultSortDescending = Tab.SortDescending; }   // the sort you're looking at becomes everyone's
        AppSettings.Current.Save();
    }

    private void History_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var next = ActionHistory.NextUndo;
        var undo = new MenuItem { Header = Trimmed(next == null ? "Nothing to undo" : "Undo: " + next.Text), InputGestureText = "Alt+Z", IsEnabled = next != null };
        undo.Click += (_, _) => Execute("undo");
        menu.Items.Add(undo);
        if (ActionHistory.Entries.Count > 0) menu.Items.Add(new Separator());
        foreach (var h in ActionHistory.Entries)
        {
            var entry = h;
            var mi = new MenuItem
            {
                Header = Trimmed((h.Undone ? "(undone) " : "") + h.Text), InputGestureText = h.When.ToString("t"), IsEnabled = h.CanUndo,
                ToolTip = h.Text + (h.CanUndo ? "\nClick to undo" : h.Undone ? "" : "\nCan't be undone"),
            };
            mi.Click += (_, _) => { if (ActionHistory.Undo(entry, Hwnd)) Tab.Refresh(); };
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        var keep = new MenuItem { Header = $"Keep the last {AppSettings.Current.Explorer.HistoryLength} actions…" };
        keep.Click += (_, _) =>
        {
            if (TextPrompt.Ask(this, "History", "How many actions to keep (1-100):", AppSettings.Current.Explorer.HistoryLength.ToString()) is { } t && int.TryParse(t, out int n))
            {
                AppSettings.Current.Explorer.HistoryLength = Math.Clamp(n, 1, 100);
                AppSettings.Current.Save();
                ActionHistory.Trim();
            }
        };
        menu.Items.Add(keep);
        OpenFlyout(menu, (FrameworkElement)sender);
    }

    /// <summary>A menu line that ends in "…" instead of growing past the screen.</summary>
    private static TextBlock Trimmed(string text) => new() { Text = text, MaxWidth = 520, TextTrimming = TextTrimming.CharacterEllipsis };

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var x = AppSettings.Current.Explorer;
        var menu = new ContextMenu();
        var nw = new MenuItem { Header = "Open folders from the Start menu and other programs in a new window", IsCheckable = true, IsChecked = x.OpenFoldersInNewWindow,
                                ToolTip = "The Start menu, scripts, shortcuts and folders opened in Windows each get their own window. Off: they open as a tab in the last window." };
        nw.Click += (_, _) => { x.OpenFoldersInNewWindow = nw.IsChecked; AppSettings.Current.Save(); };
        menu.Items.Add(nw);
        var own = new MenuItem { Header = "Open folders in a new tab", IsCheckable = true, IsChecked = x.OpenEachFolderInNewTab,
                                 ToolTip = "Double-clicking a folder here opens it in a new tab. Off: it opens in the same tab." };
        own.Click += (_, _) => { x.OpenEachFolderInNewTab = own.IsChecked; AppSettings.Current.Save(); };
        menu.Items.Insert(0, own);
        var cd = new MenuItem { Header = "Copy files when moved to another drive", IsCheckable = true, IsChecked = x.CopyAcrossDrives,
                                ToolTip = "Like Windows: dragging files to another drive copies them and leaves the originals (hold Shift to move). Off: they move." };
        cd.Click += (_, _) => { x.CopyAcrossDrives = cd.IsChecked; AppSettings.Current.Save(); };
        menu.Items.Insert(1, cd);
        var fh = new MenuItem { Header = "Open folders in FileHub instead of Windows Explorer", IsCheckable = true, IsChecked = x.OpenFoldersInFileHub };
        fh.Click += (_, _) => { x.OpenFoldersInFileHub = fh.IsChecked; AppSettings.Current.Save(); App.ApplySettings(); };
        menu.Items.Add(fh);
        var zf = new MenuItem { Header = "Open archives (.zip, .7z, .rar…) as folders", IsCheckable = true, IsChecked = x.OpenZipAsFolder,
                                ToolTip = "Double-click an archive to look inside it here (.7z, .rar, .tar, .iso and .cab need 7-Zip from Hub → Dependencies). Off: its default program opens it." };
        zf.Click += (_, _) => { x.OpenZipAsFolder = zf.IsChecked; AppSettings.Current.Save(); };
        menu.Items.Add(zf);
        var om = new MenuItem { Header = "Open pictures and videos in FileHub", IsCheckable = true, IsChecked = x.OpenMediaInFileHub,
                                ToolTip = "Enter or a double-click on a picture opens it in FileHub's viewer, filling the window. Off: its default program opens it." };
        om.Click += (_, _) => { x.OpenMediaInFileHub = om.IsChecked; AppSettings.Current.Save(); };
        menu.Items.Add(om);
        menu.Items.Add(new Separator());
        var all = new MenuItem { Header = "All settings…" };
        all.Click += (_, _) => App.ShowHub(null, "general");
        menu.Items.Add(all);
        OpenFlyout(menu, (FrameworkElement)sender);
    }

    private void View_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        foreach (var (label, mode, id) in ContextMenuBuilder.ViewModes)
        {
            var mi = new MenuItem { Header = label, InputGestureText = Shortcuts.Get(id), IsChecked = Tab.View == mode }; var m = mode; mi.Click += (_, _) => Tab.SetView(m); menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        var cols = new MenuItem { Header = "Columns" };
        foreach (var c in Controls.FileListControl.AllColumns)
        {
            if (c.Key == "Location") continue;
            var mi = new MenuItem { Header = c.Header, IsCheckable = true, IsChecked = Tab.Columns.Any(x => x.Key == c.Key), IsEnabled = c.Key != "Name" };
            var key = c.Key; var width = c.Width;
            mi.Click += (_, _) =>
            {
                var list = FileList.SnapshotColumns();
                if (list.Any(x => x.Key == key)) list.RemoveAll(x => x.Key == key); else list.Add(new ColumnSpec { Key = key, Width = width });
                Tab.SaveColumns(list); FileList.Columns = list;
            };
            cols.Items.Add(mi);
        }
        menu.Items.Add(cols);
        var hidden = new MenuItem { Header = "Show hidden items", IsCheckable = true, IsChecked = AppSettings.Current.Explorer.ShowHidden };
        hidden.Click += (_, _) => { AppSettings.Current.Explorer.ShowHidden = hidden.IsChecked; AppSettings.Current.Save(); Refresh(); };
        menu.Items.Add(hidden);
        var ext = new MenuItem { Header = "Show file extensions", IsCheckable = true, IsChecked = AppSettings.Current.Explorer.ShowExtensions };
        ext.Click += (_, _) => { AppSettings.Current.Explorer.ShowExtensions = ext.IsChecked; AppSettings.Current.Save(); Refresh(); };
        menu.Items.Add(ext);
        var badges = new MenuItem { Header = "Show file type icons on thumbnails", IsCheckable = true, IsChecked = AppSettings.Current.Explorer.ShowTypeBadges };
        badges.Click += (_, _) => { AppSettings.Current.Explorer.ShowTypeBadges = badges.IsChecked; AppSettings.Current.Save(); Refresh(); };
        menu.Items.Add(badges);
        var full = new MenuItem { Header = "Show full path in the title bar", IsCheckable = true, IsChecked = AppSettings.Current.Explorer.FullPathInTitle };
        full.Click += (_, _) => { AppSettings.Current.Explorer.FullPathInTitle = full.IsChecked; AppSettings.Current.Save(); UpdateCrumbs(); };
        menu.Items.Add(full);
        OpenFlyout(menu, (FrameworkElement)sender);
    }

    private static void OpenFlyout(ContextMenu menu, FrameworkElement target)
    {
        menu.PlacementTarget = target; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; menu.IsOpen = true;
    }

    private void NavToggle_Click(object sender, RoutedEventArgs e) => ToggleNav(NavToggle.IsChecked == true);
    private void ToggleNav(bool show)
    {
        if (show) NavCol.Width = new GridLength(_navWidth);
        else { if (NavCol.Width.Value > 0) _navWidth = NavCol.Width.Value; NavCol.Width = new GridLength(0); }
        AppSettings.Current.Explorer.ShowNavigationPane = show;
    }

    private void PreviewToggle_Click(object sender, RoutedEventArgs e) => TogglePreview(PreviewToggle.IsChecked == true);
    /// <summary>Alt+P and the toolbar toggle: Closed ⇄ Split (from Full window or fullscreen: Closed).</summary>
    public void TogglePreview(bool? show = null) => SetViewerState((show ?? _viewerState == ViewerState.Closed) ? ViewerState.Split : ViewerState.Closed);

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
    private ViewerState _beforeFull = ViewerState.Split;
    private double _listOffset;
    /// <summary>Where leaving Full window goes back to: Closed when it was opened (a double-click) with the preview pane off, so the pane stays off.</summary>
    public ViewerState BeforeFull => _beforeFull;
    /// <summary>(pane, old, new): raised as a change starts, so the window can hide or show its own parts.</summary>
    public event Action<ExplorerPane, ViewerState, ViewerState>? ViewerStateChanged;

    // what Full window collapsed, put back exactly on the way out
    private sealed record FullSnapshot(Visibility Toolbar, Visibility Commands, Visibility Nav, Visibility NavSplitter, Visibility Status, GridLength NavWidth);
    private FullSnapshot? _full;
    private EventHandler? _settle;

    private static bool IsFull(ViewerState s) => s is ViewerState.Full or ViewerState.Fullscreen;
    private double SplitWidth => (Window.GetWindow(this) as ExplorerWindow)?.MediaWidth ?? AppSettings.Current.Explorer.MediaPaneWidth;
    /// <summary>Room for the list and the media pane together (laid-out widths).</summary>
    private double Avail() => ContentGrid.ActualWidth - NavCol.ActualWidth - NavSplitter.ActualWidth;
    private double PaneWidth => MediaCol.Width.IsAbsolute ? MediaCol.Width.Value : Media.ActualWidth;
    private double ClampSplit(double w) { double a = Avail(); return a > 0 ? Math.Max(0, Math.Min(w, a - ListMinOnRelease)) : w; }

    public void SetViewerState(ViewerState s, bool animate = true)
    {
        var old = _viewerState;
        PreviewToggle.IsChecked = s != ViewerState.Closed;
        if (s == old) return;
        _viewerState = s;
        if (IsFull(s) && !IsFull(old)) _beforeFull = old;
        if (!IsFull(s)) AppSettings.Current.Explorer.ShowPreviewPane = s != ViewerState.Closed;   // Full window isn't the user turning the preview pane on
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
            Media.Visibility = Visibility.Visible; Divider.Visibility = Visibility.Visible;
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
            void Back(bool a) { if (IsFull(old)) RevealWhenListShows(); Finished(a); }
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
        SetViewerState(_viewerState == ViewerState.Fullscreen ? ViewerState.Full : _beforeFull);
        return true;
    }

    /// <summary>F11: Full window ⇄ fullscreen; from Split or Closed, Full window then fullscreen.</summary>
    public void ToggleFullscreen()
    {
        if (_viewerState == ViewerState.Fullscreen) { SetViewerState(ViewerState.Full); return; }
        if (_viewerState != ViewerState.Full) SetViewerState(ViewerState.Full);
        SetViewerState(ViewerState.Fullscreen);
    }

    /// <summary>Next (+1) / previous (-1) in Full window or fullscreen: selects the next file in the hidden list, in
    /// on-screen order (folders, group headers and closed groups' files skipped); the media pane follows the selection.
    /// False at the ends or outside Full window (<paramref name="inSplit"/>: in Split too, scrolled into view: a video's buttons and keys).</summary>
    public bool StepMedia(int dir, bool inSplit = false)
    {
        bool split = inSplit && _viewerState == ViewerState.Split;
        if (!IsFull(_viewerState) && !split || MediaNeighbor(dir) is not { } f) return false;
        FileList.SelectItem(f, scroll: split);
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
            case "showinfolder": if (MediaItem is { } s) ShowInFolder(s.FullPath); break;
            case "defaultvolume": Media.SaveDefaultVolume(); break;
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
        for (int j = i + dir; j >= 0 && j < shown.Count; j += dir)
            if (shown[j] is FileItem { IsDirectory: false } f && (!media || MediaPane.IsMedia(f))) return f;
        return null;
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

    /// <summary>Full window collapses the pane's other parts; the media pane itself never moves in the visual tree.</summary>
    private void EnterFullLayout()
    {
        if (_full != null) return;
        _full = new(ToolbarRow.Visibility, CommandBar.Visibility, NavTree.Visibility, NavSplitter.Visibility, StatusBar.Visibility, NavCol.Width);
        ToolbarRow.Visibility = CommandBar.Visibility = NavTree.Visibility = NavSplitter.Visibility = StatusBar.Visibility = Visibility.Collapsed;
        NavCol.Width = new GridLength(0);
        ContentGrid.Margin = default;   // edge to edge: no 8 px strips beside the picture or video (owner, 2026-12-21)
        ContentGrid.UpdateLayout();
    }

    private void LeaveFullLayout()
    {
        if (_full is not { } f) return;
        _full = null;
        double w = PaneWidth;
        ListCol.Width = new GridLength(1, GridUnitType.Star);
        MediaCol.Width = new GridLength(w);
        ToolbarRow.Visibility = f.Toolbar; CommandBar.Visibility = f.Commands; NavTree.Visibility = f.Nav; NavSplitter.Visibility = f.NavSplitter; StatusBar.Visibility = f.Status;
        NavCol.Width = f.NavWidth;
        ContentGrid.Margin = new Thickness(8, 0, 8, 0);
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
    private readonly List<(double T, double X)> _dragSamples = new();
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
            if (_full != null) ListCol.Width = new GridLength(1, GridUnitType.Star);   // Full window's list column opens up for the drag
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

    private void Hub_Click(object sender, RoutedEventArgs e) => App.ShowHub(Tab.IsVirtual ? null : $"infolder:\"{Tab.Path}\" ");

    // ------------------------------------------------------------------ nav tree

    private const string SavedSearchPrefix = "::search:";

    // drives whose disk is spun down get a moon in the navigation pane; asked without waking them, off the window's thread
    private readonly DispatcherTimer _sleepTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private void RefreshDriveSleep()
    {
        var drives = _navRoots.Where(r => r.Path == ExplorerTab.ThisPcPath).SelectMany(r => r.Children).ToList();
        Task.Run(() => drives.Select(d => DriveState.IsAsleep(d.Path)).ToList()).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully) for (int i = 0; i < drives.Count; i++) drives[i].Asleep = t.Result[i];
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void BuildNavTree()
    {
        _navRoots.Clear();
        _navRoots.Add(new NavNode { Name = "Home", Path = ExplorerTab.HomePath, Glyph = "", HasChildrenOnDisk = false });
        foreach (var (name, path) in KnownFolders.UserFolders())
        {
            var n = new NavNode { Name = name, Path = path }; n.AddPlaceholder(); _navRoots.Add(n);
        }
        foreach (var p in AppSettings.Current.Explorer.QuickAccess)
        {
            if (!ExplorerTab.FolderExists(p)) continue;
            var n = new NavNode { Name = Path.GetFileName(p.TrimEnd('\\')) is { Length: > 0 } nm ? nm : p, Path = p }; n.AddPlaceholder(); _navRoots.Add(n);
        }
        if (SavedSearchesNode() is { } saved) _navRoots.Add(saved);
        if (TagsNode() is { } tags) _navRoots.Add(tags);
        var pc = new NavNode { Name = "This PC", Path = ExplorerTab.ThisPcPath, Glyph = "" };
        List<(string Id, string Name)> phones = new();
        try { phones = Core.Shell.PortableDevices.Phones(); }
        catch (Exception e) { Platform.Log.Warn("Nav portable devices: " + e.Message); }
        foreach (var n in PcChildren(phones)) pc.Children.Add(n);
        pc.IsExpanded = true;
        _navRoots.Add(pc);
        _navRoots.Add(new NavNode { Name = "Network", Path = NetworkPlaces.NetworkPath, Glyph = "\uE968", HasChildrenOnDisk = false });
    }

    /// <summary>This PC's drives, then the phones given.</summary>
    private static List<NavNode> PcChildren(List<(string Id, string Name)> phones)
    {
        var list = new List<NavNode>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!ExplorerTab.DriveReady(d)) continue;
                var n = new NavNode { Name = ExplorerTab.DriveLabel(d.RootDirectory.FullName), Path = d.RootDirectory.FullName }; n.AddPlaceholder(); list.Add(n);
            }
            catch { }
        }
        foreach (var (id, name) in phones) { var n = new NavNode { Name = name, Path = ExplorerTab.WpdPrefix + id, Glyph = "" }; n.AddPlaceholder(); list.Add(n); }
        return list;
    }

    /// <summary>A device plugged in or out: This PC's drives and phones are brought up to date in place, so folders open
    /// under the drives that stayed stay open.</summary>
    private void RefreshDevices(List<(string Id, string Name)> phones)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => RefreshDevices(phones)); return; }
        if (_navRoots.FirstOrDefault(n => n.Path == ExplorerTab.ThisPcPath) is not { } pc) return;
        var fresh = PcChildren(phones);
        for (int i = pc.Children.Count - 1; i >= 0; i--) if (!fresh.Any(f => f.Path == pc.Children[i].Path)) pc.Children.RemoveAt(i);
        for (int i = 0; i < fresh.Count; i++) if (i >= pc.Children.Count || pc.Children[i].Path != fresh[i].Path) pc.Children.Insert(i, fresh[i]);
        if (Tab.Path is ExplorerTab.ThisPcPath or ExplorerTab.HomePath) Tab.Refresh();
    }

    private static NavNode? SavedSearchesNode()
    {
        if (AppSettings.Current.Search.Saved.Count == 0) return null;
        var saved = new NavNode { Name = "Saved searches", Glyph = "\uE728", HasChildrenOnDisk = false, IsExpanded = true };
        foreach (var sv in AppSettings.Current.Search.Saved)
            saved.Children.Add(new NavNode { Name = sv.Name, Path = SavedSearchPrefix + sv.Query, Glyph = "\uE721", HasChildrenOnDisk = false });
        return saved;
    }

    private static NavNode? TagsNode()
    {
        var counts = Tags.Counts();
        if (counts.Count == 0) return null;
        var node = new NavNode { Name = "Tags", Glyph = "\uE8EC", HasChildrenOnDisk = false, IsExpanded = true };
        foreach (var (name, count) in counts)
            node.Children.Add(new NavNode { Name = $"{name} ({count})", Path = Tags.PlacePrefix + name, Glyph = "\uE8EC", HasChildrenOnDisk = false });
        return node;
    }

    /// <summary>Swaps in a fresh "Tags" node after a tag changes, keeping its place (just above This PC when new).</summary>
    private void RefreshTags()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(RefreshTags); return; }
        int i = -1;
        for (int k = 0; k < _navRoots.Count; k++) if (_navRoots[k].Path.Length == 0 && _navRoots[k].Name == "Tags") i = k;
        if (i >= 0) _navRoots.RemoveAt(i);
        else { i = _navRoots.Count - 1; while (i > 0 && _navRoots[i].Path != ExplorerTab.ThisPcPath) i--; }
        if (TagsNode() is { } t) _navRoots.Insert(i, t);
        if (Tab.Path.StartsWith(Tags.PlacePrefix)) Tab.Refresh();
    }

    /// <summary>Swaps in a fresh "Saved searches" node (just above This PC), leaving the rest of the tree as it is.</summary>
    private void RefreshSavedSearches()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(RefreshSavedSearches); return; }
        int i = -1;
        for (int k = 0; k < _navRoots.Count; k++) if (_navRoots[k].Path.Length == 0 && _navRoots[k].Name == "Saved searches") i = k;
        if (i >= 0) _navRoots.RemoveAt(i);
        else { i = _navRoots.Count - 1; while (i > 0 && _navRoots[i].Path != ExplorerTab.ThisPcPath) i--; }   // above Libraries / This PC
        if (SavedSearchesNode() is { } saved) _navRoots.Insert(i, saved);
    }

    // ------------------------------------------------------------------ narrow pane (dual pane, small window)

    private bool? _compact;

    /// <summary>Below 820 px the command bar drops its button labels (glyph and tooltip stay) and the search box narrows.</summary>
    private void ApplyCompact(double width)
    {
        bool c = width < 820;
        if (c == _compact) return;
        _compact = c;
        SearchCol.Width = new GridLength(c ? 170 : 280);
        foreach (var bar in new[] { CmdLeft, CmdRight })
            foreach (var b in bar.Children.OfType<Button>())
            {
                if (b.Content is not StackPanel sp || sp.Children.Count < 2 || sp.Children[0] is not TextBlock glyph || sp.Children[1] is not TextBlock label) continue;
                label.Visibility = c ? Visibility.Collapsed : Visibility.Visible;
                glyph.Margin = new Thickness(0, 0, c ? 0 : 8, 0);
                b.ToolTip ??= label.Text;
                if (System.Windows.Automation.AutomationProperties.GetName(b).Length == 0) System.Windows.Automation.AutomationProperties.SetName(b, label.Text);
            }
    }

    private void NavTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_suppressNav || e.NewValue is not NavNode n || n.IsHeader || n.Path.Length == 0) return;
        if (n.Path.StartsWith(SavedSearchPrefix))
        {
            // after the click has finished: shown during it, the Hub went behind this window again
            string q = n.Path[SavedSearchPrefix.Length..];
            Dispatcher.BeginInvoke(() => { UpdateNavSelection(); App.ShowHub(q); }, DispatcherPriority.ApplicationIdle);
            return;
        }
        if (!string.Equals(n.Path, Tab.Path, StringComparison.OrdinalIgnoreCase)) Tab.Navigate(n.Path);
    }

    private void UpdateNavSelection()
    {
        _suppressNav = true;
        try
        {
            var node = FindNode(_navRoots, Tab.Path);
            foreach (var n in AllNodes(_navRoots)) if (n.IsSelected && n != node) n.IsSelected = false;
            if (node != null) node.IsSelected = true;
        }
        finally { _suppressNav = false; }
    }

    private static NavNode? FindNode(IEnumerable<NavNode> nodes, string path)
    {
        foreach (var n in nodes)
        {
            if (string.Equals(n.Path, path, StringComparison.OrdinalIgnoreCase)) return n;
            var f = FindNode(n.Children, path);
            if (f != null) return f;
        }
        return null;
    }

    private static IEnumerable<NavNode> AllNodes(IEnumerable<NavNode> nodes)
    {
        foreach (var n in nodes) { yield return n; foreach (var c in AllNodes(n.Children)) yield return c; }
    }

    private void NavTree_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject d) return;
        var tvi = FindAncestor<TreeViewItem>(d);
        if (tvi?.DataContext is not NavNode n || n.Path.StartsWith("::") || n.Path.Length == 0) return;
        _suppressNav = true; n.IsSelected = true; _suppressNav = false;
        var item = FileItem.FromPath(n.Path);
        var menu = ContextMenuBuilder.Build(this, new[] { item }, Path.GetDirectoryName(n.Path), cmd => ExecuteFor(cmd, new[] { item }));
        menu.PlacementTarget = tvi; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint; menu.IsOpen = true;
        e.Handled = true;
    }

    private void NavTree_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.OriginalSource is DependencyObject d && FindAncestor<TreeViewItem>(d)?.DataContext is NavNode n && !n.Path.StartsWith("::") && n.Path.Length > 0
            && !FileOperations.TargetInsideSource((string[])e.Data.GetData(DataFormats.FileDrop), n.Path))
            e.Effects = FileOperations.DropEffect((string[])e.Data.GetData(DataFormats.FileDrop), n.Path, e.KeyStates);
        else if (VirtualTarget(e) != null) e.Effects = DragDropEffects.Copy;   // files with no path (a phone's, a browser's): written into the folder
        DropHighlight.Show(e.Effects == DragDropEffects.None ? null : FindAncestor<TreeViewItem>((DependencyObject)e.OriginalSource));
        e.Handled = true;
    }

    private void NavTree_DragLeave(object sender, DragEventArgs e) => DropHighlight.Show(null);

    private void NavTree_Drop(object sender, DragEventArgs e)
    {
        DropHighlight.Show(null);
        if (VirtualTarget(e) is { } vt) { SaveVirtual(e, vt); return; }
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || e.OriginalSource is not DependencyObject d || FindAncestor<TreeViewItem>(d)?.DataContext is not NavNode n || n.Path.StartsWith("::")) return;
        var files = (string[])e.Data.GetData(DataFormats.FileDrop);
        if (FileOperations.TargetInsideSource(files, n.Path)) return;
        OnFilesDropped(files, n.Path, FileOperations.DropMoves(files, n.Path, e.KeyStates));
        e.Handled = true;
    }

    // files dropped on a part of the address bar go into that folder, like Explorer: move on the same drive, else copy
    // (Ctrl copies); the part lights up while it would take the drop
    private static DragDropEffects CrumbDropEffect(object sender, DragEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string target || target.StartsWith("::") || !e.Data.GetDataPresent(DataFormats.FileDrop)
            || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files || FileOperations.TargetInsideSource(files, target)
            || files.All(f => string.Equals(Path.GetDirectoryName(f), target, StringComparison.OrdinalIgnoreCase)))   // already there
            return DragDropEffects.None;
        return FileOperations.DropEffect(files, target, e.KeyStates);
    }

    /// <summary>The real folder under the pointer when the drag carries files with no path (FileGroupDescriptorW: a
    /// phone's, a browser's, a mail attachment): the nav pane node's, or the address bar part's. Else null.</summary>
    private static string? VirtualTarget(DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) || !Core.Shell.VirtualDrop.Has(e.Data)) return null;
        string? target = e.OriginalSource is DependencyObject d && FindAncestor<TreeViewItem>(d)?.DataContext is NavNode n ? n.Path
                       : (e.Source as FrameworkElement)?.Tag as string;
        return target is { Length: > 0 } && !target.StartsWith("::") ? target : null;
    }

    /// <summary>Files dropped on this pane's tab (ExplorerWindow decided it takes them): into its folder, as on the address bar.</summary>
    public void DropOnTab(DragEventArgs e, bool move)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) OnFilesDropped(files, Tab.Path, move);
        else SaveVirtual(e, Tab.Path);
    }

    private void SaveVirtual(DragEventArgs e, string folder)
    {
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        int n = Core.Shell.VirtualDrop.Save(e.Data, folder);
        StatusText.Text = n > 0 ? $"Dropped {n:N0} into {folder}" : "Couldn't save the dropped items";   // a phone's files keep copying in the background
        if (string.Equals(Tab.Path, folder, StringComparison.OrdinalIgnoreCase)) Tab.Refresh();
    }

    private void Crumb_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = CrumbDropEffect(sender, e);
        if (e.Effects == DragDropEffects.None && (sender as FrameworkElement)?.Tag is string ct && !ct.StartsWith("::") && VirtualTarget(e) != null) e.Effects = DragDropEffects.Copy;
        DropHighlight.Show(e.Effects == DragDropEffects.None ? null : (Button)sender);
        e.Handled = true;
    }

    private void Crumb_DragLeave(object sender, DragEventArgs e) => DropHighlight.Show(null);

    private void Crumb_Drop(object sender, DragEventArgs e)
    {
        DropHighlight.Show(null);
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) && (sender as FrameworkElement)?.Tag is string ct && !ct.StartsWith("::") && Core.Shell.VirtualDrop.Has(e.Data)) { SaveVirtual(e, ct); return; }
        var effect = CrumbDropEffect(sender, e);
        if (effect == DragDropEffects.None) return;
        OnFilesDropped((string[])e.Data.GetData(DataFormats.FileDrop), (string)((Button)sender).Tag, effect == DragDropEffects.Move);
        e.Effects = effect;
        e.Handled = true;
    }

    private static T? FindAncestor<T>(DependencyObject d) where T : DependencyObject
    {
        while (d != null) { if (d is T t) return t; d = VisualTreeHelper.GetParent(d) ?? (d as FrameworkContentElement)?.Parent!; }
        return null;
    }

    // ------------------------------------------------------------------ list events

    private IntPtr Hwnd => Window.GetWindow(this) is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero;


    private void OnItemActivated(FileItem item)
    {
        if (item.FullPath.StartsWith(ExplorerTab.WpdPrefix, StringComparison.Ordinal))
        {
            if (item.IsDirectory)
            {
                if ((Keyboard.Modifiers == ModifierKeys.Control || AppSettings.Current.Explorer.OpenEachFolderInNewTab) && Window.GetWindow(this) is ExplorerWindow dw) dw.OpenTab(item.FullPath);
                else Tab.Navigate(item.FullPath, title: item.Name);
            }
            else OpenDeviceFile(item);
            return;
        }
        if (item.IsDirectory)
        {
            if ((Keyboard.Modifiers == ModifierKeys.Control || AppSettings.Current.Explorer.OpenEachFolderInNewTab) && Window.GetWindow(this) is ExplorerWindow ew) ew.OpenTab(item.FullPath);
            else Tab.Navigate(item.FullPath);
        }
        else if (item.InArchive) { if (ExtractOrSay(new[] { item }) is [var file]) ShellUtil.Open(file, Hwnd); }
        // pictures, videos and audio files open in FileHub's viewer (without mpv, its error state offers Install)
        else if (AppSettings.Current.Explorer.OpenMediaInFileHub && (PictureDecoder.Decodes(item.Extension) && (PictureDecoder.ViewerFirst(item.Extension) || DefaultApps.CurrentExe("." + item.Extension) == "") || MediaPane.IsVideo(item) || MediaPane.IsAudio(item)) && FileList.SelectedItems.Count <= 1)
        {
            if (DriveState.IsAsleep(item.FullPath)) WakeThen(new[] { item.FullPath }, $"view {item.Name}", () => { OpenInViewer(item); Media.ViewNow(); });
            else OpenInViewer(item);
        }
        else if (AppSettings.Current.Explorer.OpenZipAsFolder && ZipFolder.CanBrowse(item.FullPath) && !DriveState.IsAsleep(item.FullPath)) Tab.Navigate(item.FullPath);
        else WakeThen(new[] { item.FullPath }, $"open {item.Name}", () => ShellUtil.Open(item.FullPath, Hwnd));
    }

    private void OpenInViewer(FileItem item)
    {
        if (FileList.SelectedItem != item) FileList.SelectItem(item, scroll: false);
        SetViewerState(ViewerState.Full);
    }

    /// <summary>Opens a device file through its local copy (it isn't on disk), then hands it to its default app.</summary>
    private void OpenDeviceFile(FileItem item) => DeviceActions.Open(new[] { item }, FileList, s => StatusText.Text = s);


    private bool InBin => Tab.Path == RecycleBin.Path;
    private static List<BinItem> BinItems(IEnumerable<string> dataPaths) => dataPaths.Select(RecycleBin.ForDataPath).OfType<BinItem>().ToList();

    private void OnContextMenu(IReadOnlyList<FileItem> items, bool background)
    {
        var sel = background ? Array.Empty<FileItem>() : items;
        if (InBin)   // recycled items: Windows' file menu would act on the hidden $R copies, so the bin has its own
        {
            var bin = new ContextMenu();
            void Add(string header, string cmd, bool enabled = true) { var mi = new MenuItem { Header = header, IsEnabled = enabled }; mi.Click += (_, _) => ExecuteFor(cmd, sel); bin.Items.Add(mi); }
            if (sel.Count > 0) { Add("Restore", "restore"); Add("Delete for good", "delete"); bin.Items.Add(new Separator()); }
            Add("Restore all items", "restoreall"); Add("Empty Recycle Bin", "emptybin"); Add("Refresh", "refresh");
            bin.PlacementTarget = FileList; bin.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint; bin.IsOpen = true;
            return;
        }
        if (InZip)   // nothing here is on disk: Windows' menu and the file commands don't apply
        {
            var zm = new ContextMenu();
            void Add(string header, string cmd) { var mi = new MenuItem { Header = header }; mi.Click += (_, _) => ExecuteFor(cmd, sel); zm.Items.Add(mi); }
            if (sel.Count > 0) { Add("Open", "open"); Add("Copy", "copy"); }
            Add($"Extract {(sel.Count > 0 ? "selected" : "all")} to \"{ZipExtractFolderName()}\"", "zipextract");
            zm.Items.Add(new Separator());
            Add("Refresh", "refresh");
            zm.PlacementTarget = FileList; zm.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint; zm.IsOpen = true;
            return;
        }
        var menu = ContextMenuBuilder.Build(this, sel, Tab.IsVirtual && !Core.Shell.WpdService.IsWpd(Tab.Path) ? null : Tab.Path, cmd => ExecuteFor(cmd, sel), Tab.SortChoices, Tab.SortBy, Tab.SortDescending, Tab.GroupBy);
        menu.PlacementTarget = FileList; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint; menu.IsOpen = true;
    }

    /// <summary>Runs an action that reads or writes files; a sleeping drive is woken first, off the window's thread, with a note
    /// in the status bar, so the window never hangs while the disk spins up.</summary>
    private void WakeThen(IReadOnlyCollection<string> paths, string what, Action action)
    {
        string waking = DriveState.WhenAwake(paths, Dispatcher, () => { if (StatusText.Text.StartsWith("Waking")) StatusText.Text = ""; action(); });
        if (waking.Length > 0) StatusText.Text = $"Waking {waking} to {what}…";
    }

    private void OnRename(FileItem item, string newName) => OnRename(item, newName, woken: false);

    private void OnRename(FileItem item, string newName, bool woken)
    {
        if (item.InArchive) return;
        // once only: a drive still reported asleep after the wake just gets the rename (Windows spins it up itself)
        if (!woken && DriveState.IsAsleep(item.FullPath)) { WakeThen(new[] { item.FullPath }, "rename", () => OnRename(item, newName, woken: true)); return; }
        if (FileOperations.Rename(Hwnd, item.FullPath, newName))
        {
            string newPath = Path.Combine(Path.GetDirectoryName(item.FullPath) ?? "", newName);
            _pendingSelect = newPath;
            Tab.Refresh();
        }
    }

    private void OnFilesDropped(string[] files, string target, bool move)
    {
        if (ZipFolder.IsInside(target)) { StatusText.Text = "Adding files to a zip isn't supported."; return; }
        // after the drop returns, not inside it: the program the files came from (and its drag picture) stayed stuck in
        // its drag until a big copy or move finished
        Dispatcher.BeginInvoke(() =>
        {
            if (move) FileOperations.Move(Hwnd, files, target); else FileOperations.Copy(Hwnd, files, target);
            Tab.Refresh();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    public void Execute(string cmd) => ExecuteFor(cmd, FileList.SelectedItems);
    public IEnumerable<string> SelectedPaths => FileList.SelectedItems.Select(i => i.FullPath);

    /// <summary>
    /// "Set view for this folder and subfolders": writes the view into the folder's and every subfolder's own saved
    /// view, a one-time copy. Nothing is inherited afterwards, so changing a subfolder later only changes that folder,
    /// and folders created later start with the default view.
    /// </summary>
    private void SetViewForTree(string? root, ViewMode mode) =>
        SetForTree(root, fv => fv.View = mode, () => Tab.SetView(mode), ContextMenuBuilder.ViewModes.FirstOrDefault(v => v.Mode == mode).Label ?? mode.ToString());

    /// <summary>"Set group for this folder and subfolders": the same one-time copy, for the grouping ("" = none).</summary>
    private void SetGroupForTree(string? root, string key)
    {
        if (!FileGroups.IsKnown(key)) key = "";
        string label = key.Length == 0 ? "No grouping" : "Group by " + FileGroups.All.FirstOrDefault(g => g.Key == key).Label;
        SetForTree(root, fv => fv.GroupBy = key, () => Tab.SetGroupBy(key), label);
    }

    /// <summary>"Set sort for this folder and subfolders": the same one-time copy as the view, for the sort field and order.</summary>
    private void SetSortForTree(string? root, string key, bool desc)
    {
        string label = $"Sort by {Core.Search.SortFields.Label(key)} ({(desc ? "descending" : "ascending")})";
        string note = AppSettings.Current.Explorer.SortAllFolders ? " (one sort for all folders is on: it shows once that's off)" : "";
        SetForTree(root, fv => { fv.SortBy = key; fv.SortDescending = desc; }, () => Tab.SetSort(key, desc), label, note);
    }

    private void SetForTree(string? root, Action<FolderView> set, Action showHere, string label, string note = "")
    {
        if (root == null) return;
        bool phone = Core.Shell.WpdService.IsWpd(root);
        string prefix = root.TrimEnd('\\') + "\\";
        if (phone ? Tab.Path == root || Core.Shell.WpdService.IsUnder(Tab.Path, root)
                  : !Tab.IsVirtual && (string.Equals(Tab.Path.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || Tab.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            showHere();   // this tab is in the tree: show it now
        var ex = AppSettings.Current.Explorer;
        Task.Run(() =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var folders = new List<string> { root };
            // a phone's folders come from its kept listings (the phone index walks every one), saved under their stable keys
            if (phone) folders = folders.Concat(Core.Shell.WpdService.FoldersUnder(root)).Select(ExplorerTab.ViewKey).OfType<string>().Distinct().ToList();
            // a sleeping drive: the subfolders FileHub's index knows, so only FileHub's own data changes and the disk sleeps on
            else if (DriveState.IsAsleep(root)) folders.AddRange(IndexedSubfolders(root));
            else try { folders.AddRange(Directory.EnumerateDirectories(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })); }
            catch (Exception e) { Platform.Log.Warn($"Set view for subfolders of {root}: {e.Message}"); }
            try
            {
                App.Db.UpdateFolderViews(folders, json =>
                {
                    var fv = (json != null ? System.Text.Json.JsonSerializer.Deserialize<FolderView>(json) : null)
                             ?? new FolderView { SortBy = ex.DefaultSortBy, SortDescending = ex.DefaultSortDescending };   // its sort and columns stay as they were
                    set(fv);
                    return System.Text.Json.JsonSerializer.Serialize(fv);
                });
                Platform.Log.Info($"{label} set for {folders.Count:N0} folders under {root} in {sw.ElapsedMilliseconds} ms");
                Dispatcher.BeginInvoke(() => StatusText.Text = $"{label} set for {folders.Count:N0} folder{(folders.Count == 1 ? "" : "s")}{note}");
            }
            catch (Exception e) { Platform.Log.Warn($"Set view for subfolders of {root} failed: {e.Message}"); }
        });
    }

    /// <summary>Every subfolder under <paramref name="root"/> in the name index (junctions skipped, as the disk walk does).</summary>
    private static List<string> IndexedSubfolders(string root)
    {
        var index = App.Index.Index;
        var list = new List<string>();
        int top = index.FindDirectory(root);
        if (top < 0) return list;
        var stack = new Stack<int>(); stack.Push(top);
        while (stack.Count > 0)
            foreach (int id in index.Children(stack.Pop()))
            {
                ref var e = ref index[id];
                if (e.IsDeleted || !e.IsDirectory || (e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                list.Add(index.PathOf(id));
                stack.Push(id);
            }
        return list;
    }

    /// <summary>The folder "for this folder and subfolders" starts at: the one folder selected, else this folder (a phone's too).</summary>
    private string? TreeRoot(IReadOnlyList<FileItem> sel, string? folder)
        => sel.Count == 1 && sel[0].IsDirectory && !sel[0].IsVirtual ? sel[0].FullPath : folder ?? (Core.Shell.WpdService.IsWpd(Tab.Path) ? Tab.Path : null);

    private bool InZip => !Tab.IsVirtual && !Tab.IsSearch && (Tab.Items.Count > 0 ? Tab.Items[0].InArchive : ZipFolder.IsInside(Tab.Path));

    /// <summary>The folder "Extract to" makes beside the zip: the zip's name without .zip.</summary>
    private string ZipExtractFolderName() => ZipFolder.TrySplit(Tab.Path, out var zip, out _) ? Path.GetFileNameWithoutExtension(zip) : "";

    private string[]? ExtractOrSay(IReadOnlyList<FileItem> items)
    {
        try { return ZipFolder.Extract(items.Select(i => i.FullPath).ToList()); }
        catch (Exception e) { StatusText.Text = "Couldn't extract: " + e.Message; return null; }
    }

    /// <param name="woken">after a wake: runs once, never re-checking (a drive still reported asleep looped here)</param>
    private void ExecuteFor(string cmd, IReadOnlyList<FileItem> sel, bool woken = false)
    {
        if (sel.Any(i => i.IsDevice))   // a phone etc.: read-only; its files work through local copies (DeviceActions)
        {
            switch (cmd)
            {
                case "open": foreach (var i in sel.Take(10)) OnItemActivated(i); return;   // a folder opens in this tab
                case "newtab": if (sel[0].IsDirectory && Window.GetWindow(this) is ExplorerWindow tw) tw.OpenTab(sel[0].FullPath); return;
            }
            if (DeviceActions.Run(cmd, sel, FileList, s => StatusText.Text = s)) return;
        }
        var paths = sel.Where(i => !i.IsVirtual).Select(i => i.FullPath).ToList();
        string? folder = Tab.IsVirtual ? null : Tab.Path;
        // file actions on a sleeping drive: wake it first (the shell would otherwise hold the window while it spins up)
        if (!woken && cmd is "open" or "openwith" or "paste" or "pasteinto" or "delete" or "permanentdelete" or "properties" or "newfolder" or "newfile" or "showinexplorer" or "openterminal" or "undo"
            && (paths.Count > 0 ? paths : folder != null ? new List<string> { folder } : new()) is { Count: > 0 } touched && DriveState.AsleepDrives(touched).Length > 0
            && !(cmd == "open" && sel.All(i => i.IsDirectory)))
        {
            // Properties on a sleeping drive: FileHub's own window from the index; its button wakes the drive for Windows' window
            if (cmd == "properties")
            {
                var w = new UI.Tools.PropertiesWindow(touched, () => WakeThen(touched, "show properties", () => ExecuteFor(cmd, sel, woken: true))) { Owner = Window.GetWindow(this) };
                App.Present(w);
                return;
            }
            WakeThen(touched, cmd switch { "delete" or "permanentdelete" => "delete", "paste" or "pasteinto" => "paste", "properties" => "show properties", _ => cmd == "open" ? "open" : "run that" }, () => ExecuteFor(cmd, sel, woken: true));
            return;
        }
        if (InZip)
        {
            switch (cmd)
            {
                case "copy": if (sel.Count > 0 && ExtractOrSay(sel) is { Length: > 0 } copied) FileOperations.CopyToClipboard(copied, false); return;
                case "zipextract":
                    if (ZipFolder.TrySplit(Tab.Path, out var zip, out _) && ExtractOrSay(sel.Count > 0 ? sel : Tab.Items) is { Length: > 0 } all)
                    {
                        string dest = Path.Combine(Path.GetDirectoryName(zip)!, Path.GetFileNameWithoutExtension(zip));
                        Directory.CreateDirectory(dest);
                        if (FileOperations.Copy(Hwnd, all, dest) && Window.GetWindow(this) is ExplorerWindow w) w.OpenTab(dest);
                    }
                    return;
                case "cut" or "paste" or "pasteinto" or "delete" or "permanentdelete" or "rename" or "newfolder" or "newfile" or "properties"
                    or "openterminal" or "showinexplorer" or "openwith" or "copypath" or "undo":
                    return;
            }
        }
        switch (cmd)
        {
            case "open": foreach (var i in sel.Take(10)) OnItemActivated(i); break;
            case "openwith": if (paths.Count > 0) ShellUtil.OpenWith(paths[0], Hwnd); break;
            case "newtab": if (sel.Count > 0 && sel[0].IsDirectory && Window.GetWindow(this) is ExplorerWindow ew) ew.OpenTab(sel[0].FullPath); break;
            case "newwindow": if (sel.Count > 0 && sel[0].IsDirectory) App.ShowExplorer(sel[0].FullPath, newWindow: true); break;
            case "cut": if (paths.Count > 0) FileOperations.CopyToClipboard(paths, true); break;
            case "copy": if (paths.Count > 0) FileOperations.CopyToClipboard(paths, false); break;
            case "paste": if (folder != null && FileOperations.Paste(Hwnd, folder)) Tab.Refresh(); break;
            case "pasteinto": if (sel.Count == 1 && sel[0].IsDirectory && FileOperations.Paste(Hwnd, sel[0].FullPath)) Tab.Refresh(); break;
            case "delete" or "permanentdelete" when InBin: if (RecycleBin.DeleteForever(Hwnd, BinItems(paths))) Tab.Refresh(); break;   // already recycled: for good
            case "delete": if (paths.Count > 0 && FileOperations.Delete(Hwnd, paths)) Tab.Refresh(); break;
            case "permanentdelete": if (paths.Count > 0 && FileOperations.Delete(Hwnd, paths, true)) Tab.Refresh(); break;
            case "restore": if (RecycleBin.Restore(BinItems(paths)) > 0) Tab.Refresh(); break;
            case "restoreall": if (RecycleBin.Restore(RecycleBin.Items()) > 0 && InBin) Tab.Refresh(); break;
            case "emptybin": RecycleBin.Empty(Hwnd); if (InBin) Tab.Refresh(); break;
            case "recyclebin": Tab.Navigate(RecycleBin.Path); break;
            case "rename":
                if (sel.Count > 1 && !sel.Any(i => i.IsVirtual))
                {
                    var br = new BatchRenameWindow(paths) { Owner = Window.GetWindow(this) };
                    if (br.ShowDialog() == true && FileOperations.RenameMany(Hwnd, br.Plan)) Tab.Refresh();
                    FocusList();   // the dialog leaves the keyboard on the window: Ctrl+Z, arrows and Delete need the list
                }
                else FileList.BeginRename(sel.Count == 1 ? sel[0] : null);
                break;
            case "undo": if (ActionHistory.UndoLatest(Hwnd)) Tab.Refresh(); FocusList(); break;
            case "properties":
                if (paths.Count > 1 && Platform.ShellDrag.ShowProperties(paths)) break;   // several: Windows' one window with their totals
                if (paths.Count > 0) ShellUtil.ShowProperties(paths[0], Hwnd);
                else if (folder != null) ShellUtil.ShowProperties(folder, Hwnd);
                break;
            case "selectall": FileList.SelectAll(); break;
            case "importdevice": if (Core.Shell.WpdService.IsWpd(Tab.Path)) App.Present(new UI.Tools.ImportDeviceWindow(Core.Shell.WpdService.Parse(Tab.Path).Pnp)); break;
            case "refresh": Refresh(); break;
            case "back": Tab.Back(); break;
            case "forward": Tab.Forward(); break;
            case "up": Tab.Up(); break;
            case "newfolder":
                if (folder != null && FileOperations.NewFolder(folder) is { } nf) { _pendingSelect = nf; Tab.Refresh(); Dispatcher.BeginInvoke(() => FileList.BeginRename(FileList.SelectedItem), DispatcherPriority.ApplicationIdle); }
                break;
            case "newfile":
                if (folder != null && FileOperations.NewFile(folder) is { } nfile) { _pendingSelect = nfile; Tab.Refresh(); Dispatcher.BeginInvoke(() => FileList.BeginRename(FileList.SelectedItem), DispatcherPriority.ApplicationIdle); }
                break;
            case "copypath":
                FileOperations.CopyText(paths.Count > 0 ? string.Join(Environment.NewLine, paths.Select(p => "\"" + p + "\"")) : folder ?? "");
                break;
            case "showinexplorer": if (paths.Count > 0) ShellUtil.OpenInWindowsExplorer(paths[0]); break;
            case "openterminal":
            {
                string? dir = sel.Count == 1 && sel[0].IsDirectory ? sel[0].FullPath : paths.Count > 0 ? Path.GetDirectoryName(paths[0]) : folder;
                if (dir != null) ShellUtil.OpenTerminal(dir);
                break;
            }
            case "openhub":
            {
                string? dir = sel.Count == 1 && sel[0].IsDirectory ? sel[0].FullPath : folder;
                App.ShowHub(dir != null ? $"infolder:\"{dir}\" " : null);
                break;
            }
            case "collapsegroups": FileList.CollapseAll(); break;
            case "expandgroups": FileList.ExpandAll(); break;
            case "zoomin": ZoomView(1); break;
            case "zoomout": ZoomView(-1); break;
            default:
                if (cmd.StartsWith("view:") && Enum.TryParse<ViewMode>(cmd[5..], out var vm)) Tab.SetView(vm);
                else if (cmd.StartsWith("group:")) Tab.SetGroupBy(cmd[6..]);
                else if (cmd.StartsWith("viewtree:") && Enum.TryParse<ViewMode>(cmd[9..], out var tv))
                    SetViewForTree(TreeRoot(sel, folder), tv);
                else if (cmd.StartsWith("sorttree:"))
                    // the same start order as picking the sort here; the sort already shown keeps its order
                    SetSortForTree(TreeRoot(sel, folder), cmd[9..], string.Equals(Tab.SortBy, cmd[9..], StringComparison.OrdinalIgnoreCase) ? Tab.SortDescending : SortFields.StartDescending(cmd[9..]));
                else if (cmd.StartsWith("grouptree:"))
                    SetGroupForTree(TreeRoot(sel, folder), cmd[10..]);
                else if (cmd.StartsWith("sorttreedir:"))
                    SetSortForTree(TreeRoot(sel, folder), Tab.SortBy, cmd == "sorttreedir:desc");
                else if (cmd.StartsWith("sort:")) PickSort(cmd[5..]);
                else if (cmd == "sortdir:asc") Tab.SetSort(Tab.SortBy, false);
                else if (cmd == "sortdir:desc") Tab.SetSort(Tab.SortBy, true);
                else if (cmd == "sortscope:folder" || cmd == "sortscope:all") SetSortScope(cmd == "sortscope:all");
                else if (cmd == "sortreset") Tab.ResetSort();
                else if (cmd == "sortwindow") OpenSortWindow();
                break;
        }
    }

    private void ZoomView(int delta)
    {
        var order = new[] { ViewMode.Details, ViewMode.List, ViewMode.SmallIcons, ViewMode.MediumIcons, ViewMode.LargeIcons, ViewMode.ExtraLargeIcons };
        int i = Array.IndexOf(order, Tab.View);
        int n = Math.Clamp(i + delta, 0, order.Length - 1);
        if (n != i) Tab.SetView(order[n]);
    }

    public void PersistColumns()
    {
        if (FileList.ViewMode == ViewMode.Details && !Tab.IsSearch) Tab.SaveColumns(FileList.SnapshotColumns());
    }

    public void FocusList() => FileList.FocusList();
}
