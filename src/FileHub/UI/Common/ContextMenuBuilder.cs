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
public static partial class ContextMenuBuilder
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
    public static void FillSortMenu(ItemsControl sort, Action<string> command, IReadOnlyCollection<string> choices, IReadOnlyList<SortLevel>? levels)
    {
        bool multi = levels?.Count > 1;
        // with several levels, one by a column that isn't a chosen sort is listed too
        var keys = multi ? choices.Concat(levels!.Select(l => l.Key)).Distinct(StringComparer.OrdinalIgnoreCase).ToList() : choices;
        foreach (var (label, key) in ShownSortKeys(keys))
        {
            int at = levels?.TakeWhile(l => !string.Equals(l.Key, key, StringComparison.OrdinalIgnoreCase)).Count() ?? 0;
            bool on = at < (levels?.Count ?? 0);
            var mi = new MenuItem { Header = on && multi ? $"{label} ({at + 1})" : label, InputGestureText = SortHotkey(key), IsChecked = on };
            var k = key; mi.Click += (_, _) => command("sort:" + k); sort.Items.Add(mi.Id("#sort." + k));
        }
        sort.Items.Add(new Separator());
        foreach (var (l, c, desc) in new[] { ("Ascending", "sortdir:asc", false), ("Descending", "sortdir:desc", true) })
        {
            var mi = new MenuItem { Header = l, InputGestureText = SortHotkey(l), IsChecked = levels?[0].Descending == desc };
            mi.Click += (_, _) => command(c); sort.Items.Add(mi.Id(desc ? "sortdesc" : "sortasc"));
        }
        var advanced = new MenuItem { Header = "Advanced sort…", IsChecked = multi }; advanced.Click += (_, _) => command("sortadvanced"); sort.Items.Add(advanced.Id("sortadvanced"));
        var name = new MenuItem { Header = "Reset sort to Name (A to Z)" }; name.Click += (_, _) => command("sortname"); sort.Items.Add(name.Id("sortname"));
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
            mi.Click += (_, _) => command("group:" + key); menu.Items.Add(mi.Id("#group." + key));
        }
        menu.Items.Add(new Separator());
        bool grouped = FileGroups.IsKnown(groupBy);
        foreach (var (label, id) in new[] { ("Collapse all groups", "collapsegroups"), ("Expand all groups", "expandgroups") })
        {
            var mi = new MenuItem { Header = label, InputGestureText = Shortcuts.Get(id), IsEnabled = grouped };
            mi.Click += (_, _) => command(id); menu.Items.Add(mi.Id(id));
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
        IReadOnlyCollection<string>? sortChoices = null, IReadOnlyList<SortLevel>? levels = null, string? groupBy = null, bool windowsEntries = true)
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
            var m = new MenuItem { Header = "Set view for this folder and subfolders" }.Id("viewtree");
            foreach (var (label, mode, id) in ViewModes) { var mi = new MenuItem { Header = label }.Id("tree." + id); mi.Click += (_, _) => command("viewtree:" + mode); m.Items.Add(mi); }
            return m;
        }

        // the same for the sort: a field (in this folder's current order) or an order (for its current field)
        MenuItem SortTreeMenu()
        {
            var m = new MenuItem { Header = "Set sort for this folder and subfolders" }.Id("sorttree");
            string? sortBy = levels?[0].Key;
            if (levels?.Count > 1)
            {
                var mi = new MenuItem { Header = $"This sort ({string.Join(", then ", levels.Select(l => SortFields.Label(l.Key)))})" }.Id("sorttreecurrent");
                mi.Click += (_, _) => command("sorttreecurrent"); m.Items.Add(mi); m.Items.Add(new Separator());
            }
            foreach (var (label, key) in ShownSortKeys(sortChoices ?? AppSettings.Current.Explorer.SortChoices))
            {
                var mi = new MenuItem { Header = label, IsChecked = string.Equals(key, sortBy, StringComparison.OrdinalIgnoreCase) };
                var k = key; mi.Click += (_, _) => command("sorttree:" + k); m.Items.Add(mi.Id("#treesort." + k));
            }
            m.Items.Add(new Separator());
            foreach (var (l, dir, desc) in new[] { ("Ascending", "asc", false), ("Descending", "desc", true) })
            {
                var mi = new MenuItem { Header = l, IsChecked = levels?[0].Descending == desc };
                mi.Click += (_, _) => command("sorttreedir:" + dir); m.Items.Add(mi);
            }
            return m;
        }

        // and for grouping: none or a group key
        MenuItem GroupTreeMenu()
        {
            var m = new MenuItem { Header = "Set group for this folder and subfolders" }.Id("grouptree");
            foreach (var (key, label) in new[] { ("", "(None)") }.Concat(FileGroups.All))
            {
                var mi = new MenuItem { Header = label, IsChecked = groupBy != null && string.Equals(key, groupBy, StringComparison.OrdinalIgnoreCase) };
                var k = key; mi.Click += (_, _) => command("grouptree:" + k); m.Items.Add(mi.Id("#treegroup." + k));
            }
            return m;
        }

        MenuItem Add(string header, string cmd, string? gesture = null, bool bold = false, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, InputGestureText = gesture, IsEnabled = enabled }.Id(cmd);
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
            { var mi = new MenuItem { Header = label, InputGestureText = Shortcuts.Get(id) }.Id(id); mi.Click += (_, _) => command("view:" + mode); view.Items.Add(mi); }
            menu.Items.Add(view);
            if (treeMenus) menu.Items.Add(ViewTreeMenu());
            var sort = new MenuItem { Header = "Sort by" };
            FillSortMenu(sort, command, sortChoices ?? AppSettings.Current.Explorer.SortChoices, levels);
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
                var nf = new MenuItem { Header = "Folder", InputGestureText = Shortcuts.Get("newfolder") }.Id("newfolder"); nf.Click += (_, _) => command("newfolder"); nw.Items.Add(nf);
                var nt = new MenuItem { Header = "Text Document" }.Id("newfile"); nt.Click += (_, _) => command("newfile"); nw.Items.Add(nt);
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
                    var pin = new MenuItem { Header = pinned ? "Unpin from FileHub Start" : "Pin to FileHub Start" }.Id("pin");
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
                var mi = new MenuItem { Header = ci.Label, Tag = "Your custom item" }.Id("#custom");
                var captured = ci;
                mi.Click += (_, _) => ShellUtil.RunCustom(captured, paths, realFolder);
                menu.Items.Add(mi);
            }
        }

        // Windows shell items. Not for a menu built only to run one of FileHub's own entries (a key): Windows' load on the UI
        // thread and are only let go when a shown menu closes
        bool shellEntries = windowsEntries && s.ShellMode != ShellMenuMode.Hidden && !special && (paths.Count > 0 || realFolder != null);
        if (shellEntries && !Responds(paths.Count > 0 ? paths[0] : realFolder!))
        {
            // Windows' menu would wait on the UI thread until the drive spins up (seconds, "not responding")
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = "Windows entries: the drive is waking up, right-click again", IsEnabled = false }.Id("#waking"));
        }
        else if (shellEntries)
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
                if (App.TestMode) Platform.Log.Info("Test menu: Windows entries loaded");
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
                    if (target == menu && ownNew != null && cleaned.Any(e => !e.IsSeparator && e.Label.Replace("&", "") == "New"))
                    {
                        menu.Items.Remove(ownNew);
                        menu.SetValue(MenuKeys.UnshownProperty, ownNew);   // Ctrl+Shift+N still makes a folder from this menu
                    }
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
        var mi = new MenuItem { Header = e.Label.Replace("__", "&&").Replace("&&", "").Replace("&", "").Replace("", "&"), IsEnabled = e.IsEnabled };   // Windows' own underlines would name the wrong letter
        mi.Tag = e;   // the editor's "From" column looks up its program
        if (e.IsDefault) mi.FontWeight = FontWeights.SemiBold;
        if (e.Icon != null) mi.Icon = new System.Windows.Controls.Image { Source = e.Icon, Width = 16, Height = 16 };
        if (e.HasSubMenu)
        {
            mi.Items.Add(new MenuItem { Header = "…", IsEnabled = false }.Id("#loading"));
            bool loaded = false;
            mi.SubmenuOpened += (_, _) =>
            {
                if (loaded) return;
                loaded = true;
                mi.Items.Clear();
                foreach (var sub in shell.SubEntries(e)) mi.Items.Add(ToMenuItem(shell, sub));
                if (mi.Items.Count == 0) mi.Items.Add(new MenuItem { Header = "(empty)", IsEnabled = false }.Id("#empty"));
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
