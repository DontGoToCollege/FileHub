using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.Platform;
using FileHub.UI.Common;

namespace FileHub.UI.Explorer;

/// <summary>State of one Explorer tab: location, listing, history, view/sort, and in-folder search.</summary>
public sealed partial class ExplorerTab : ObservableObject
{
    public const string HomePath = "::Home";
    public const string ThisPcPath = "::ThisPC";

    private string _path = HomePath;
    private string _title = "Home";
    private List<FileItem> _items = new();
    private int _sortVersion;
    private bool _isLoading;
    private string _status = "";
    private ViewMode _view = AppSettings.Current.Explorer.DefaultView;
    private string _sortBy = AppSettings.Current.Explorer.DefaultSortBy;
    private bool _sortDesc = AppSettings.Current.Explorer.DefaultSortDescending;
    private List<ColumnSpec> _columns = AppSettings.Current.Explorer.DefaultColumns.Select(c => new ColumnSpec { Key = c.Key, Width = c.Width }).ToList();
    private bool _isSearch;
    private string _searchText = "";
    private readonly List<string> _back = new(), _forward = new();
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _searchCts;
    private string? _shownSearch, _partialSearch;   // the search listed now; and it again while only its names are
    private bool _hasCustomView;

    public string Path { get => _path; private set { if (Set(ref _path, value)) { OnPropertyChanged(nameof(IsVirtual)); OnPropertyChanged(nameof(CanGoUp)); } } }
    public string Title { get => _title; private set => Set(ref _title, value); }
    public List<FileItem> Items { get => _items; private set => Set(ref _items, value); }
    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public ViewMode View { get => _view; private set => Set(ref _view, value); }
    public string SortBy { get => _sortBy; private set => Set(ref _sortBy, value); }
    public bool SortDescending { get => _sortDesc; private set => Set(ref _sortDesc, value); }
    private string _groupBy = "";
    /// <summary>Group by key (FileGroups), "" = no groups; kept per folder like the view.</summary>
    public string GroupBy { get => _groupBy; private set => Set(ref _groupBy, value); }
    public List<ColumnSpec> Columns { get => _columns; private set => Set(ref _columns, value); }
    public bool IsSearch { get => _isSearch; private set => Set(ref _isSearch, value); }
    public string SearchText { get => _searchText; set => Set(ref _searchText, value); }
    public bool IsVirtual => _path.StartsWith("::");

    /// <summary>The window's real title (taskbar, AutoHotkey): the folder's name, or its full path when that option is on.
    /// The window shows "FileHub x - " before it.</summary>
    public string WindowTitle => AppSettings.Current.Explorer.FullPathInTitle && !IsVirtual && !IsSearch ? _path : Title;
    public bool CanGoBack => _back.Count > 0;
    public bool CanGoForward => _forward.Count > 0;
    public bool CanGoUp => !IsVirtual || _path == ThisPcPath || WpdService.IsWpd(_path);

    public event Action? Navigated;
    public event Action<string, IReadOnlyList<string>?>? SelectAfterLoad;

    /// <summary>Asks the pane to select this path (and <paramref name="also"/> with it) once the current listing has loaded.</summary>
    public void RequestSelect(string path, IReadOnlyList<string>? also = null) => SelectAfterLoad?.Invoke(path, also);

    /// <param name="blank">Lists nothing until it's sent somewhere (the spare window's tab).</param>
    public ExplorerTab(string? path = null, bool blank = false) { if (!blank) Navigate(path ?? AppSettings.Current.Explorer.StartLocation, false); }

    // ------------------------------------------------------------------ navigation

    public void Navigate(string path, bool record = true, string? title = null)
    {
        path = Normalize(path);
        if (record && !string.Equals(path, _path, StringComparison.OrdinalIgnoreCase))
        {
            _back.Add(_path); _forward.Clear();
            if (_back.Count > 100) _back.RemoveAt(0);
        }
        Path = path;
        OpenSaveText.Remember(AppSettings.Current.Explorer.RecentFolders, path);
        Title = title ?? TitleFor(path);
        IsSearch = false; SearchText = "";
        _ = LoadAsync(navigating: true);
        OnPropertyChanged(nameof(CanGoBack)); OnPropertyChanged(nameof(CanGoForward));
        Navigated?.Invoke();
    }

    public void Back()
    {
        if (_back.Count == 0) return;
        var p = _back[^1]; _back.RemoveAt(_back.Count - 1);
        _forward.Add(_path);
        Navigate(p, false);
    }

    public void Forward()
    {
        if (_forward.Count == 0) return;
        var p = _forward[^1]; _forward.RemoveAt(_forward.Count - 1);
        _back.Add(_path);
        Navigate(p, false);
    }

    public void Up()
    {
        if (_path == ThisPcPath) { Navigate(HomePath); return; }
        if (WpdService.IsWpd(_path)) { Navigate(WpdService.Parent(_path) ?? ThisPcPath); return; }
        if (IsVirtual) return;
        if (NetworkPlaces.IsServer(_path)) { Navigate(NetworkPlaces.NetworkPath); return; }
        var parent = System.IO.Path.GetDirectoryName(_path.TrimEnd('\\'));
        if (parent == null && _path.StartsWith(@"\\")) parent = _path[..(_path.IndexOf('\\', 2) is > 2 and var k ? k : _path.Length)];   // a share's computer
        string child = _path;
        Navigate(parent ?? ThisPcPath);
        SelectAfterLoad?.Invoke(child, null);
    }

    public void Refresh()
    {
        if (IsSearch) { _ = SearchAsync(SearchText); return; }
        _ = LoadAsync(navigating: false);
    }

    public static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return HomePath;
        path = path.Trim();
        if (ShellPaths.IsThisPc(path)) return ThisPcPath;
        if (RecycleBin.IsBinName(path)) return RecycleBin.Path;
        if (ShellPaths.IsShellName(path) || path.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) path = ShellPaths.Resolve(path) ?? path;   // shell:Downloads in the address bar
        if (path.StartsWith("::")) return path;
        if (path.Length == 2 && path[1] == ':') path += "\\";
        try { path = System.IO.Path.GetFullPath(Environment.ExpandEnvironmentVariables(path)); } catch { }
        if (path.Length > 3) path = path.TrimEnd('\\');
        return path;
    }

    private static string TitleFor(string path) => path switch
    {
        HomePath => "Home",
        ThisPcPath => "This PC",
        RecycleBin.Path => "Recycle Bin",
        NetworkPlaces.NetworkPath => "Network",
        _ when path.StartsWith(Tags.PlacePrefix) => path[Tags.PlacePrefix.Length..] + " tag",
        _ when WpdService.IsWpd(path) => WpdService.NameOf(path),
        _ when NetworkPlaces.IsServer(path) => path[2..],
        _ => path.Length <= 3 ? DriveLabel(path) : System.IO.Path.GetFileName(path),
    };

    /// <summary>"Label (E:)". Remembered per drive, so the address bar and the drive lists never wait on a sleeping disk for it.</summary>
    public static string DriveLabel(string root)
    {
        lock (DriveCache) if (DriveCache.TryGetValue(root, out var c) && c.Label.Length > 0) return c.Label;
        if (DriveState.IsAsleep(root))
        {
            var rec = App.Index.Drives.Drives.FirstOrDefault(r => string.Equals(r.Letter.TrimEnd('\\', ':'), root.TrimEnd('\\', ':'), StringComparison.OrdinalIgnoreCase));
            return $"{(rec is { Label.Length: > 0 } ? rec.Label : "Local Disk")} ({root.TrimEnd('\\')})";
        }
        try
        {
            var d = new DriveInfo(root);
            string label = d.IsReady && !string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.VolumeLabel : d.DriveType == DriveType.Fixed ? "Local Disk" : d.DriveType.ToString();
            string text = $"{label} ({root.TrimEnd('\\')})";
            lock (DriveCache) DriveCache[root] = (text, DriveCache.TryGetValue(root, out var c) ? c.Space : null);
            return text;
        }
        catch { return root; }
    }

    // ------------------------------------------------------------------ loading

    private bool _namesLocked;
    /// <summary>The archive just opened needs a password to list it (never set by a reload, so the folder watcher asks nothing): the pane asks.</summary>
    public bool NamesLocked { get => _namesLocked; set { _namesLocked = value; OnPropertyChanged(nameof(NamesLocked)); } }

    /// <summary>True while <see cref="Items"/> is being replaced by a newer listing of the same folder (keep selection and scroll).</summary>
    public bool IsInPlaceUpdate { get; private set; }

    /// <summary>
    /// Loads the current folder in two layers, both off the UI thread:
    /// 1. (navigation only) the saved folder view plus an instant listing from the in-memory index;
    /// 2. the authoritative listing from disk, which replaces layer 1 in place only if something differs.
    /// Refresh skips layer 1 and updates the list in place.
    /// </summary>
    private async Task LoadAsync(bool navigating)
    {
        _loadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        IsLoading = true;
        string path = _path;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long quickMs = -1, viewMs = 0, listMs = 0, sortMs = 0, waitMs = 0;   // the index preview's parts, for the slow-load log line
        bool shownQuick = false, late = false;   // late: sorted without the details its sort needs, which the database was slow to give
        try
        {
            if (navigating)
            {
                var defaults = AppSettings.Current.Explorer;
                var (fv, quick) = await Task.Run(() =>
                {
                    var v = ReadFolderView(path);
                    viewMs = sw.ElapsedMilliseconds;
                    var q = IndexListing(path, cts.Token, trustEmpty: DriveState.IsAsleep(path));
                    listMs = sw.ElapsedMilliseconds;
                    if (q != null) late = !Prepare(q, v?.SortBy ?? defaults.DefaultSortBy, v?.SortDescending ?? defaults.DefaultSortDescending, hurry: true);
                    sortMs = sw.ElapsedMilliseconds;
                    return (v, q);
                }, cts.Token);
                if (cts.IsCancellationRequested) return;
                waitMs = sw.ElapsedMilliseconds;
                ApplyFolderView(fv);
                if (quick != null)
                {
                    Items = quick;
                    Status = $"{quick.Count:N0} items";
                    shownQuick = true;
                    quickMs = sw.ElapsedMilliseconds;
                    OpenLog.Mark("files listed");
                }
            }

            string sortBy = _sortBy; bool desc = _sortDesc;
            async Task SortAgain()   // now with the details, however long they take
            {
                var shown = _items; var sorted = shown.ToList();
                await Task.Run(() => SortList(sorted, sortBy, desc), cts.Token);
                if (!cts.IsCancellationRequested && ReferenceEquals(_items, shown) && _sortBy == sortBy && _sortDesc == desc) ShowInPlace(sorted);
            }
            // a sleeping hard drive is browsed from the index (kept current by the watchers): reading the folder would
            // wake the disk and hold the listing for seconds. Opening, copying… a file wakes it (ExplorerPane).
            if (!IsVirtual && DriveState.IsAsleep(path))
            {
                if (!shownQuick)
                {
                    var fromIndex = await Task.Run(() => { var l = IndexListing(path, cts.Token, trustEmpty: true); if (l != null) Prepare(l, sortBy, desc); return l; }, cts.Token);
                    if (cts.IsCancellationRequested) return;
                    if (fromIndex != null)
                    {
                        IsInPlaceUpdate = !navigating;
                        try { Items = fromIndex; } finally { IsInPlaceUpdate = false; }
                        shownQuick = true;
                    }
                }
                if (shownQuick)
                {
                    Status = $"{_items.Count:N0} items · {char.ToUpperInvariant(path[0])}: is asleep, listed from the index";
                    if (late) await SortAgain();
                    return;
                }
            }
            bool firstLate = late, inOrder = true, same = false;
            var before = _items;
            var items = await Task.Run(() =>
            {
                var l = Enumerate(path, cts.Token, refresh: !navigating); inOrder = Prepare(l, sortBy, desc, hurry: navigating);
                same = (shownQuick || !navigating) && SameListing(before, l);
                return l;
            }, cts.Token);
            if (cts.IsCancellationRequested) return;
            long diskMs = sw.ElapsedMilliseconds;
            // a reload that finds the same files (the folder watcher after FileHub's own delete) leaves the list alone
            if (!(same && ReferenceEquals(_items, before)) || firstLate && inOrder)
            {
                IsInPlaceUpdate = shownQuick || !navigating;
                try { Items = items; } finally { IsInPlaceUpdate = false; }
            }
            OpenLog.Mark("read from disk");
            Status = IsVirtual ? $"{items.Count} items" : $"{items.Count:N0} items";
            if (path == NetworkPlaces.NetworkPath && items.Count == 0) Status = @"No computers found (Windows' network discovery may be off). Type \\NAME in the address bar to open one.";
            WatchFolder(path);
            if (!inOrder) await SortAgain();
            if (diskMs > 400 || App.TestMode)
                Log.Info($"Slow folder load: {diskMs} ms for {items.Count:N0} items (index preview: {(shownQuick ? quickMs + " ms" : "none")}: view {viewMs}, list {listMs - viewMs}, sort {sortMs - listMs}, waiting for the window {waitMs - sortMs}, showing {quickMs - waitMs}) {path}");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested) { Items = new List<FileItem>(); Status = ex.Message; NamesLocked = navigating && ex is ZipPasswordException; }
        }
        finally { if (_loadCts == cts) IsLoading = false; }
    }

    /// <summary>Folder contents straight from the in-memory index (no disk access). Null when the folder is not indexed.</summary>
    private static List<FileItem>? IndexListing(string path, CancellationToken ct, bool trustEmpty = false)
    {
        // a phone folder: its kept listing (memory or device-folders.json) is the instant preview, like the index for a drive
        if (WpdService.IsWpd(path)) return WpdService.CachedListing(path)?.Select(FileItem.Wpd).ToList();
        if (path.StartsWith("::")) return null;
        try
        {
            var index = App.Index.Index;
            int dir = index.FindDirectory(path);
            if (dir < 0 || (index[dir].Attributes & FileAttributes.ReparsePoint) != 0) return null;   // junctions are not crawled
            var ex = AppSettings.Current.Explorer;
            var list = new List<FileItem>();
            foreach (int id in index.Children(dir))
            {
                ref var e = ref index[id];
                if (e.IsDeleted) continue;
                if (!ex.ShowHidden && (e.Attributes & FileAttributes.Hidden) != 0) continue;
                if (!ex.ShowSystem && (e.Attributes & FileAttributes.System) != 0) continue;
                list.Add(FileItem.FromEntry(index, id));
            }
            list.RemoveAll(i => CropFiles.IsTemp(i.FullPath));
            ct.ThrowIfCancellationRequested();
            return list.Count > 0 || trustEmpty ? list : null;   // empty or excluded: let the disk listing decide (unless the disk is asleep)
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { Log.Warn("Index listing failed for " + path + ": " + e.Message); return null; }
    }

    /// <summary>Sorts and pre-computes shell type names on the calling (background) thread so the UI thread only binds.</summary>
    private static bool Prepare(List<FileItem> items, string sortBy, bool desc, bool hurry = false)
    {
        foreach (var it in items) _ = it.TypeName;
        return SortList(items, sortBy, desc, hurry);
    }

    /// <summary>A newer listing of the same folder: the list keeps its selection, scroll place and groups.</summary>
    private void ShowInPlace(List<FileItem> items)
    {
        IsInPlaceUpdate = true;
        try { Items = items; } finally { IsInPlaceUpdate = false; }
    }

    private static bool SameFile(FileItem x, FileItem y) =>
        x.Size == y.Size && x.ModifiedUtc == y.ModifiedUtc && x.Attributes == y.Attributes && x.Subtitle == y.Subtitle && string.Equals(x.Name, y.Name, StringComparison.Ordinal);

    private static bool SameListing(List<FileItem> a, List<FileItem> b)
    {
        if (a.Count != b.Count) return false;
        var map = new Dictionary<string, FileItem>(a.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var x in a) map[x.FullPath] = x;
        foreach (var y in b)
        {
            if (!map.TryGetValue(y.FullPath, out var x) || !SameFile(x, y)) return false;
        }
        return true;
    }

    /// <param name="refresh">A reload (F5, the folder watcher) rather than a visit: a phone is asked again even when its
    /// kept listing is fresh.</param>
    private static List<FileItem> Enumerate(string path, CancellationToken ct, bool refresh = false)
    {
        var list = new List<FileItem>();
        if (path == HomePath)
        {
            // from the index when it has them, so a sleeping hard drive doesn't hold up Home
            var index = App.Index.Index;
            void AddFolder(string p)
            {
                if (list.Any(i => string.Equals(i.FullPath, p, StringComparison.OrdinalIgnoreCase))) return;
                int id = index.FindDirectory(p);
                if (id >= 0) list.Add(FileItem.FromEntry(index, id));
                else if (!DriveState.IsAsleep(p) && Directory.Exists(p)) list.Add(FileItem.FromInfo(new DirectoryInfo(p)));
            }
            foreach (var (name, p) in KnownFolders.UserFolders()) AddFolder(p);
            foreach (var p in AppSettings.Current.Explorer.QuickAccess) AddFolder(p);
            AddDrives(list, kinds: false);
            AddPortableDevices(list);
            return list;
        }
        if (WpdService.IsWpd(path)) return WpdService.ListFolder(path, refresh).Select(FileItem.Wpd).ToList();
        if (path == RecycleBin.Path) return RecycleBin.Items().Select(FileItem.FromBin).ToList();
        if (path.StartsWith(Tags.PlacePrefix))
        {
            // from the index (no disk reads: tagged files on a sleeping drive stay asleep); items no longer there are left out
            var index = App.Index.Index;
            foreach (var p in Tags.PathsWith(path[Tags.PlacePrefix.Length..]))
                if (!JustGone(p) && index.FindByPath(p) is var id and >= 0) list.Add(FileItem.FromEntry(index, id));
            return list;
        }
        if (path == NetworkPlaces.NetworkPath)
            return NetworkPlaces.Computers().Select(c => FileItem.Virtual(c.Name, c.Path, "Computer", glyph: "\uE7F8")).ToList();
        if (NetworkPlaces.IsServer(path)) return NetworkPlaces.Shares(path).Select(f => FileItem.FromInfo(new DirectoryInfo(f))).ToList();
        if (path == ThisPcPath)
        {
            AddDrives(list, kinds: true);
            AddPortableDevices(list);
            return list;
        }
        var ex = AppSettings.Current.Explorer;
        var skip = FileAttributes.None;
        if (!ex.ShowHidden) skip |= FileAttributes.Hidden;
        if (!ex.ShowSystem) skip |= FileAttributes.System;
        var options = new EnumerationOptions { AttributesToSkip = skip, IgnoreInaccessible = true, ReturnSpecialDirectories = false };
        var dir = new DirectoryInfo(path);
        if (!dir.Exists && ZipFolder.TrySplit(path, out var zip, out var inner)) return ZipFolder.List(zip, inner).Select(FileItem.FromZip).ToList();
        if (!dir.Exists) throw new DirectoryNotFoundException($"Folder not found: {path}");
        int n = 0;
        foreach (var info in dir.EnumerateFileSystemInfos("*", options))
        {
            list.Add(FileItem.FromInfo(info));
            if ((++n & 0x3FF) == 0) ct.ThrowIfCancellationRequested();
        }
        list.RemoveAll(i => CropFiles.IsTemp(i.FullPath));
        return list;
    }

    /// <summary>Virtual-path prefix for a portable device (MTP/WPD, e.g. an iPhone): "::WPD:&lt;pnp id&gt;".</summary>
    public const string WpdPrefix = WpdService.Prefix;

    private static void AddPortableDevices(List<FileItem> list)
    {
        try { foreach (var (id, name) in Core.Shell.PortableDevices.Phones()) list.Add(FileItem.Virtual(name, WpdPrefix + id, "Portable device", glyph: "")); }
        catch (Exception e) { Log.Warn("Portable devices: " + e.Message); }
        foreach (var it in list) if (it.FullPath.StartsWith(WpdPrefix, StringComparison.Ordinal)) Core.Shell.WpdService.CacheDeviceName(it.FullPath[WpdPrefix.Length..], it.Name);
    }

    /// <summary>A folder exists: from the index while its drive sleeps (no wake-up), else from the disk.</summary>
    public static bool FolderExists(string path) => DriveState.IsAsleep(path) ? App.Index.Index.FindDirectory(path) >= 0 : Directory.Exists(path);

    // ------------------------------------------------------------------ sorting / view

    private void SortItems(List<FileItem> items) => SortList(items, _sortBy, _sortDesc, hurry: true);   // on the window's thread

    /// <summary>Sorts the list. Some sorts need file details from the database: <paramref name="hurry"/> waits 150 ms for them at
    /// most (indexing can keep the disk busy for seconds) and then sorts without; false when that happened.</summary>
    private static bool SortList(List<FileItem> items, string sortBy, bool sortDesc, bool hurry = false)
    {
        bool inTime = true;
        Dictionary<string, TValue>? Details<TValue>(Func<List<string>, Dictionary<string, TValue>> read)
        {
            var files = items.Where(i => !i.IsDirectory && !i.IsVirtual).Select(i => i.FullPath).ToList();
            if (files.Count == 0) return null;
            if (!hurry) return read(files);
            var reading = Task.Run(() => read(files));
            return (inTime = reading.Wait(150)) ? reading.Result : null;
        }
        bool foldersFirst = AppSettings.Current.Explorer.FoldersFirst;
        int sign = sortDesc ? -1 : 1;
        // "Date" like Explorer's: when a photo was taken, otherwise when the item was last modified
        var taken = sortBy == "Date" ? Details(p => App.Db.GetDatesTaken(p)) : null;
        DateTime DateOf(FileItem i) => taken != null && taken.TryGetValue(i.FullPath, out var d) ? d : i.ModifiedUtc;
        // file details ("prop:Artist"…) come from the metadata index; files without one sort as empty
        var props = sortBy.StartsWith("prop:") ? Details(p => App.Db.GetPropValues(p, sortBy[5..])) : null;
        string PropOf(FileItem i) => props != null && props.TryGetValue(i.FullPath, out var v) ? v.Trim('‪', '‬', ' ') : "";
        Comparison<FileItem> cmp = sortBy switch
        {
            _ when props != null => (a, b) => SearchEngine.CompareNames(PropOf(a), PropOf(b)),
            "Date" => (a, b) => DateOf(a).CompareTo(DateOf(b)),
            "Modified" => (a, b) => a.ModifiedUtc.CompareTo(b.ModifiedUtc),
            "Created" => (a, b) => a.CreatedUtc.CompareTo(b.CreatedUtc),
            "Size" => (a, b) => a.Size.CompareTo(b.Size),
            "Type" => (a, b) => string.Compare(a.TypeName, b.TypeName, StringComparison.OrdinalIgnoreCase),
            "Extension" => (a, b) => string.Compare(a.Extension, b.Extension, StringComparison.OrdinalIgnoreCase),
            "Location" => (a, b) => string.Compare(a.Location, b.Location, StringComparison.OrdinalIgnoreCase),
            _ => (a, b) => SearchEngine.CompareNames(a.Name, b.Name),
        };
        items.Sort((a, b) =>
        {
            // This PC's sorts keep what they can't place (a phone, an unknown size) last in either order
            if (sortBy is "Drive" or "Space")
            {
                int c = sortBy == "Drive" ? DriveSpace.CompareLetters(a.FullPath, b.FullPath, sortDesc) : DriveSpace.CompareFree(a.Space, b.Space, sortDesc);
                return c != 0 ? c : SearchEngine.CompareNames(a.Name, b.Name);
            }
            if (foldersFirst && a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
            int r = cmp(a, b);
            if (r == 0) r = SearchEngine.CompareNames(a.Name, b.Name);
            return sign * r;
        });
        return inTime;
    }

    public void SetSort(string key, bool? descending = null)
    {
        bool pcSearch = _path == ThisPcPath && IsSearch;   // found files sort as files do, and that isn't kept as This PC's own sort
        if (descending == null && _path == ThisPcPath && !pcSearch && key == "Name") key = "Drive";   // This PC's Name header goes by letter
        if (descending == null) _sortDesc = string.Equals(key, _sortBy, StringComparison.OrdinalIgnoreCase) ? !_sortDesc : SortFields.StartDescending(key);   // a column header
        else _sortDesc = descending.Value;
        _sortBy = key;
        var ex = AppSettings.Current.Explorer;
        if (ex.SortAllFolders && _path != ThisPcPath && !SortFields.IsThisPcKey(key)) { ex.DefaultSortBy = key; ex.DefaultSortDescending = _sortDesc; AppSettings.Current.Save(); }
        OnPropertyChanged(nameof(SortBy)); OnPropertyChanged(nameof(SortDescending));
        // sorted off the window's thread (81,000 items: 0.3 s the window used to freeze for); a newer sort or a reload wins
        var source = _items; var items = source.ToList();
        string sortBy = _sortBy; bool desc = _sortDesc; int version = ++_sortVersion;
        Task.Run(() => SortList(items, sortBy, desc)).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully && version == _sortVersion && ReferenceEquals(_items, source)) Items = items;
        }, TaskScheduler.FromCurrentSynchronizationContext());
        if (!pcSearch) PersistView();
    }

    public void SetView(ViewMode mode) { View = mode; PersistView(); }

    public void SetGroupBy(string key) { GroupBy = UI.Common.FileGroups.IsKnown(key) ? key : ""; PersistView(); }

    private List<string>? _sortChoices;   // this folder's own Sort by list (null = the default list)

    /// <summary>The sorts Sort by shows here: the folder's own list, or the default list when there is none or one sort applies to all folders.</summary>
    public IReadOnlyCollection<string> SortChoices
    {
        get
        {
            var list = AppSettings.Current.Explorer.SortAllFolders || _sortChoices == null ? AppSettings.Current.Explorer.SortChoices : _sortChoices;
            return _path != ThisPcPath || IsSearch ? list : list.Where(k => !SortFields.IsThisPcKey(k)).Prepend("Drive").Append("Space").ToList();
        }
    }

    /// <summary>Sets which sorts Sort by shows, in order, for this folder or, with one sort for all folders, everywhere.</summary>
    public void SetSortChoices(List<string> list)
    {
        list.RemoveAll(SortFields.IsThisPcKey);
        if (list.Count == 0) return;
        var ex = AppSettings.Current.Explorer;
        if (ex.SortAllFolders) { ex.SortChoices = list; AppSettings.Current.Save(); }
        else { _sortChoices = list; PersistView(); }
    }

    /// <summary>This folder goes back to the default sort and the default Sort by list.</summary>
    public void ResetSort()
    {
        var ex = AppSettings.Current.Explorer;
        _sortChoices = null;
        if (_path == ThisPcPath) SetSort("Drive", false); else SetSort(ex.DefaultSortBy, ex.DefaultSortDescending);
    }

    public void SaveColumns(List<ColumnSpec> cols)
    {
        if (cols.Count == 0) return;
        _columns = cols;
        PersistView();
    }

    /// <summary>Where a folder's view is saved: its path, a phone folder's stable key, or null (other virtual places).</summary>
    public static string? ViewKey(string path) => path == ThisPcPath || !path.StartsWith("::") ? path : WpdService.IsWpd(path) ? WpdService.ViewKey(path) : null;

    private static FolderView? ReadFolderView(string path)
    {
        if (ViewKey(path) is not { } key) return null;
        try
        {
            var json = App.Db.GetFolderView(key);
            var fv = json != null ? JsonSerializer.Deserialize<FolderView>(json) : null;
            var ex = AppSettings.Current.Explorer;
            if (fv != null && ex.SortAllFolders && path != ThisPcPath) { fv.SortBy = ex.DefaultSortBy; fv.SortDescending = ex.DefaultSortDescending; }   // one sort for every folder
            return fv;
        }
        catch (Exception e) { Log.Warn("Folder view load failed: " + e.Message); return null; }
    }

    private void ApplyFolderView(FolderView? fv)
    {
        var ex = AppSettings.Current.Explorer;
        _hasCustomView = fv != null;
        View = fv?.View ?? ex.DefaultView;
        bool pc = _path == ThisPcPath;   // its own defaults: by drive letter, with the Space column
        _sortBy = fv?.SortBy ?? (pc ? "Drive" : ex.DefaultSortBy);
        _sortDesc = fv?.SortDescending ?? (!pc && ex.DefaultSortDescending);
        _sortChoices = fv?.SortChoices;
        GroupBy = fv?.GroupBy ?? "";
        var cols = fv != null && fv.Columns.Count > 0 ? fv.Columns
            : pc ? new List<ColumnSpec> { new() { Key = "Name", Width = 260 }, new() { Key = "Space", Width = 300 }, new() { Key = "Type", Width = 150 } }
            : ex.DefaultColumns.Select(c => new ColumnSpec { Key = c.Key, Width = c.Width }).ToList();
        // only raise Columns when they actually differ: rebuilding the grid columns re-templates every row
        if (_columns.Count != cols.Count || _columns.Zip(cols).Any(p => p.First.Key != p.Second.Key || Math.Abs(p.First.Width - p.Second.Width) > 0.5)) Columns = cols;
        OnPropertyChanged(nameof(SortBy)); OnPropertyChanged(nameof(SortDescending));
    }

    private void PersistView()
    {
        if (ViewKey(_path) is not { } path) return;
        var fv = new FolderView { View = _view, SortBy = _sortBy, SortDescending = _sortDesc, Columns = _columns, SortChoices = _sortChoices, GroupBy = _groupBy };
        Task.Run(() => { try { App.Db.SetFolderView(path, JsonSerializer.Serialize(fv)); } catch (Exception e) { Log.Warn("Folder view save failed: " + e.Message); } });
    }

    // ------------------------------------------------------------------ search

    public async Task SearchAsync(string text)
    {
        _searchCts?.Cancel();
        SearchText = text;
        if (string.IsNullOrWhiteSpace(text))
        {
            if (IsSearch) { IsSearch = false; await LoadAsync(navigating: true); }
            return;
        }
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        if (!IsSearch) _shownSearch = _partialSearch = null;
        IsSearch = true; IsLoading = true;
        var s = AppSettings.Current.Search;
        var options = new SearchOptions
        {
            MaxResults = s.MaxResults, RegexMode = s.RegexMode, MatchCase = s.MatchCase, WholeWord = s.WholeWord, MatchPath = s.MatchPath,
            // inside a phone folder the search is that folder's phone files; at Home/This PC everything, phones included
            ScopePath = WpdService.IsWpd(_path) || !IsVirtual ? _path : null, Sort = SortKey.None, IncludeContent = AppSettings.Current.Index.ContentIndexing,
        };
        string key = text + "\n" + options.ScopePath;
        void Show(SearchResult result, bool namesOnly)
        {
            if (cts.IsCancellationRequested || !IsSearch) return;
            var items = FileItem.FromSearch(result, SortKey.None, false);
            items.RemoveAll(i => JustGone(i.FullPath));   // the index hears of FileHub's own deletes a moment later
            // content searches keep the best-match order (like Explorer's search results by relevance);
            // picking a sort while searching still re-sorts them; name matches sort by the folder's sort, content matches stay after them
            if (!IsVirtual && !result.Ranked)
            {
                if (result.ContentFrom >= result.Ids.Length) SortItems(items);
                else { var names = items.GetRange(0, result.ContentFrom); SortItems(names); items.RemoveRange(0, names.Count); items.InsertRange(0, names); }
            }
            // the contents arrived under the names already listed: patched in, keeping selection, keys and scroll
            if (_partialSearch == key) ShowInPlace(FileItem.Reuse(_items, items));
            else if (_shownSearch == key) ShowInPlace(items);   // the same search again (after a delete)
            else Items = items;
            _shownSearch = key; _partialSearch = namesOnly ? key : null;
            if (namesOnly) { Status = $"{result.TotalMatches:N0} name matches · searching file contents…"; return; }
            Status = result.Truncated
                ? $"{result.TotalMatches:N0} results (showing {items.Count:N0}) · {result.Elapsed.TotalMilliseconds:F0} ms"
                : $"{result.TotalMatches:N0} results · {result.Elapsed.TotalMilliseconds:F0} ms";
            if (result.Device.Count > 0) Status += $" · {result.Device.Count:N0} on the phone";
            if (result.Error != null) Status += " · " + result.Error;
        }
        try
        {
            var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            // a reload of the list already shown (after a delete) waits for both parts, so content rows don't blink out
            Action<SearchResult>? namesFirst = _shownSearch == key ? null : names =>
            {
                if (names.Ids.Length + names.Device.Count > 0) ui.BeginInvoke(() => Show(names, true));
                else ui.BeginInvoke(() => { if (!cts.IsCancellationRequested) Status = "No name matches · searching file contents…"; });
            };
            var result = await Task.Run(() => App.Search.Search(text, options, cts.Token, namesFirst), cts.Token);
            Show(result, false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Status = "Search failed: " + ex.Message; }
        finally { if (_searchCts == cts) IsLoading = false; }
    }

    /// <summary>A new keystroke: the running search stops at once, both parts.</summary>
    public void CancelSearch() => _searchCts?.Cancel();

    /// <summary>This text's name matches are listed and its contents still coming: Enter needn't start it again.</summary>
    public bool AwaitingContents(string text) => _searchCts is { IsCancellationRequested: false } && IsSearch && text == SearchText && _partialSearch != null;

    public void CancelLoads() { _loadCts?.Cancel(); _searchCts?.Cancel(); _again?.Stop(); StopWatching(); }
}

/// <summary>Node of the navigation tree (left pane).</summary>
public sealed class NavNode : ObservableObject
{
    private bool _isExpanded, _isSelected, _loaded;
    private ImageSource? _icon;

    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public string? Glyph { get; init; }
    public bool IsHeader { get; init; }
    public ObservableCollection<NavNode> Children { get; } = new();
    public bool HasChildrenOnDisk { get; init; } = true;

    public ImageSource? Icon
    {
        get
        {
            if (_icon == null && Glyph == null && !Path.StartsWith("::"))
                // 40 px for the 18 DIP the tree shows: scaled down, never stretched, at any scale up to 200%
                _icon = App.Images.Request(Path, true, 40, false, 0, img => { _icon = img; OnPropertyChanged(nameof(Icon)); });
            return _icon;
        }
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set { if (Set(ref _isExpanded, value) && value) EnsureLoaded(); }
    }

    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    private bool _asleep;
    /// <summary>A drive whose disk is spun down: a moon beside it in the navigation pane (the pane refreshes it).</summary>
    public bool Asleep { get => _asleep; set => Set(ref _asleep, value); }

    public void AddPlaceholder() { if ((HasChildrenOnDisk && !Path.StartsWith("::")) || WpdService.IsWpd(Path)) Children.Add(new NavNode { Name = "…", Path = "", IsHeader = true, HasChildrenOnDisk = false }); }

    public void EnsureLoaded()
    {
        if (_loaded || Path.Length == 0 || (Path.StartsWith("::") && !WpdService.IsWpd(Path))) return;
        _loaded = true;
        string path = Path;
        if (WpdService.IsWpd(path))
        {
            Task.Run(() =>
            {
                var dirs = new List<NavNode>();
                try { foreach (var e in WpdService.ListFolder(path)) if (e.IsFolder) dirs.Add(new NavNode { Name = e.Name, Path = e.Path, Glyph = "" }); } catch { }
                dirs.Sort((a, b) => SearchEngine.CompareNames(a.Name, b.Name));
                App.Current.Dispatcher.BeginInvoke(() => { Children.Clear(); foreach (var d in dirs) { d.AddPlaceholder(); Children.Add(d); } });
            });
            return;
        }
        Task.Run(() =>
        {
            var dirs = new List<NavNode>();
            try
            {
                // a sleeping hard drive's folders from the index, so it stays asleep (awake drives read the disk: excluded folders aren't in the index)
                var index = App.Index.Index;
                int id = index.FindDirectory(path);
                if (id >= 0 && DriveState.IsAsleep(path) && (index[id].Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    bool hidden = AppSettings.Current.Explorer.ShowHidden;
                    foreach (int c in index.Children(id))
                    {
                        ref var e = ref index[c];
                        if (e.IsDeleted || !e.IsDirectory || (e.Attributes & FileAttributes.System) != 0 || !hidden && (e.Attributes & FileAttributes.Hidden) != 0) continue;
                        dirs.Add(new NavNode { Name = index.NameOf(c), Path = index.PathOf(c) });
                    }
                    dirs.Sort((a, b) => SearchEngine.CompareNames(a.Name, b.Name));
                    App.Current.Dispatcher.BeginInvoke(() => { Children.Clear(); foreach (var d in dirs) { d.AddPlaceholder(); Children.Add(d); } });
                    return;
                }
                var skip = FileAttributes.Hidden | FileAttributes.System;
                if (AppSettings.Current.Explorer.ShowHidden) skip &= ~FileAttributes.Hidden;
                foreach (var d in new DirectoryInfo(path).EnumerateDirectories("*", new EnumerationOptions { AttributesToSkip = skip, IgnoreInaccessible = true }))
                    dirs.Add(new NavNode { Name = d.Name, Path = d.FullName });
                dirs.Sort((a, b) => SearchEngine.CompareNames(a.Name, b.Name));
            }
            catch { }
            App.Current.Dispatcher.BeginInvoke(() =>
            {
                Children.Clear();
                foreach (var d in dirs) { d.AddPlaceholder(); Children.Add(d); }
            });
        });
    }

    public void Reload() { _loaded = false; if (_isExpanded) EnsureLoaded(); }
}
