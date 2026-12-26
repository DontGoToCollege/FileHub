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
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.Zero };   // next idle moment: only keys already waiting are lumped together
    private readonly ObservableCollection<NavNode> _navRoots = new();
    private bool _suppressNav;
    private string? _pendingSelect;
    private string? _renameAfterLoad;   // a new file or folder: its name box opens once the reload has listed it
    private List<string>? _pendingAlso;   // added to the selection once _pendingSelect is selected
    private double _navWidth = 220;

    private sealed record Crumb(string Name, string Path, bool HasNext);

    public ExplorerPane(ExplorerTab tab)
    {
        OpenLog.Lap("tab");
        InitializeComponent();
        OpenLog.Lap("pane");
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
        FileList.QuickPreview = OpenQuickPreview;

        Tab.PropertyChanged += Tab_PropertyChanged;
        Tab.Navigated += () => { Media.StopSlideshow(); CloseQuickPreview(keys: false); UpdateCrumbs(); UpdateNavSelection(); FileList.SetCollapsedGroups(CollapsedHere()); (Window.GetWindow(this) as ExplorerWindow)?.PaneNavigated(this); };
        IsVisibleChanged += (_, _) => { if (Tab.NamesLocked) Dispatcher.BeginInvoke(AskPassword); };
        Tab.SelectAfterLoad += (p, also) => { _pendingSelect = p; _pendingAlso = also?.ToList(); };

        BuildNavTree();
        NavTree.ItemsSource = _navRoots;
        OpenLog.Lap("navigation tree");
        UpdateCrumbs();
        ApplyTabState();
        OnIndexStatus();
        SyncIndexToggles();
        // tab switches unload/reload the pane: (re)subscribe on every Loaded so status and toggles stay live (and only there: a
        // spare window dropped before it was shown never unloads, so anything subscribed above would keep it in memory)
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
        Media.CloseRequested += CloseThisTile;
        Media.ExpandRequested += () => SetViewerState(ViewerState.Full);
        Media.Neighbor = MediaNeighbor;
        Media.ShowInFolderRequested += ShowInFolder;
        // a form saved as a new file beside this one: the list moves to it
        void SelectSaved(string path)
        {
            if (!Tab.IsSearch && string.Equals(System.IO.Path.GetDirectoryName(path)?.TrimEnd('\\'), Tab.Path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) && !FileList.SelectPath(path)) Tab.RequestSelect(path);
        }
        Media.PdfSavedAs += SelectSaved;
        Media.CropSaved += SelectSaved;
        Media.VideoMessage += a => { if (a.Length > 0) VideoAction(a[0]); };
        // a smaller window or dual pane: the Split pane gives way so the list keeps its room (the remembered width is kept)
        ContentGrid.SizeChanged += (_, _) => { if (_viewerState == ViewerState.Split && !_dragging && _settle == null) SetPaneWidth(ClampSplit(SplitWidth)); };
        Loaded += (_, _) => { UpdateNavSelection(); if (AppSettings.Current.Explorer.ShowPreviewPane && !IsTile && _viewerState == ViewerState.Closed) SetViewerState(ViewerState.Split, animate: false); if (!AppSettings.Current.Explorer.ShowNavigationPane) { NavToggle.IsChecked = false; ToggleNav(false); } };
        Unloaded += (_, _) => IndexingStatus.Unsubscribe(OnIndexStatus);
        _sleepTimer.Tick += (_, _) => RefreshDriveSleep();
        // only while on screen: the spare window's pane is loaded but hidden
        IsVisibleChanged += (_, _) => { if (IsVisible) { RefreshDriveSleep(); _sleepTimer.Start(); } else _sleepTimer.Stop(); };
        Unloaded += (_, _) => _sleepTimer.Stop();
    }

    private void OnIndexStatus()
    {
        Dispatcher.Post(() => IndexStatusText.Text = IndexingStatus.Compact);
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
                // rows of changed files are swapped one by one: the viewer is told once, about the result, not about the gap
                if (Tab.IsInPlaceUpdate) { _replacing = true; try { FileList.ReplaceItems(Tab.Items); } finally { _replacing = false; } } else FileList.Items = Tab.Items;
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
                if (!Tab.IsLoading && _renameAfterLoad is { } made)
                {
                    _renameAfterLoad = null;
                    if (FileList.SelectPath(made)) Dispatcher.BeginInvoke(() =>
                    {
                        if (App.TestMode) Log.Info("Test rename box for " + FileList.SelectedItem?.FullPath);   // a popup would land on the owner's screen
                        else FileList.BeginRename(FileList.SelectedItem);
                    }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                }
                break;
            case nameof(ExplorerTab.NamesLocked):
                if (Tab.NamesLocked) Dispatcher.BeginInvoke(AskPassword); break;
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
        if (Window.GetWindow(this) is ExplorerWindow w && w.ActivePane == this) w.UpdateTitle();
    }

    private bool _replacing;

    private void UpdateSelectionStatus()
    {
        if (_replacing) return;   // called again when the listing is in place
        var sel = FileList.SelectedItems;
        if (sel.Count == 0) { SelectionText.Text = ""; }
        else
        {
            long size = sel.Where(i => !i.IsDirectory).Sum(i => i.Size);
            SelectionText.Text = sel.Count == 1 ? $"1 item selected  {sel[0].SizeText}" : $"{sel.Count} items selected  {(size > 0 ? Core.Search.SizeRange.Format(size) : "")}";
        }
        if (FollowQuickPreview() || Media.Visibility != Visibility.Visible) return;
        MediaItem = sel.Count == 1 ? sel[0] : null;
        Media.Show(MediaItem);
        MediaItemChanged?.Invoke(this);
        if (IsTile) WatchGone();
    }

    /// <summary>What the media pane shows (the window's caption names it in Full window).</summary>
    public FileItem? MediaItem { get; private set; }
    public event Action<ExplorerPane>? MediaItemChanged;

    private ViewerState _beforeFull = ViewerState.Split;
    private readonly List<(double T, double X)> _dragSamples = new();

    // drives whose disk is spun down get a moon in the navigation pane; asked without waking them, off the window's thread
    private readonly DispatcherTimer _sleepTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    // ------------------------------------------------------------------ narrow pane (dual pane, small window)

    private bool? _compact;

    /// <summary>Below 820 px the command bar drops its button labels (glyph and tooltip stay) and the search box narrows.</summary>
    private void ApplyCompact(double width)
    {
        if (IsTile) { SearchCol.Width = new GridLength(Math.Clamp(width * 0.3, 60, 170)); return; }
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
}
