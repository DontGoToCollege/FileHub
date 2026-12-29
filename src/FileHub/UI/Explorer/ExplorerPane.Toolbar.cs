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

/// <summary>The Explorer pane's toolbar, address bar, search box and command bar (menus, sort, view, history).</summary>
public partial class ExplorerPane
{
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

    internal void NavigateText(string text)
    {
        if (text.Length == 0) return;
        if (text.Equals("Home", StringComparison.OrdinalIgnoreCase)) { Tab.Navigate(ExplorerTab.HomePath); return; }
        if (text.Equals("This PC", StringComparison.OrdinalIgnoreCase)) { Tab.Navigate(ExplorerTab.ThisPcPath); return; }
        if (text.Equals("Network", StringComparison.OrdinalIgnoreCase)) { Tab.Navigate(NetworkPlaces.NetworkPath); return; }
        string? open = Tab.IsVirtual || Tab.IsSearch || InZip ? null : Tab.Path;
        var (kind, target, args) = AddressBar.Read(text, open,
            p => ExplorerTab.FolderExists(p) || NetworkPlaces.IsServer(p.TrimEnd('\\')) || ZipFolder.IsInside(p),
            (p, here) => here && DriveState.IsAsleep(p) ? App.Index.Index.FindByPath(p) >= 0 : File.Exists(p));
        switch (kind)
        {
            case AddressBar.Kind.Folder: Tab.Navigate(target); FileList.FocusList(); break;
            case AddressBar.Kind.File: ShellUtil.Open(target, Hwnd); break;
            case AddressBar.Kind.ProgramHere:
                FileList.SelectPath(target);
                StatusText.Text = $"\"{Path.GetFileName(target)}\" is a program in this folder: press Enter on it to run it.";
                break;
            case AddressBar.Kind.Address:
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); }
                catch { CantFind(text); }
                break;
            case AddressBar.Kind.Command: StartProgram(text, target, args, open); break;
        }
    }

    /// <summary>A program typed in the address bar, started in the open folder (a virtual one: the user's own folder). Looked up off the
    /// window's thread: a folder on PATH may be on a network drive that doesn't answer.</summary>
    private async void StartProgram(string text, string word, string args, string? open)
    {
        if (await Task.Run(() => AddressBar.FindProgram(word)) is not { } program) { CantFind(text); return; }
        string folder = open ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        WakeThen([folder], $"start {word}", () => Task.Run(() =>
        {
            try { AddressBar.Start(program, args, folder); }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223) { }   // the person said no to Windows' question
            catch (Exception e) { Log.Warn($"Address bar: {program}: {e.Message}"); Dispatcher.BeginInvoke(() => StatusText.Text = $"Couldn't start {word}: {e.Message}"); }
        }));
    }

    private void CantFind(string text)
    {
        if (App.TestMode) Log.Info($"Test message: Windows can't find '{text}'.");
        else MessageBox.Show(Window.GetWindow(this), $"Windows can't find '{text}'.", "FileHub", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public void FocusSearch() { SearchBox.Focus(); SearchBox.SelectAll(); }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool has = SearchBox.Text.Length > 0;
        SearchHint.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        ClearSearchBtn.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        Tab.CancelSearch();
        _searchTimer.Stop(); _searchTimer.Start();
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { SearchBox.Text = ""; FileList.FocusList(); e.Handled = true; }
        else if (e.Key == Key.Enter) { _searchTimer.Stop(); if (!Tab.AwaitingContents(SearchBox.Text)) _ = Tab.SearchAsync(SearchBox.Text); FileList.FocusList(); e.Handled = true; }
        else if (e.Key == Key.Down) { FileList.FocusList(); e.Handled = true; }
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e) { SearchBox.Text = ""; FileList.FocusList(); }

    // ------------------------------------------------------------------ command bar

    private void Cmd_Click(object sender, RoutedEventArgs e) { if (sender is FrameworkElement f && f.Tag is string cmd) Execute(cmd); }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var f = new MenuItem { Header = "Folder", InputGestureText = Shortcuts.Get("newfolder") }.Id("newfolder"); f.Click += (_, _) => Execute("newfolder"); menu.Items.Add(f);
        var t = new MenuItem { Header = "Text Document" }.Id("newfile"); t.Click += (_, _) => Execute("newfile"); menu.Items.Add(t);
        OpenFlyout(menu, (FrameworkElement)sender);
    }

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        ContextMenuBuilder.FillSortMenu(menu, Execute, Tab.SortChoices, Tab.Sort);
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
        App.RefreshAppKeys();
        Tab.SetSortChoices(win.Rows.Where(r => r.CanHide && r.Shown).Select(r => r.Id).ToList());
    }

    /// <summary>Sort by → Advanced sort…: every level in a list of its own.</summary>
    private void OpenAdvancedSort()
    {
        var tab = Tab; string path = tab.Path;
        var columns = tab.SortChoices.Concat(tab.Sort.Select(l => l.Key)).Concat(SortFields.All.Select(f => f.Key))
            .Where(SortFields.IsKnown).Distinct(StringComparer.OrdinalIgnoreCase).Select(k => (SortFields.Label(k), k)).ToArray();
        var byName = SortLevel.Of(path == ExplorerTab.ThisPcPath && !tab.IsSearch ? "Drive" : "Name", false);
        var window = new Hub.AdvancedSortWindow(columns, tab.Sort, chosen =>
        {
            if (tab.Path == path) tab.SetSortLevels(SortLevel.Of(chosen[0].Key, chosen[0].Descending, chosen.Skip(1)));
        }, "Reset to Name (A to Z)", "One level: names, A to Z", byName.ToList()) { Owner = Window.GetWindow(this), WindowStartupLocation = WindowStartupLocation.CenterOwner };
        App.Present(window);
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
        if (allFolders && Tab.Path != ExplorerTab.ThisPcPath) { ex.DefaultSortBy = Tab.SortBy; ex.DefaultSortDescending = Tab.SortDescending; ex.DefaultThenBy = SortLevel.Then(Tab.Sort); }   // the sort you're looking at becomes everyone's
        AppSettings.Current.Save();
    }

    private void History_ToolTip(object sender, ToolTipEventArgs e) => ((FrameworkElement)sender).ToolTip =
        $"The last file actions; {Shortcuts.Get("undo2")} undoes the newest, {Shortcuts.Get("redo")} does the last undone one again";

    private void History_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var next = ActionHistory.NextUndo;
        var undo = new MenuItem { Header = Trimmed(next == null ? "Nothing to undo" : "Undo: " + next.Text), InputGestureText = Shortcuts.Get("undo2"), IsEnabled = next != null }.Id("undo");
        undo.Click += (_, _) => Execute("undo");
        menu.Items.Add(undo);
        var last = ActionHistory.NextRedo;
        var redo = new MenuItem { Header = Trimmed(last == null ? "Nothing to redo" : "Redo: " + last.Text), InputGestureText = Shortcuts.Get("redo"), IsEnabled = last != null }.Id("redo");
        redo.Click += (_, _) => Execute("redo");
        menu.Items.Add(redo);
        if (ActionHistory.Entries.Count > 0) menu.Items.Add(new Separator());
        foreach (var h in ActionHistory.Entries)
        {
            var entry = h;
            var mi = new MenuItem
            {
                Header = Trimmed((h.Undone ? "(undone) " : "") + h.Text), InputGestureText = h.When.ToString("t"), IsEnabled = h.CanUndo,
                ToolTip = h.Text + (h.CanUndo ? "\nClick to undo" : h.Undone ? "" : "\nCan't be undone"),
            }.Id("#history");
            mi.Click += (_, _) => { if (ActionHistory.Undo(entry, Hwnd)) Touched(ExplorerTab.RecentlyGone); };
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
        menu.Items.Add(keep.Id("historylength"));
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
        menu.Items.Add(nw.Id("settings.newwindow"));
        var own = new MenuItem { Header = "Open folders in a new tab", IsCheckable = true, IsChecked = x.OpenEachFolderInNewTab,
                                 ToolTip = "Double-clicking a folder here opens it in a new tab. Off: it opens in the same tab." };
        own.Click += (_, _) => { x.OpenEachFolderInNewTab = own.IsChecked; AppSettings.Current.Save(); };
        menu.Items.Insert(0, own.Id("settings.newtab"));
        var cd = new MenuItem { Header = "Copy files when moved to another drive", IsCheckable = true, IsChecked = x.CopyAcrossDrives,
                                ToolTip = "Like Windows: dragging files to another drive copies them and leaves the originals (hold Shift to move). Off: they move." };
        cd.Click += (_, _) => { x.CopyAcrossDrives = cd.IsChecked; AppSettings.Current.Save(); };
        menu.Items.Insert(1, cd.Id("settings.copyacross"));
        var fh = new MenuItem { Header = "Open folders in FileHub instead of Windows Explorer", IsCheckable = true, IsChecked = x.OpenFoldersInFileHub };
        fh.Click += (_, _) => { x.OpenFoldersInFileHub = fh.IsChecked; AppSettings.Current.Save(); App.ApplySettings(); };
        menu.Items.Add(fh.Id("settings.infilehub"));
        var zf = new MenuItem { Header = "Open archives (.zip, .7z, .rar…) as folders", IsCheckable = true, IsChecked = x.OpenZipAsFolder,
                                ToolTip = "Double-click an archive to look inside it here (.7z, .rar, .tar, .iso and .cab need 7-Zip from Hub → Dependencies). Off: its default program opens it." };
        zf.Click += (_, _) => { x.OpenZipAsFolder = zf.IsChecked; AppSettings.Current.Save(); };
        menu.Items.Add(zf.Id("settings.zip"));
        var om = new MenuItem { Header = "Open pictures and videos in FileHub", IsCheckable = true, IsChecked = x.OpenMediaInFileHub,
                                ToolTip = "Enter or a double-click on a picture opens it in FileHub's viewer, filling the window. Off: its default program opens it." };
        om.Click += (_, _) => { x.OpenMediaInFileHub = om.IsChecked; AppSettings.Current.Save(); };
        menu.Items.Add(om.Id("settings.media"));
        menu.Items.Add(new Separator());
        var all = new MenuItem { Header = "All settings…" };
        all.Click += (_, _) => App.ShowHub(null, "general");
        menu.Items.Add(all.Id("settings.all"));
        OpenFlyout(menu, (FrameworkElement)sender);
    }

    private void View_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        foreach (var (label, mode, id) in ContextMenuBuilder.ViewModes)
        {
            var mi = new MenuItem { Header = label, InputGestureText = Shortcuts.Get(id), IsChecked = Tab.View == mode }.Id(id); var m = mode; mi.Click += (_, _) => Tab.SetView(m); menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        var cols = new MenuItem { Header = "Columns" };
        foreach (var c in Controls.FileListControl.AllColumns)
        {
            if (c.Key == "Location" || c.Key == "Space" && Tab.Path != ExplorerTab.ThisPcPath) continue;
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
        LimitNav(ActualWidth);
        AppSettings.Current.Explorer.ShowNavigationPane = show;
    }

    private void PreviewToggle_Click(object sender, RoutedEventArgs e) => TogglePreview(PreviewToggle.IsChecked == true);
    /// <summary>Alt+P and the toolbar toggle: Closed ⇄ Split (from Full window or fullscreen: Closed).</summary>
    public void TogglePreview(bool? show = null)
    {
        if (!IsTile) SetViewerState((show ?? _viewerState == ViewerState.Closed) ? ViewerState.Split : ViewerState.Closed);   // a tile has no side pane
    }

    private void Hub_Click(object sender, RoutedEventArgs e) => App.ShowHub(Tab.IsVirtual ? null : $"infolder:\"{Tab.Path}\" ");
}
