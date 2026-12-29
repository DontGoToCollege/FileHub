using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.UI.Common;

namespace FileHub.UI.Hub;

public partial class SearchPage : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.Zero };   // next idle moment: only keys already waiting are lumped together
    private CancellationTokenSource? _cts;
    private string _typeFilter = "";
    private SortKey _sort = SortKey.None;
    private bool _desc;
    private List<(SortKey Key, bool Desc)> _thenBy = new();   // Advanced sort's levels after the first
    private bool _syncingSort;
    private readonly QueryBuilderWindow.State _builderState = new();
    private QueryBuilderWindow? _builder;
    private ViewMode _view = ViewMode.Details;

    public SearchPage()
    {
        InitializeComponent();
        var s = AppSettings.Current.Search;
        RegexToggle.IsChecked = s.RegexMode; CaseToggle.IsChecked = s.MatchCase; WordToggle.IsChecked = s.WholeWord; PathToggle.IsChecked = s.MatchPath;
        SortCombo.SelectedIndex = 0;
        _timer.Tick += (_, _) => { _timer.Stop(); RunSearch(); };
        Results.ShowLocationColumn = true;
        Results.Columns = new List<ColumnSpec> { new() { Key = "Name", Width = 320 }, new() { Key = "Location", Width = 380 }, new() { Key = "Size", Width = 90 }, new() { Key = "Modified", Width = 150 }, new() { Key = "Type", Width = 140 } };
        Results.EmptyMessage = "Type to search the whole index.";
        Results.ItemActivated += Open;
        Results.ContextMenuRequested += OnContextMenu;
        Results.SelectionChanged += OnSelection;
        Results.SortRequested += (key, _) => SetSort(key);
        Results.RenameCommitted += (item, name) => { if (!FileOperations.Rename(Hwnd, item.FullPath, name)) return; _ = Explorer.ExplorerTab.FilesTouched([Path.Combine(item.Location, name), item.FullPath]); RunSearch(); };
        Results.CommandRequested += Execute;
        App.Index.IndexChanged += () => Dispatcher.BeginInvoke(() => { if (SearchBox.Text.Length > 0) RunSearch(); });
        RunSearch();
    }

    private IntPtr Hwnd => Window.GetWindow(this) is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero;

    public void SetQuery(string q) { SearchBox.Text = q; SearchBox.CaretIndex = q.Length; }
    public void FocusSearch() { SearchBox.Focus(); SearchBox.SelectAll(); }
    public bool HandleEscape()
    {
        if (SearchBox.Text.Length > 0) { SearchBox.Text = ""; FocusSearch(); return true; }
        return false;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool has = SearchBox.Text.Length > 0;
        Hint.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        ClearBtn.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        _cts?.Cancel();
        _timer.Stop(); _timer.Start();
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { _timer.Stop(); Remember(); if (_partialKey == null || _cts?.IsCancellationRequested != false) RunSearch(); Results.FocusList(); e.Handled = true; }
        else if (e.Key == Key.System && e.SystemKey == Key.Down) { History_Click(HistoryBtn, e); e.Handled = true; }
        else if (e.Key == Key.Down) { Results.FocusList(); e.Handled = true; }
    }

    private void Clear_Click(object sender, RoutedEventArgs e) { SearchBox.Text = ""; FocusSearch(); }

    private void Option_Click(object sender, RoutedEventArgs e)
    {
        var s = AppSettings.Current.Search;
        s.RegexMode = RegexToggle.IsChecked == true; s.MatchCase = CaseToggle.IsChecked == true; s.WholeWord = WordToggle.IsChecked == true; s.MatchPath = PathToggle.IsChecked == true;
        RunSearch();
    }

    private void Chip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton tb) return;
        foreach (var child in Chips.Children.OfType<ToggleButton>()) child.IsChecked = child == tb;
        tb.IsChecked = true;
        _typeFilter = (string)tb.Tag;
        RunSearch();
    }

    private void Sort_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingSort) return;
        _thenBy.Clear(); SyncSortButton();
        var old = _sort;
        if (SortCombo.SelectedItem is ComboBoxItem ci && Enum.TryParse<SortKey>((string)ci.Tag, out var k)) _sort = k;
        if (sender == SortCombo && _sort != old) DescToggle.IsChecked = SortFields.StartDescending(_sort.ToString());
        _desc = DescToggle.IsChecked == true;
        Results.SetSort(_sort.ToString(), _desc);
        RunSearch();
    }

    private void SetSort(string key)
    {
        if (!Enum.TryParse<SortKey>(key, out var k)) return;
        _thenBy.Clear(); SyncSortButton();
        if (k == _sort) _desc = !_desc;
        else _desc = SortFields.StartDescending(key);
        DescToggle.IsChecked = _desc;
        _sort = k;
        for (int i = 0; i < SortCombo.Items.Count; i++) if (((ComboBoxItem)SortCombo.Items[i]).Tag is string t && t == key) { SortCombo.SelectedIndex = i; break; }
        Results.SetSort(key, _desc);
        RunSearch();
    }

    private void Builder_Click(object sender, RoutedEventArgs e)
    {
        if (_builder != null) { _builder.Activate(); return; }
        // a search typed by hand since the builder last wrote one: start over, keeping plain words as "Name contains" lines
        if (SearchBox.Text != _builderState.Built)
        {
            var fresh = new QueryBuilderWindow.State();
            string t = SearchBox.Text.Trim();
            if (t.Length > 0 && t.IndexOfAny(new[] { ':', '|', '!', '(', ')', '"', '*', '?', '\\' }) < 0) fresh.Groups[0].Conditions = t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => new QueryBuilderWindow.Condition { A = w }).ToList();
            fresh.Built = QueryBuilderWindow.Build(fresh);
            _builderState.Any = fresh.Any; _builderState.Groups = fresh.Groups; _builderState.Built = fresh.Built;
        }
        _builder = new QueryBuilderWindow(_builderState, q => SetQuery(q)) { Owner = Window.GetWindow(this), WindowStartupLocation = WindowStartupLocation.CenterOwner };
        _builder.ShowStatus(StatusText.Text);
        _builder.Closed += (_, _) => _builder = null;
        App.Present(_builder);
    }

    private void AdvancedSort_Click(object sender, RoutedEventArgs e)
    {
        SyncSortButton();   // the click flipped the toggle; it shows whether several levels are in use
        var columns = new[] { ("Name", "Name"), ("Folder (full path)", "Path"), ("Size", "Size"), ("Date modified", "Modified"),
            ("Date created", "Created"), ("Extension", "Extension"), ("Type (folders first)", "Type") };
        var levels = new[] { (_sort, _desc) }.Concat(_thenBy).Where(l => l.Item1 != SortKey.None).Select(l => new SortLevel(l.Item1.ToString(), l.Item2));
        var w = new AdvancedSortWindow(columns, levels, picked =>
        {
            var chosen = picked.Select(l => (Key: Enum.Parse<SortKey>(l.Key), l.Descending)).ToList();
            _sort = chosen.Count > 0 ? chosen[0].Key : SortKey.None;
            _desc = chosen.Count > 0 && chosen[0].Descending;
            _thenBy = chosen.Skip(1).ToList();
            _syncingSort = true;
            for (int i = 0; i < SortCombo.Items.Count; i++) if (((ComboBoxItem)SortCombo.Items[i]).Tag is string t && t == _sort.ToString()) { SortCombo.SelectedIndex = i; break; }
            DescToggle.IsChecked = _desc;
            _syncingSort = false;
            Results.SetSort(_sort.ToString(), _desc);
            SyncSortButton();
            RunSearch();
        }, "Clear sort", "Back to the usual order (best matches first)", new()) { Owner = Window.GetWindow(this), WindowStartupLocation = WindowStartupLocation.CenterOwner };
        App.Present(w);
    }

    private void SyncSortButton()
    {
        SortBtn.IsChecked = _thenBy.Count > 0;
        SortBtn.ToolTip = _thenBy.Count == 0 ? "Advanced sort: sort by one column, then by another"
            : "Sorted by " + string.Join(", then ", new[] { (_sort, _desc) }.Concat(_thenBy).Select(l => l.Item1 + (l.Item2 ? " (descending)" : "")));
    }

    private void View_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton tb) return;
        foreach (var t in new[] { ViewDetails, ViewMedium, ViewLarge, ViewXL }) t.IsChecked = t == tb;
        tb.IsChecked = true;
        _view = Enum.Parse<ViewMode>((string)tb.Tag);
        Results.ViewMode = _view;
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        bool on = PreviewToggle.IsChecked == true;
        Preview.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        PreviewCol.Width = on ? new GridLength(320) : new GridLength(0);
        if (on) Preview.Show(Results.SelectedItem);
    }

    private void OnSelection()
    {
        var sel = Results.SelectedItems;
        SelText.Text = sel.Count == 0 ? "" : sel.Count == 1 ? sel[0].FullPath : $"{sel.Count} selected";
        if (Preview.Visibility == Visibility.Visible) Preview.Show(sel.Count == 1 ? sel[0] : null);
    }

    private string? _shownKey, _partialKey;   // the search listed now; and it again while only its names are

    private void RunSearch()
    {
        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        string text = SearchBox.Text;
        var s = AppSettings.Current.Search;
        var options = new SearchOptions
        {
            MaxResults = s.MaxResults, RegexMode = s.RegexMode, MatchCase = s.MatchCase, WholeWord = s.WholeWord, MatchPath = s.MatchPath,
            TypeFilter = _typeFilter.Length > 0 ? _typeFilter : null, Sort = _sort, SortDescending = _desc,
            ThenBy = _thenBy.Count > 0 ? _thenBy.ToList() : null,
            IncludeContent = AppSettings.Current.Index.ContentIndexing,
        };
        Busy.Visibility = Visibility.Visible;
        string key = string.Join("\n", text, _typeFilter, _sort, _desc, string.Join(",", _thenBy));
        // names only: listed while the contents are still being searched
        void Show(SearchResult result, bool namesOnly)
        {
            var items = FileItem.FromSearch(result, options.Sort, options.SortDescending);   // drives and phone, in the search's order
            Dispatcher.BeginInvoke(() =>
            {
                if (cts.IsCancellationRequested) return;
                if (namesOnly && items.Count == 0) { StatusText.Text = "No name matches · searching file contents…"; _builder?.ShowStatus(StatusText.Text); return; }
                // contents arriving under the names already listed are patched in, keeping selection, keys and scroll
                if (_partialKey != key) Results.Items = items; else Results.ReplaceItems(FileItem.Reuse(Results.Items!, items));
                _shownKey = key; _partialKey = namesOnly ? key : null;
                if (!namesOnly) Busy.Visibility = Visibility.Collapsed;
                string status = namesOnly ? $"{result.TotalMatches:N0} name matches · searching file contents…" : result.Truncated
                    ? $"{result.TotalMatches:N0} matches (showing first {items.Count:N0}) · {result.Elapsed.TotalMilliseconds:F0} ms · {result.Index.LiveCount:N0} items indexed"
                    : $"{result.TotalMatches:N0} matches · {result.Elapsed.TotalMilliseconds:F0} ms · {result.Index.LiveCount:N0} items indexed";
                if (!namesOnly && result.Device.Count > 0) status += $" · {result.Device.Count:N0} on the phone";
                if (result.Error != null) status += "  ·  ⚠ " + result.Error;
                StatusText.Text = status;
                _builder?.ShowStatus(status);
            });
        }
        bool again = _shownKey == key;   // a reload of this list (after a delete) waits for both parts
        Task.Run(() =>
        {
            try
            {
                Show(App.Search.Search(text, options, cts.Token, again ? null : names => Show(names, true)), false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Dispatcher.BeginInvoke(() => { if (!cts.IsCancellationRequested) { Busy.Visibility = Visibility.Collapsed; StatusText.Text = "Search failed: " + ex.Message; _builder?.ShowStatus(StatusText.Text); } });
            }
        }, cts.Token);
    }

    private void Open(FileItem item)
    {
        Remember();
        if (item.IsDevice) { DeviceActions.Run("open", new[] { item }, Results, s => StatusText.Text = s); return; }   // a phone file: through a local copy
        if (item.IsDirectory) App.ShowExplorer(item.FullPath);
        else ShellUtil.Open(item.FullPath, Hwnd);
    }

    internal void TestContextMenu() { if (Results.SelectedItems.Count > 0) OnContextMenu(Results.SelectedItems, false); }

    private void OnContextMenu(IReadOnlyList<FileItem> items, bool background)
    {
        if (background) return;
        var menu = ContextMenuBuilder.Build(this, items, null, cmd => ExecuteFor(cmd, items));
        var first = new MenuItem { Header = "Open containing folder", InputGestureText = FileHub.Core.Settings.Shortcuts.Get("openfolder") };
        first.Click += (_, _) => ExecuteFor("openfolder", items);
        menu.Items.Insert(1, first);
        menu.PlacementTarget = Results; menu.Placement = PlacementMode.MousePoint; menu.IsOpen = true;
    }

    private void Execute(string cmd) => ExecuteFor(cmd, Results.SelectedItems);

    private void ExecuteFor(string cmd, IReadOnlyList<FileItem> sel)
    {
        // phone results: read-only, not on disk (open, copy… through local copies)
        if (cmd == "open" && sel.Any(i => i.IsDevice)) Remember();
        if (DeviceActions.Run(cmd, sel, Results, s => StatusText.Text = s)) return;
        var paths = sel.Select(i => i.FullPath).ToList();
        switch (cmd)
        {
            case "open": foreach (var i in sel.Take(10)) Open(i); break;
            case "openfolder": if (sel.Count > 0) App.ShowExplorer(sel[0].IsDirectory ? sel[0].FullPath : Path.GetDirectoryName(sel[0].FullPath), selectPath: sel[0].FullPath); break;
            case "openwith": if (paths.Count > 0) ShellUtil.OpenWith(paths[0], Hwnd); break;
            case "newtab": if (sel.Count > 0) App.ShowExplorer(sel[0].FullPath); break;
            case "newwindow": if (sel.Count > 0) App.ShowExplorer(sel[0].FullPath, newWindow: true); break;
            case "cut": if (paths.Count > 0) FileOperations.CopyToClipboard(paths, true); break;
            case "copy": if (paths.Count > 0) FileOperations.CopyToClipboard(paths, false); break;
            case "pasteinto": if (sel.Count == 1 && sel[0].IsDirectory) FileOperations.Paste(Hwnd, sel[0].FullPath); break;
            case "delete": if (paths.Count > 0 && (FileOperations.Delete(Hwnd, paths) || paths.Any(p => !Path.Exists(p)))) { _ = Explorer.ExplorerTab.FilesTouched(paths); RunSearch(); } break;
            case "permanentdelete": if (paths.Count > 0 && (FileOperations.Delete(Hwnd, paths, true) || paths.Any(p => !Path.Exists(p)))) { _ = Explorer.ExplorerTab.FilesTouched(paths); RunSearch(); } break;
            case "rename": Results.BeginRename(sel.Count == 1 ? sel[0] : null); break;
            case "properties": if (paths.Count > 0) ShellUtil.ShowProperties(paths[0], Hwnd); break;
            case "selectall": Results.SelectAll(); break;
            case "refresh": RunSearch(); break;
            case "copypath": if (paths.Count > 0) FileOperations.CopyText(string.Join(Environment.NewLine, paths.Select(p => "\"" + p + "\""))); break;
            case "showinexplorer": if (paths.Count > 0) ShellUtil.OpenInWindowsExplorer(paths[0]); break;
            case "openterminal": if (paths.Count > 0) ShellUtil.OpenTerminal(sel[0].IsDirectory ? paths[0] : Path.GetDirectoryName(paths[0]) ?? paths[0]); break;
            case "openhub": if (sel.Count > 0 && sel[0].IsDirectory) SetQuery($"infolder:\"{sel[0].FullPath}\" "); break;
            case "zoomin": ZoomView(1); break;
            case "zoomout": ZoomView(-1); break;
            case "up": case "back": case "forward": break;
        }
    }

    // ------------------------------------------------------------------ history, saved searches

    /// <summary>The current query (with its type chip) as one query string, so it can be saved or run from anywhere.</summary>
    private string CurrentQuery()
    {
        string q = SearchBox.Text.Trim();
        return _typeFilter.Length > 0 && !q.Contains("type:", StringComparison.OrdinalIgnoreCase) ? (q + " type:" + _typeFilter).Trim() : q;
    }

    private void Remember()
    {
        string q = CurrentQuery();
        if (q.Length == 0) return;
        var h = AppSettings.Current.Search.History;
        h.RemoveAll(x => string.Equals(x, q, StringComparison.OrdinalIgnoreCase));
        h.Insert(0, q);
        if (h.Count > 25) h.RemoveRange(25, h.Count - 25);
        AppSettings.Current.Save();
    }

    private void RunQuery(string q)
    {
        foreach (var child in Chips.Children.OfType<ToggleButton>()) child.IsChecked = (string)child.Tag == "";
        _typeFilter = "";
        SetQuery(q); _timer.Stop(); Remember(); RunSearch(); FocusSearch();
    }

    private void History_Click(object sender, RoutedEventArgs e)
    {
        var s = AppSettings.Current.Search;
        var menu = new ContextMenu();
        MenuItem Item(string header, Action click, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => click();
            return mi;
        }
        menu.Items.Add(Item("Save this search…", SaveSearch, CurrentQuery().Length > 0));
        if (s.Saved.Count > 0)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = "Saved searches", IsEnabled = false });
            foreach (var sv in s.Saved.ToList()) menu.Items.Add(Item("  " + sv.Name.Replace("_", "__"), () => RunQuery(sv.Query)).Id("#saved"));
            var remove = new MenuItem { Header = "Remove a saved search" };
            foreach (var sv in s.Saved.ToList()) remove.Items.Add(Item(sv.Name.Replace("_", "__"), () => { s.Saved.Remove(sv); AppSettings.Current.Save(); App.NotifySavedSearchesChanged(); }).Id("#saved"));
            menu.Items.Add(remove);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = s.History.Count > 0 ? "Recent searches" : "No recent searches yet", IsEnabled = false });
        foreach (var q in s.History.ToList()) menu.Items.Add(Item("  " + q.Replace("_", "__"), () => RunQuery(q)).Id("#recent"));
        if (s.History.Count > 0) menu.Items.Add(Item("Clear recent searches", () => { s.History.Clear(); AppSettings.Current.Save(); }));
        menu.PlacementTarget = HistoryBtn; menu.Placement = PlacementMode.Bottom; menu.IsOpen = true;
    }

    private void SaveSearch()
    {
        string q = CurrentQuery();
        var s = AppSettings.Current.Search;
        if (TextPrompt.Ask(this, "Save search", "Name for this search (" + q + "):", SearchBox.Text.Trim()) is not { } name) return;
        s.Saved.RemoveAll(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        s.Saved.Add(new SavedSearch { Name = name, Query = q });
        Remember();
        App.NotifySavedSearchesChanged();
    }

    // ------------------------------------------------------------------ duplicates, export

    private void Tools_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        void Add(string header, Action click, bool enabled = true) { var mi = new MenuItem { Header = header, IsEnabled = enabled }; mi.Click += (_, _) => click(); menu.Items.Add(mi); }
        string scope = SearchBox.Text.Trim().Length > 0 || _typeFilter.Length > 0 ? "these matches" : "the whole index";
        Add($"Find duplicates in {scope}: same name and size", () => FindDuplicates(false));
        Add($"Find duplicates in {scope}: same size and content (slower)", () => FindDuplicates(true));
        menu.Items.Add(new Separator());
        bool any = Results.Items is { Count: > 0 };
        Add("Copy the paths of all results", () => FileOperations.CopyText(string.Join(Environment.NewLine, Results.Items!.Select(i => i.FullPath))), any);
        Add("Save results as CSV…", SaveCsv, any);
        menu.PlacementTarget = ToolsBtn; menu.Placement = PlacementMode.Bottom; menu.IsOpen = true;
    }

    private void SaveCsv()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "CSV file (*.csv)|*.csv", FileName = "FileHub results.csv" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        static string Q(string v) => "\"" + v.Replace("\"", "\"\"") + "\"";
        var sb = new System.Text.StringBuilder("Name,Folder,Size,Modified,Type\r\n");
        foreach (var i in Results.Items!)
            sb.Append(Q(i.Name)).Append(',').Append(Q(i.Location)).Append(',').Append(i.Size).Append(',')
              .Append(i.ModifiedUtc == default ? "" : i.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")).Append(',').Append(Q(i.TypeName)).Append("\r\n");
        try { File.WriteAllText(dlg.FileName, sb.ToString(), new System.Text.UTF8Encoding(true)); StatusText.Text = $"Saved {Results.Items!.Count:N0} rows to {dlg.FileName}"; }
        catch (Exception ex) { StatusText.Text = "Could not save: " + ex.Message; }
    }

    /// <summary>Duplicate files among the current query's matches (all of them, not just the shown page), biggest waste first.</summary>
    private void FindDuplicates(bool byContent)
    {
        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        string text = SearchBox.Text;
        var s = AppSettings.Current.Search;
        var options = new SearchOptions
        {
            MaxResults = int.MaxValue, RegexMode = s.RegexMode, MatchCase = s.MatchCase, WholeWord = s.WholeWord, MatchPath = s.MatchPath,
            TypeFilter = _typeFilter.Length > 0 ? _typeFilter : null,
        };
        Busy.Visibility = Visibility.Visible;
        StatusText.Text = "Finding duplicates…";
        int maxRows = s.MaxResults;
        Task.Run(() =>
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var result = App.Search.Search(text, options, cts.Token);
                var index = result.Index;
                var groups = new Dictionary<(string, long), List<int>>();
                foreach (int id in result.Ids)
                {
                    ref var e = ref index[id];
                    if (e.IsDeleted || e.IsDirectory || e.Size <= 0) continue;
                    var key = (byContent ? "" : index.NameOf(id).ToLowerInvariant(), e.Size);
                    if (!groups.TryGetValue(key, out var l)) groups[key] = l = new List<int>(2);
                    l.Add(id);
                }
                var dupes = groups.Values.Where(g => g.Count > 1).ToList();
                if (byContent)
                {
                    int total = dupes.Sum(g => g.Count), done = 0;
                    long lastReport = 0;
                    var byHash = new List<List<int>>();
                    // split a group by the hash of up to `bytes` bytes of each file; keeps only subgroups that still match
                    List<List<int>> Split(List<int> g, long bytes)
                    {
                        var hashed = new Dictionary<string, List<int>>();
                        foreach (int id in g)
                        {
                            cts.Token.ThrowIfCancellationRequested();
                            string? h = HashFile(index.PathOf(id), bytes);
                            if (h != null) { if (!hashed.TryGetValue(h, out var l)) hashed[h] = l = new List<int>(2); l.Add(id); }
                        }
                        return hashed.Values.Where(l => l.Count > 1).ToList();
                    }
                    foreach (var g in dupes)
                    {
                        // first 64 KB tells most same-size files apart; only files that still match are read whole
                        foreach (var sub in Split(g, PartialHashBytes))
                            byHash.AddRange(index[sub[0]].Size <= PartialHashBytes ? [sub] : Split(sub, long.MaxValue));
                        done += g.Count;
                        if (sw.ElapsedMilliseconds - lastReport > 250)
                        {
                            lastReport = sw.ElapsedMilliseconds;
                            int d = done;
                            Dispatcher.BeginInvoke(() => { if (!cts.IsCancellationRequested) StatusText.Text = $"Comparing contents: {d:N0} of {total:N0} files…"; });
                        }
                    }
                    dupes = byHash;
                }
                dupes.Sort((a, b) => ((b.Count - 1) * index[b[0]].Size).CompareTo((a.Count - 1) * index[a[0]].Size));
                var items = new List<FileItem>();
                long wasted = 0; int files = 0;
                foreach (var g in dupes)
                {
                    wasted += (g.Count - 1) * index[g[0]].Size; files += g.Count;
                    if (items.Count < maxRows) foreach (int id in g) items.Add(FileItem.FromEntry(index, id));
                }
                foreach (var it in items) _ = it.TypeName;
                Dispatcher.BeginInvoke(() =>
                {
                    if (cts.IsCancellationRequested) return;
                    Results.Items = items;
                    _shownKey = _partialKey = null;
                    Busy.Visibility = Visibility.Collapsed;
                    StatusText.Text = dupes.Count == 0 ? "No duplicates found."
                        : $"{dupes.Count:N0} {(dupes.Count == 1 ? "group" : "groups")} of duplicates, {files:N0} files, {SizeRange.Format(wasted)} could be freed"
                          + (items.Count < files ? $" (showing the first {items.Count:N0} files)" : "") + $" · {sw.Elapsed.TotalSeconds:F1} s";
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Dispatcher.BeginInvoke(() => { if (!cts.IsCancellationRequested) { Busy.Visibility = Visibility.Collapsed; StatusText.Text = "Duplicate search failed: " + ex.Message; } });
            }
        }, cts.Token);
    }

    private const long PartialHashBytes = 1 << 16;

    /// <summary>SHA-256 of the first <paramref name="bytes"/> bytes of a file (long.MaxValue: the whole file).</summary>
    private static string? HashFile(string path, long bytes)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, bytes == long.MaxValue ? FileOptions.SequentialScan : FileOptions.None);
            if (bytes == long.MaxValue) return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(f));
            var buf = new byte[(int)Math.Min(bytes, f.Length)];
            f.ReadExactly(buf);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(buf));
        }
        catch { return null; }   // locked or gone: left out
    }

    private void ZoomView(int delta)
    {
        var order = new[] { ViewDetails, ViewMedium, ViewLarge, ViewXL };
        int i = Array.FindIndex(order, t => t.IsChecked == true);
        int n = Math.Clamp(i + delta, 0, order.Length - 1);
        if (n != i) View_Click(order[n], new RoutedEventArgs());
    }

    /// <summary>The "openfolder" key, from anywhere on the page; false with no result selected.</summary>
    internal bool OpenResultFolder()
    {
        if (!IsKeyboardFocusWithin || Results.SelectedItem == null) return false;
        Execute("openfolder");
        return true;
    }
}
