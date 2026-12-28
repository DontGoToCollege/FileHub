using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.Core.Shell;

namespace FileHub.UI.Common;

/// <summary>
/// Builds the WPF context menu: FileHub built-ins + user custom items + the genuine Windows shell
/// menu (inline, as a submenu, or hidden — per settings). Commands are dispatched by name to the host.
/// </summary>
public static class ContextMenuBuilder
{
    private static readonly HashSet<string> DedupeVerbs = new(StringComparer.OrdinalIgnoreCase)
    { "open", "explore", "cut", "copy", "paste", "pastelink", "delete", "rename", "properties", "opennewwindow", "opencontaining", "openas", "openwith", ShellPaths.Verb };
    private static readonly HashSet<string> DedupeLabels = new(StringComparer.OrdinalIgnoreCase)
    { "Open", "Cut", "Copy", "Paste", "Delete", "Rename", "Properties", "Refresh", "View", "Sort by", "Group by", "Paste shortcut", "Undo", "Open in new tab", "Open in new window", "Open in Terminal", "Copy as path", "Open with", "Open with...", "Open with…" };   // FileHub has its own Open with (owner: one, not two)

    /// <summary>The Sort by entries to show, in the owner's order (unknown keys ignored).</summary>
    public static IEnumerable<(string Label, string Key)> ShownSortKeys(IReadOnlyCollection<string> choices)
        => choices.Where(SortFields.IsKnown).Select(k => (SortFields.Label(k), k));

    /// <summary>The hotkey shown beside a sort (or "Ascending"/"Descending") in the menus.</summary>
    public static string? SortHotkey(string key) => AppSettings.Current.Explorer.SortHotkeys.TryGetValue(key, out var g) && g.Length > 0 ? g : null;

    /// <summary>Fills a Sort by menu: the chosen sorts and the order, with the current ones ticked like Explorer, then More… and Sort options.</summary>
    public static void FillSortMenu(ItemsControl sort, Action<string> command, IReadOnlyCollection<string> choices, string? sortBy, bool sortDesc)
    {
        foreach (var (label, key) in ShownSortKeys(choices))
        {
            var mi = new MenuItem { Header = label, InputGestureText = SortHotkey(key), IsChecked = string.Equals(key, sortBy, StringComparison.OrdinalIgnoreCase) };
            var k = key; mi.Click += (_, _) => command("sort:" + k); sort.Items.Add(mi);
        }
        sort.Items.Add(new Separator());
        foreach (var (l, c, desc) in new[] { ("Ascending", "sortdir:asc", false), ("Descending", "sortdir:desc", true) })
        {
            var mi = new MenuItem { Header = l, InputGestureText = SortHotkey(l), IsChecked = sortBy != null && sortDesc == desc };
            mi.Click += (_, _) => command(c); sort.Items.Add(mi);
        }
        sort.Items.Add(new Separator());
        var more = new MenuItem { Header = "More…" }; more.Click += (_, _) => command("sortwindow"); sort.Items.Add(more);
        sort.Items.Add(SortOptionsMenu(command));
    }

    private static string DelKey => Shortcuts.Get("delete") is "Delete" ? "Del" : Shortcuts.Get("delete");   // as Windows writes it

    /// <summary>The Explorer view hotkeys (Ctrl+Shift+1…6), in View menu order.</summary>
    /// <summary>The views, with the Hub → Shortcuts id of each one's key.</summary>
    public static readonly (string Label, ViewMode Mode, string ShortcutId)[] ViewModes =
    {
        ("Extra large icons", ViewMode.ExtraLargeIcons, "view1"), ("Large icons", ViewMode.LargeIcons, "view2"),
        ("Medium icons", ViewMode.MediumIcons, "view3"), ("Small icons", ViewMode.SmallIcons, "view4"),
        ("List", ViewMode.List, "view5"), ("Details", ViewMode.Details, "view6"),
    };

    /// <summary>Explorer's "Group by": none or a key, and opening or closing every group at once.</summary>
    public static MenuItem GroupByMenu(Action<string> command, string? groupBy)
    {
        var menu = new MenuItem { Header = "Group by" };
        foreach (var (key, label) in new[] { ("", "(None)") }.Concat(FileGroups.All))
        {
            var mi = new MenuItem { Header = label, IsChecked = string.Equals(key, groupBy ?? "", StringComparison.OrdinalIgnoreCase) };
            mi.Click += (_, _) => command("group:" + key); menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        bool grouped = FileGroups.IsKnown(groupBy);
        foreach (var (label, id) in new[] { ("Collapse all groups", "collapsegroups"), ("Expand all groups", "expandgroups") })
        {
            var mi = new MenuItem { Header = label, InputGestureText = Shortcuts.Get(id), IsEnabled = grouped };
            mi.Click += (_, _) => command(id); menu.Items.Add(mi);
        }
        return menu;
    }

    /// <summary>"Sort options" submenu: the sorts-and-hotkeys window, and whether sort changes stick to this folder or apply to all folders.</summary>
    public static MenuItem SortOptionsMenu(Action<string> command)
    {
        bool all = AppSettings.Current.Explorer.SortAllFolders;
        var opts = new MenuItem { Header = "Sort options" };
        var custom = new MenuItem { Header = "Choose sorts and hotkeys…" }; custom.Click += (_, _) => command("sortwindow"); opts.Items.Add(custom);
        opts.Items.Add(new Separator());
        var folder = new MenuItem { Header = "Remember sort for each folder", IsChecked = !all }; folder.Click += (_, _) => command("sortscope:folder"); opts.Items.Add(folder);
        var every = new MenuItem { Header = "Use the same sort for all folders", IsChecked = all }; every.Click += (_, _) => command("sortscope:all"); opts.Items.Add(every);
        opts.Items.Add(new Separator());
        var reset = new MenuItem { Header = "Reset this folder to the default sort", IsEnabled = !all }; reset.Click += (_, _) => command("sortreset"); opts.Items.Add(reset);
        return opts;
    }

    public static ContextMenu Build(FrameworkElement owner, IReadOnlyList<FileItem> items, string? folder, Action<string> command,
        IReadOnlyCollection<string>? sortChoices = null, string? sortBy = null, bool sortDesc = false, string? groupBy = null)
    {
        var s = AppSettings.Current.ContextMenu;
        var menu = new ContextMenu();
        bool background = items.Count == 0;
        bool single = items.Count == 1;
        bool allDirs = items.Count > 0 && items.All(i => i.IsDirectory);
        bool anyVirtual = items.Any(i => i.IsVirtual);
        bool anyDevice = items.Any(i => i.IsDevice);          // files/folders on a phone etc. — no filesystem or shell actions
        bool special = anyVirtual || anyDevice;
        var paths = items.Where(i => !i.IsVirtual).Select(i => i.FullPath).ToList();
        string? realFolder = folder != null && !folder.StartsWith("::") ? folder : null;
        bool deviceFolder = Core.Shell.WpdService.IsWpd(folder);   // a phone's folder: read-only, its files aren't on disk
        // files, or in an open folder text or a picture, which become a file
        bool CanPaste() => FileOperations.ClipboardHasFiles() || owner is Explorer.ExplorerPane { Tab.IsSearch: false } && PasteAsFile.Available;
        bool treeMenus = realFolder != null || deviceFolder;       // "Set view/sort/group for this folder and subfolders"

        // copies a view into the folder's and every subfolder's own saved view (Explorer only: it handles "viewtree:")
        MenuItem ViewTreeMenu()
        {
            var m = new MenuItem { Header = "Set view for this folder and subfolders" };
            foreach (var (label, mode, _) in ViewModes) { var mi = new MenuItem { Header = label }; mi.Click += (_, _) => command("viewtree:" + mode); m.Items.Add(mi); }
            return m;
        }

        // the same for the sort: a field (in this folder's current order) or an order (for its current field)
        MenuItem SortTreeMenu()
        {
            var m = new MenuItem { Header = "Set sort for this folder and subfolders" };
            foreach (var (label, key) in ShownSortKeys(sortChoices ?? AppSettings.Current.Explorer.SortChoices))
            {
                var mi = new MenuItem { Header = label, IsChecked = string.Equals(key, sortBy, StringComparison.OrdinalIgnoreCase) };
                var k = key; mi.Click += (_, _) => command("sorttree:" + k); m.Items.Add(mi);
            }
            m.Items.Add(new Separator());
            foreach (var (l, dir, desc) in new[] { ("Ascending", "asc", false), ("Descending", "desc", true) })
            {
                var mi = new MenuItem { Header = l, IsChecked = sortBy != null && sortDesc == desc };
                mi.Click += (_, _) => command("sorttreedir:" + dir); m.Items.Add(mi);
            }
            return m;
        }

        // and for grouping: none or a group key
        MenuItem GroupTreeMenu()
        {
            var m = new MenuItem { Header = "Set group for this folder and subfolders" };
            foreach (var (key, label) in new[] { ("", "(None)") }.Concat(FileGroups.All))
            {
                var mi = new MenuItem { Header = label, IsChecked = groupBy != null && string.Equals(key, groupBy, StringComparison.OrdinalIgnoreCase) };
                var k = key; mi.Click += (_, _) => command("grouptree:" + k); m.Items.Add(mi);
            }
            return m;
        }

        MenuItem Add(string header, string cmd, string? gesture = null, bool bold = false, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, InputGestureText = gesture, IsEnabled = enabled };
            if (bold) mi.FontWeight = FontWeights.SemiBold;
            mi.Click += (_, _) => command(cmd);
            menu.Items.Add(mi);
            return mi;
        }

        MenuItem? ownNew = null;   // FileHub's own New, dropped below when Windows' New is in the menu
        if (background)
        {
            var view = new MenuItem { Header = "View" };
            foreach (var (label, mode, id) in ViewModes)
            { var mi = new MenuItem { Header = label, InputGestureText = Shortcuts.Get(id) }; mi.Click += (_, _) => command("view:" + mode); view.Items.Add(mi); }
            menu.Items.Add(view);
            if (treeMenus) menu.Items.Add(ViewTreeMenu());
            var sort = new MenuItem { Header = "Sort by" };
            FillSortMenu(sort, command, sortChoices ?? AppSettings.Current.Explorer.SortChoices, sortBy, sortDesc);
            menu.Items.Add(sort);
            if (treeMenus) menu.Items.Add(SortTreeMenu());
            if (groupBy != null) menu.Items.Add(GroupByMenu(command, groupBy));
            if (treeMenus) menu.Items.Add(GroupTreeMenu());
            Add("Refresh", "refresh", Shortcuts.Get("refresh"));
            menu.Items.Add(new Separator());
            if (deviceFolder)   // nothing can be made or pasted on the phone: select and import instead
            {
                Add("Select all", "selectall", Shortcuts.Get("selectall"));
                Add("Import from this phone…", "importdevice");
            }
            else
            {
                var nw = ownNew = new MenuItem { Header = "New" };
                var nf = new MenuItem { Header = "Folder", InputGestureText = Shortcuts.Get("newfolder") }; nf.Click += (_, _) => command("newfolder"); nw.Items.Add(nf);
                var nt = new MenuItem { Header = "Text Document" }; nt.Click += (_, _) => command("newfile"); nw.Items.Add(nt);
                menu.Items.Add(nw);
                Add("Paste", "paste", Shortcuts.Get("paste"), enabled: realFolder != null && CanPaste());
            }
            if (realFolder != null)
            {
                if (s.ShowOpenTerminal) Add("Open in Terminal", "openterminal");
                if (s.ShowOpenInHub) Add("Search this folder in Hub", "openhub");
                if (Window.GetWindow(owner) is Explorer.ExplorerWindow { TwoPanes: true } two) Add("Compare with the other pane", "compare", Shortcuts.Get("compare")).IsChecked = two.Comparing;
                if (s.ShowCopyPath) Add("Copy folder path", "copypath");
                menu.Items.Add(CopySendMenu(owner, paths, FavouriteTargets(items, realFolder)));
                AddTools(menu, owner, realFolder, null);
            }
        }
        else
        {
            if (single && items[0].IsDirectory)
            {
                Add("Open", "open", Shortcuts.Get("open"), bold: true);
                if (!anyVirtual) { Add("Open in new tab", "newtab"); Add("Open in new window", "newwindow"); }
                if (!anyVirtual && treeMenus) { menu.Items.Add(ViewTreeMenu()); menu.Items.Add(SortTreeMenu()); menu.Items.Add(GroupTreeMenu()); }
            }
            else if (single)
            {
                Add("Open", "open", Shortcuts.Get("open"), bold: true);
                Add("Open with…", "openwith");
                if (realFolder != null && Controls.MediaPane.CanCrop(items[0])) Add("Crop", "crop");   // folder lists only: it opens in their viewer
            }
            else Add("Open", "open", Shortcuts.Get("open"), bold: true);

            if (anyDevice && items.Any(i => !i.IsDirectory))
            {
                // the phone's files work through local copies (made once, reused): the clipboard, Open with and Windows'
                // own entries all need a file on disk
                menu.Items.Add(new Separator());
                Add("Copy", "copy", Shortcuts.Get("copy"));
                Add("Save to folder…", "savedevice");
                if (s.ShellMode != ShellMenuMode.Hidden) Add("Show more options", "devicemore");
            }

            if (!special)
            {
                if (s.ShowOpenTerminal && (allDirs || single)) Add("Open in Terminal", "openterminal");
                if (s.ShowOpenInHub && allDirs) Add("Search in Hub", "openhub");
                menu.Items.Add(new Separator());
                if (s.ShowBuiltIns)
                {
                    Add("Cut", "cut", Shortcuts.Get("cut"));
                    Add("Copy", "copy", Shortcuts.Get("copy"));
                    if (single && allDirs) Add("Paste into folder", "pasteinto", enabled: CanPaste());
                    Add(single ? "Rename" : "Rename all…", "rename", Shortcuts.Get("rename"));
                    Add("Delete", "delete", DelKey);
                }
                menu.Items.Add(CopySendMenu(owner, paths, FavouriteTargets(items, realFolder)));
                Tools.CompressMenu.AddTo(menu, owner, items);
                Tools.ConvertMenu.AddTo(menu, owner, items);
                if (s.ShowCopyPath) Add("Copy as path", "copypath", Shortcuts.Get("copypath"));
                Add("Show in Windows Explorer", "showinexplorer");
                if (single)
                {
                    string p = items[0].FullPath;
                    bool pinned = App.IsPinnedToStart(p);
                    var pin = new MenuItem { Header = pinned ? "Unpin from FileHub Start" : "Pin to FileHub Start" };
                    pin.Click += (_, _) => { if (pinned) App.UnpinFromStart(p); else App.PinToStart(p); };
                    menu.Items.Add(pin);
                }
                menu.Items.Add(TagMenu(items, paths));
                AddTools(menu, owner, single && allDirs ? paths[0] : null, items.Any(i => i.IsDirectory) ? null : paths);
            }
        }

        // custom items
        var custom = s.Items.Where(ci => ci.Enabled && Applies(ci, items, background)).ToList();
        if (custom.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var ci in custom)
            {
                var mi = new MenuItem { Header = ci.Label, Tag = "Your custom item" };
                var captured = ci;
                mi.Click += (_, _) => ShellUtil.RunCustom(captured, paths, realFolder);
                menu.Items.Add(mi);
            }
        }

        // Windows shell items
        if (s.ShellMode != ShellMenuMode.Hidden && !special && (paths.Count > 0 || realFolder != null) && !Responds(paths.Count > 0 ? paths[0] : realFolder!))
        {
            // Windows' menu would wait on the UI thread until the drive spins up (seconds, "not responding")
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = "Windows entries: the drive is waking up, right-click again", IsEnabled = false });
        }
        else if (s.ShellMode != ShellMenuMode.Hidden && !special && (paths.Count > 0 || realFolder != null))
        {
            ShellContextMenu? shell = null;
            try
            {
                IntPtr hwnd = Window.GetWindow(owner) is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero;
                bool extended = (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift) != 0;
                shell = paths.Count > 0 ? ShellContextMenu.ForItems(hwnd, paths, extended) : ShellContextMenu.ForBackground(hwnd, realFolder!, extended);
            }
            catch (Exception ex) { Platform.Log.Warn("Shell menu unavailable: " + ex.Message); }

            if (shell != null)
            {
                var entries = shell.RootEntries().Where(e => !IsDuplicate(e, s.HiddenShellItems)).ToList();
                // collapse duplicate separators
                var cleaned = new List<ShellMenuEntry>();
                foreach (var e in entries) { if (e.IsSeparator && (cleaned.Count == 0 || cleaned[^1].IsSeparator)) continue; cleaned.Add(e); }
                while (cleaned.Count > 0 && cleaned[^1].IsSeparator) cleaned.RemoveAt(cleaned.Count - 1);
                if (cleaned.Count > 0)
                {
                    ItemsControl target = menu;
                    if (s.ShellMode == ShellMenuMode.Submenu)
                    {
                        menu.Items.Add(new Separator());
                        var more = new MenuItem { Header = "Show more options", Tag = ShellMenuSources.Windows };
                        menu.Items.Add(more);
                        target = more;
                    }
                    else menu.Items.Add(new Separator());
                    foreach (var e in cleaned) target.Items.Add(ToMenuItem(shell, e));
                    // Windows' own New lists every file type: FileHub's two-item New would only duplicate it
                    if (target == menu && ownNew != null && cleaned.Any(e => !e.IsSeparator && e.Label.Replace("&", "") == "New")) menu.Items.Remove(ownNew);
                }
                menu.Closed += (_, _) =>
                {
                    var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                    t.Tick += (_, _) => { t.Stop(); shell.Dispose(); };
                    t.Start();
                };
            }
        }

        if (!special && (paths.Count > 0 || realFolder != null))
        {
            menu.Items.Add(new Separator());
            Add("Properties", "properties", Shortcuts.Get("properties"));
        }

        // the owner's layout for this kind of thing, then "Context menu…" (never hideable, so the editor stays reachable)
        var scopes = MenuScopes(items, background);
        var full = EntryIds(menu);
        var fullItems = menu.Items.Cast<object>().ToList();
        var layouts = s.Layouts;
        if (scopes.Select(sc => layouts.GetValueOrDefault(sc.Key)).FirstOrDefault(l => l != null) is { } layout) ApplyLayout(menu, layout);
        menu.Items.Add(new Separator());
        var edit = new MenuItem { Header = "Context menu…" };
        edit.Click += (_, _) => EditLayout(owner, scopes, full, Sources(full, fullItems, paths, background ? realFolder : null));
        menu.Items.Add(edit);
        return menu;
    }

    /// <summary>Windows' own entries (Send to, Edit with…, 7-Zip…) for local copies of a phone's files, as a menu of their
    /// own. The entries FileHub has itself (Cut, Copy, Delete, Rename, Properties…) are left out as in every menu, so
    /// nothing here acts on the copies as if they were the phone's files. Null when Windows offers nothing.</summary>
    public static ContextMenu? WindowsMenu(FrameworkElement owner, IReadOnlyList<string> localPaths)
    {
        ShellContextMenu? shell;
        try
        {
            IntPtr hwnd = Window.GetWindow(owner) is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero;
            bool extended = (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift) != 0;
            shell = ShellContextMenu.ForItems(hwnd, localPaths, extended);
        }
        catch (Exception ex) { Platform.Log.Warn("Shell menu unavailable: " + ex.Message); return null; }
        if (shell == null) return null;
        var hidden = AppSettings.Current.ContextMenu.HiddenShellItems;
        var cleaned = new List<ShellMenuEntry>();
        foreach (var e in shell.RootEntries().Where(e => !IsDuplicate(e, hidden)))
        {
            if (e.IsSeparator && (cleaned.Count == 0 || cleaned[^1].IsSeparator)) continue;
            cleaned.Add(e);
        }
        while (cleaned.Count > 0 && cleaned[^1].IsSeparator) cleaned.RemoveAt(cleaned.Count - 1);
        if (cleaned.Count == 0) { shell.Dispose(); return null; }
        var menu = new ContextMenu();
        foreach (var e in cleaned) menu.Items.Add(ToMenuItem(shell, e));
        menu.Closed += (_, _) =>
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            t.Tick += (_, _) => { t.Stop(); shell.Dispose(); };
            t.Start();
        };
        return menu;
    }

    /// <summary>"Copy/Send": Copy puts the items in a favourite or chosen folder; Send moves them to one (same favourites), or
    /// starts a favourite program with them, as dropping them on the program does (the program decides what to do with them).
    /// <paramref name="toAdd"/> are the folders "Add to favourites" would add (<see cref="FavouriteTargets"/>); with nothing
    /// selected only the Add entries are there.</summary>
    private static MenuItem CopySendMenu(FrameworkElement owner, List<string> paths, List<string> toAdd)
    {
        var s = AppSettings.Current.ContextMenu;
        var root = new MenuItem { Header = "Copy/Send" };
        IntPtr Hwnd() => Window.GetWindow(owner) is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero;
        void Save() => AppSettings.Current.Save();

        void Put(string dest, bool move) => Platform.DriveState.WhenAwake(paths.Append(dest).ToList(), owner.Dispatcher, () =>
        {
            // an unplugged drive or a deleted folder: say so rather than let the copy make the folder again
            if (!Directory.Exists(dest)) { MessageBox.Show($"{dest} isn't there (a drive unplugged, or the folder moved).", "FileHub"); return; }
            if (move) FileOperations.Move(Hwnd(), paths, dest); else FileOperations.Copy(Hwnd(), paths, dest);
            _ = Explorer.ExplorerTab.FilesTouched(Explorer.ExplorerTab.WithCopiesIn(dest, paths));
        });
        void CopyTo(string dest) => Put(dest, false);
        void MoveTo(string dest) => Put(dest, true);
        // full paths (two folders called "1" look alike by name), long ones shortened in the middle
        var shown = Favourites.Labels(s.FavoriteFolders.Concat(toAdd));
        string FolderName(string f) => Favourites.Header(shown.TryGetValue(f, out var l) ? l : f);

        // Choose folder… and Add this folder to favourites, for Copy and Send alike
        void FolderPicks(MenuItem m, Action<string> use, string title)
        {
            if (paths.Count > 0)
            {
                var pick = new MenuItem { Header = "Choose folder…" };
                pick.Click += (_, _) => { var d = new Microsoft.Win32.OpenFolderDialog { Title = title }; if (d.ShowDialog(Window.GetWindow(owner)) == true) use(d.FolderName); };
                m.Items.Add(pick);
            }
            var fresh = toAdd.Where(f => !s.FavoriteFolders.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList();
            var add = new MenuItem
            {
                Header = Favourites.AddText(toAdd, fresh, FolderName), IsEnabled = fresh.Count > 0,
                ToolTip = toAdd.Count > 0 ? string.Join("\n", toAdd) : null,
            };
            add.Click += (_, _) => { s.FavoriteFolders.AddRange(fresh); Save(); };
            m.Items.Add(add);
        }

        void SendTo(string exe)
        {
            if (!File.Exists(exe)) { MessageBox.Show($"{exe} isn't there any more. Remove it from the favourites and add it again.", "FileHub"); return; }
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo(exe)
                {
                    UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(paths[0]) ?? "",
                    Arguments = string.Join(" ", paths.Select(p => "\"" + p + "\"")),
                };
                System.Diagnostics.Process.Start(psi);
            }
            catch (Exception ex) { Platform.Log.Warn($"Send to {exe} failed: {ex.Message}"); MessageBox.Show($"Couldn't start {Path.GetFileName(exe)}: {ex.Message}", "FileHub"); }
        }

        // the favourites, then the Add entries, then Remove
        MenuItem Section(string header, List<string> favs, Func<string, string> label, Action<string> use, Action<MenuItem> adds)   // label: a menu header ("_" already doubled)
        {
            var m = new MenuItem { Header = header };
            if (paths.Count > 0)
                foreach (var f in favs)
                { var mi = new MenuItem { Header = label(f), ToolTip = f }; var t = f; mi.Click += (_, _) => use(t); m.Items.Add(mi); }
            if (m.Items.Count > 0) m.Items.Add(new Separator());
            adds(m);
            if (favs.Count > 0)
            {
                var rm = new MenuItem { Header = "Remove from favourites" };
                foreach (var f in favs)
                { var mi = new MenuItem { Header = label(f), ToolTip = f }; var t = f; mi.Click += (_, _) => { favs.Remove(t); Save(); }; rm.Items.Add(mi); }
                m.Items.Add(rm);
            }
            return m;
        }

        root.Items.Add(Section("Copy", s.FavoriteFolders, FolderName, CopyTo, m => FolderPicks(m, CopyTo, "Copy to…")));

        root.Items.Add(Section("Send", s.FavoritePrograms, p => Favourites.Header(ProgramName(p)), SendTo, m =>
        {
            // Send moves to a folder: the favourite folders (moved out of where they are), then Choose folder…
            if (paths.Count > 0)
                foreach (var f in s.FavoriteFolders)
                { var mi = new MenuItem { Header = FolderName(f), ToolTip = "Move to " + f }; var t = f; mi.Click += (_, _) => MoveTo(t); m.Items.Add(mi); }
            FolderPicks(m, MoveTo, "Move to…");
            m.Items.Add(new Separator());
            // right-clicking a program itself offers it straight away
            if (paths.Count == 1 && paths[0].EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !s.FavoritePrograms.Contains(paths[0], StringComparer.OrdinalIgnoreCase))
            {
                var exe = paths[0];
                var self = new MenuItem { Header = $"Add {Favourites.Header(ProgramName(exe))} to favourites" };
                self.Click += (_, _) => { s.FavoritePrograms.Add(exe); Save(); };
                m.Items.Add(self);
            }
            var add = new MenuItem { Header = "Add program…" };
            add.Click += (_, _) =>
            {
                // a picked shortcut gives its target (DereferenceLinks), so Start menu shortcuts work too
                var d = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Add a program to Send", Filter = "Programs (*.exe;*.lnk)|*.exe;*.lnk", DereferenceLinks = true,
                    InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
                };
                if (d.ShowDialog(Window.GetWindow(owner)) != true) return;
                if (!d.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) { MessageBox.Show("That shortcut doesn't lead to a program (.exe).", "FileHub"); return; }
                if (!s.FavoritePrograms.Contains(d.FileName, StringComparer.OrdinalIgnoreCase)) { s.FavoritePrograms.Add(d.FileName); Save(); }
            };
            m.Items.Add(add);
        }));
        return root;
    }

    /// <summary>The right-clicked folders (or the folder the menu was opened in, for a file or empty space), real ones only:
    /// nothing inside a zip or on a phone.</summary>
    private static List<string> FavouriteTargets(IReadOnlyList<FileItem> items, string? folder)
    {
        if (folder != null && !Platform.DriveState.IsAsleep(folder) && ZipFolder.IsInside(folder)) folder = null;
        return Favourites.Targets(items.Select(i => (i.FullPath, i.IsDirectory, !i.IsVirtual && !i.IsDevice && !i.InArchive)).ToList(), folder);
    }

    /// <summary>A program's own name ("Adobe Photoshop 2025"), else its file name.</summary>
    private static string ProgramName(string exe)
    {
        if (Platform.DriveState.IsAsleep(exe)) return Path.GetFileNameWithoutExtension(exe);   // opening a menu never wakes a drive
        try { if (System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileDescription is { Length: > 0 } d) return d.Trim(); } catch { }
        return Path.GetFileNameWithoutExtension(exe);
    }

    /// <summary>"Colour tag": a dot per colour, ticked when every selected item has it, and No tag.</summary>
    private static MenuItem TagMenu(IReadOnlyList<FileItem> items, List<string> paths)
    {
        var m = new MenuItem { Header = "Colour tag" };
        var current = paths.Select(Tags.Of).Distinct().ToList();
        void Set(string? tag) { Tags.Set(paths, tag); foreach (var i in items) i.RefreshTag(); }
        foreach (var (name, color) in Tags.Colors)
        {
            var dot = new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(color)! };
            var mi = new MenuItem { Header = name, Icon = dot, IsChecked = current.Count == 1 && current[0] == name };
            var n = name; mi.Click += (_, _) => Set(n); m.Items.Add(mi);
        }
        m.Items.Add(new Separator());
        var none = new MenuItem { Header = "No tag", IsEnabled = current.Any(c => c != null) }; none.Click += (_, _) => Set(null); m.Items.Add(none);
        var find = new MenuItem { Header = "Show everything with a tag" }; find.Click += (_, _) => App.ShowHub("tag:any "); m.Items.Add(find);
        return m;
    }

    /// <summary>Find duplicates / Space map for a folder, Checksums for files.</summary>
    private static void AddTools(ContextMenu menu, FrameworkElement owner, string? folder, List<string>? files)
    {
        void Add(string header, Func<Window> make)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => { var w = make(); if (!w.ShowInTaskbar) w.Owner = Window.GetWindow(owner); App.Present(w); };
            menu.Items.Add(mi);
        }
        if (folder != null)
        {
            Add("Find duplicates…", () => new UI.Tools.DuplicatesWindow(folder));
            Add("Space map", () => new UI.Tools.SpaceMapWindow(folder));
        }
        if (files is { Count: > 1 and <= 100 } && Core.Shell.Library.Pdfium.Installed && files.All(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)))
            Add("Merge PDFs…", () => UI.Tools.PdfPagesWindow.ForMerge(files));
        if (files is { Count: > 0 and <= 20 }) Add(files.Count == 2 ? "Checksums and compare…" : "Checksums…", () => new UI.Tools.ChecksumWindow(files));
    }

    // ---------------------------------------------------------------- owner's menu layouts

    /// <summary>Which layouts can apply to this menu, most specific first (a file type before all files).</summary>
    private static (string Key, string Label)[] MenuScopes(IReadOnlyList<FileItem> items, bool background)
    {
        if (background) return new[] { ("background", "Empty space in a folder") };
        if (items.All(i => i.IsDirectory)) return new[] { ("folders", "Folders") };
        if (items.Any(i => i.IsDirectory)) return new[] { ("mixed", "Files and folders together") };
        var exts = items.Select(i => i.Extension.ToLowerInvariant()).Distinct().ToList();
        return exts.Count == 1 && exts[0].Length > 0
            ? new[] { ("ext:" + exts[0], "." + exts[0] + " files"), ("files", "All files") }
            : new[] { ("files", "All files") };
    }

    /// <summary>Stable names for the menu's top-level entries: the label (access-key marks removed), separators "---1", "---2"…</summary>
    private static List<string> EntryIds(ItemsControl menu)
    {
        var ids = new List<string>();
        int sep = 0;
        foreach (var o in menu.Items) ids.Add(o is Separator ? "---" + (++sep) : o is MenuItem mi ? (mi.Header?.ToString() ?? "").Replace("_", "") : "");
        return ids;
    }

    private static void ApplyLayout(ItemsControl menu, MenuLayout layout)
    {
        var items = menu.Items.Cast<object>().ToList();
        var ids = EntryIds(menu);
        var rank = new Dictionary<string, int>();
        for (int i = 0; i < layout.Order.Count; i++) rank.TryAdd(layout.Order[i], i);
        var hidden = new HashSet<string>(layout.Hidden);
        // an entry the layout doesn't know yet (a new FileHub entry, a new shell item) goes right after the entry it was built
        // next to, so a saved layout doesn't send it to the bottom; with no known entry before it, after the ordered ones
        double RankOf(int i)
        {
            for (int j = i - 1; j >= 0; j--) if (rank.TryGetValue(ids[j], out var k)) return k + (i - j) * 0.001;
            return layout.Order.Count + i;
        }
        var placed = items.Select((o, i) => (o, id: ids[i], r: rank.TryGetValue(ids[i], out var k) ? k : RankOf(i))).ToList();
        // separators the owner added in the editor
        placed.AddRange(layout.Order.Select((id, i) => (id, i)).Where(x => x.id.StartsWith(ListEditorWindow.AddedSeparatorPrefix))
            .Select(x => ((object)new Separator(), x.id, (double)x.i)));
        var kept = placed.Where(x => !hidden.Contains(x.id)).OrderBy(x => x.r).Select(x => x.o).ToList();
        menu.Items.Clear();
        foreach (var o in kept)
        {
            if (o is Separator && (menu.Items.Count == 0 || menu.Items[^1] is Separator)) continue;
            menu.Items.Add(o);
        }
        while (menu.Items.Count > 0 && menu.Items[^1] is Separator) menu.Items.RemoveAt(menu.Items.Count - 1);
    }

    /// <summary>Which program each top-level entry comes from (FileHub, Windows, WinRAR…) and its icon, by entry id.</summary>
    private static Dictionary<string, (string From, System.Windows.Media.ImageSource? Icon)> Sources(List<string> ids, List<object> items, List<string> paths, string? backgroundFolder)
    {
        var result = new Dictionary<string, (string, System.Windows.Media.ImageSource?)>();
        Dictionary<string, string>? shell = null;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is not MenuItem mi) continue;
            string from;
            if (mi.Tag is ShellMenuEntry e)
            {
                shell ??= ShellMenuSources.Resolve(paths, backgroundFolder);
                from = e.Verb != null && shell.TryGetValue("verb:" + e.Verb.ToLowerInvariant(), out var p) || shell.TryGetValue(ShellMenuSources.Norm(e.Label), out p) ? p : ShellMenuSources.Windows;
            }
            else from = mi.Tag as string ?? "FileHub";
            result.TryAdd(ids[i], (from, (mi.Icon as System.Windows.Controls.Image)?.Source));
        }
        return result;
    }

    /// <summary>The "Context menu…" window: show/hide and reorder this menu's entries for this kind of thing.</summary>
    private static void EditLayout(FrameworkElement owner, (string Key, string Label)[] scopes, List<string> full,
        Dictionary<string, (string From, System.Windows.Media.ImageSource? Icon)> sources)
    {
        var s = AppSettings.Current.ContextMenu;
        EditRow Row(string id, bool shown = true)
        {
            bool sep = id.StartsWith("---");
            var src = sources.GetValueOrDefault(id);
            return new EditRow { Id = id, Label = sep ? ListEditorWindow.SeparatorLabel : id, Shown = shown, From = sep ? "" : src.From ?? "FileHub", Icon = src.Icon };
        }
        List<EditRow> Defaults(string? _) => full.Select(id => Row(id)).ToList();
        List<EditRow> Load(string? scope)
        {
            if (scope == null || !s.Layouts.TryGetValue(scope, out var l)) return Defaults(scope);
            var rank = l.Order.Select((id, i) => (id, i)).GroupBy(x => x.id).ToDictionary(g => g.Key, g => g.First().i);
            var ids = full.Concat(l.Order.Where(id => id.StartsWith(ListEditorWindow.AddedSeparatorPrefix)).Distinct()).ToList();   // + separators added here
            double RankOf(int i)   // as in ApplyLayout: an entry the layout doesn't know follows the one it was built next to
            {
                for (int j = i - 1; j >= 0; j--) if (rank.TryGetValue(ids[j], out var k)) return k + (i - j) * 0.001;
                return l.Order.Count + i;
            }
            return ids.Select((id, i) => (id, r: rank.TryGetValue(id, out var k) ? k : RankOf(i))).OrderBy(x => x.r)
                .Select(x => Row(x.id, !l.Hidden.Contains(x.id))).ToList();
        }
        // open on the most specific scope that already has a layout, else the most specific one
        string start = scopes.FirstOrDefault(sc => s.Layouts.ContainsKey(sc.Key)).Key ?? scopes[0].Key;
        var win = new ListEditorWindow("Context menu", "Tick the entries to show in this menu and put them in the order you want. "
            + "\"From\" is the program that added each entry. Entries that appear later (new programs) go at the end.", scopes, start, Load, Defaults, hotkeys: false, separators: true)
        { Owner = Window.GetWindow(owner) };
        if (win.ShowDialog() != true || win.Scope == null) return;
        var rows = win.Rows;
        bool isDefault = rows.All(r => r.Shown) && rows.Select(r => r.Id).SequenceEqual(full);
        if (isDefault) s.Layouts.Remove(win.Scope);
        else s.Layouts[win.Scope] = new MenuLayout { Order = rows.Select(r => r.Id).ToList(), Hidden = rows.Where(r => !r.Shown).Select(r => r.Id).ToList() };
        AppSettings.Current.Save();
    }

    /// <summary>The item's drive answers within a quarter second (a sleeping hard drive takes seconds to spin up).</summary>
    private static bool Responds(string path)
    {
        // a sleeping disk stays asleep: a right-click is only looking (owner's rule); Windows' entries are left out, and an
        // action picked from the menu wakes the drive itself (ExplorerPane.WakeThen)
        if (Platform.DriveState.IsAsleep(path)) return false;
        return Task.Run(() => File.Exists(path) || Directory.Exists(path)).Wait(250);
    }

    private static bool IsDuplicate(ShellMenuEntry e, List<string> hidden)
    {
        if (e.IsSeparator) return false;
        if (e.Verb != null && DedupeVerbs.Contains(e.Verb)) return true;
        string label = e.Label.Replace("&", "");
        if (DedupeLabels.Contains(label)) return true;
        foreach (var h in hidden) if (!string.IsNullOrWhiteSpace(h) && label.Contains(h, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static object ToMenuItem(ShellContextMenu shell, ShellMenuEntry e)
    {
        if (e.IsSeparator) return new Separator();
        var mi = new MenuItem { Header = e.Label.Replace("__", "&&").Replace("&&", "").Replace("&", "_").Replace("", "&"), IsEnabled = e.IsEnabled };
        mi.Tag = e;   // the editor's "From" column looks up its program
        if (e.IsDefault) mi.FontWeight = FontWeights.SemiBold;
        if (e.Icon != null) mi.Icon = new System.Windows.Controls.Image { Source = e.Icon, Width = 16, Height = 16 };
        if (e.HasSubMenu)
        {
            mi.Items.Add(new MenuItem { Header = "…", IsEnabled = false });
            bool loaded = false;
            mi.SubmenuOpened += (_, _) =>
            {
                if (loaded) return;
                loaded = true;
                mi.Items.Clear();
                foreach (var sub in shell.SubEntries(e)) mi.Items.Add(ToMenuItem(shell, sub));
                if (mi.Items.Count == 0) mi.Items.Add(new MenuItem { Header = "(empty)", IsEnabled = false });
            };
        }
        else mi.Click += (_, _) => shell.Invoke(e);
        return mi;
    }

    private static bool Applies(CustomMenuItem ci, IReadOnlyList<FileItem> items, bool background)
    {
        if (background) return ci.ForBackground;
        if (items.Any(i => i.IsVirtual || i.IsDevice)) return false;
        bool ok = items.All(i => i.IsDirectory ? ci.ForFolders : ci.ForFiles);
        if (!ok) return false;
        if (string.IsNullOrWhiteSpace(ci.Extensions)) return true;
        var exts = new HashSet<string>(ci.Extensions.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => x.TrimStart('.')), StringComparer.OrdinalIgnoreCase);
        return items.All(i => i.IsDirectory || exts.Contains(i.Extension));
    }
}
