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

/// <summary>The Explorer pane's file list events and commands (open, context menu, rename, drop, Execute, views for a tree).</summary>
public partial class ExplorerPane
{
    // ------------------------------------------------------------------ list events

    private IntPtr Hwnd => Window.GetWindow(this) is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero;


    private void OnItemActivated(FileItem item) => OnItemActivated(item, woken: false);

    /// <param name="woken">after a menu's wake: the "Open:" clock already runs, from before it</param>
    private void OnItemActivated(FileItem item, bool woken)
    {
        if (item.FullPath.StartsWith(ExplorerTab.WpdPrefix, StringComparison.Ordinal))
        {
            if (item.IsDirectory)
            {
                if ((KeyInput.Modifiers == ModifierKeys.Control || AppSettings.Current.Explorer.OpenEachFolderInNewTab && !IsTile) && Window.GetWindow(this) is ExplorerWindow dw) dw.OpenTab(item.FullPath);
                else Tab.Navigate(item.FullPath, title: item.Name);
            }
            else if (Window.GetWindow(this) is ExplorerWindow { Picking: true }) StatusText.Text = "That file isn't on a drive, so it can't be picked.";
            else OpenDeviceFile(item);
            return;
        }
        if (!item.IsDirectory && !woken) FileOpenLog.Begin(item.FullPath);
        if (item.IsDirectory)
        {
            if ((KeyInput.Modifiers == ModifierKeys.Control || AppSettings.Current.Explorer.OpenEachFolderInNewTab && !IsTile) && Window.GetWindow(this) is ExplorerWindow ew) ew.OpenTab(item.FullPath);
            else Tab.Navigate(item.FullPath);
        }
        // opened to pick a file for another program: that file is the answer, nothing opens
        else if (Window.GetWindow(this) is ExplorerWindow { Picking: true } pick) { if (!pick.Pick(item)) StatusText.Text = "That file isn't on a drive, so it can't be picked."; }
        else if (item.InArchive) { if (ExtractOrSay(new[] { item }) is [var file]) ShellUtil.Open(file, Hwnd); }
        else if (OpensInViewer(item))
        {
            OpenInViewer(item);
            // a sleeping drive: the viewer is up at once with the saved thumbnail and its "Waking" mark, then the file loads.
            // Always asked: the drive may have woken by itself while the card showed (nothing happens when it's loaded)
            Media.ViewNow();
        }
        else if (AppSettings.Current.Explorer.OpenZipAsFolder && ZipFolder.CanBrowse(item.FullPath) && !DriveState.IsAsleep(item.FullPath)) Tab.Navigate(item.FullPath);
        else WakeThen(new[] { item.FullPath }, $"open {item.Name}", () => ShellUtil.Open(item.FullPath, Hwnd));
    }

    // pictures, videos and audio files open in FileHub's viewer (without mpv, its error state offers Install)
    // PDFs too, by their own switch (only with PDFium: without it there's no viewer)
    private bool OpensInViewer(FileItem item) =>
        (AppSettings.Current.Explorer.OpenPdfInFileHub && MediaPane.IsPdf(item)
            || (AppSettings.Current.Explorer.OpenMediaInFileHub || IsTile) && (PictureDecoder.Handles(item.Extension) && (PictureDecoder.ViewerFirst(item.Extension) || DefaultApps.CurrentExe("." + item.Extension) == "") || MediaPane.IsVideo(item) || MediaPane.IsAudio(item))) && FileList.SelectedItems.Count <= 1;

    private void OpenInViewer(FileItem item)
    {
        if (FileList.SelectedItem != item) FileList.SelectItem(item, scroll: false);
        SetViewerState(ViewerState.Full);
        Media.LogOpen(item);
    }

    /// <summary>Opens a device file through its local copy (it isn't on disk), then hands it to its default app.</summary>
    private void OpenDeviceFile(FileItem item) => DeviceActions.Open(new[] { item }, FileList, s => StatusText.Text = s);


    private bool InBin => Tab.Path == RecycleBin.Path;
    private static List<BinItem> BinItems(IEnumerable<string> dataPaths) => dataPaths.Select(RecycleBin.ForDataPath).OfType<BinItem>().ToList();

    /// <summary>--menu open (test mode): the right-click menu of the selection, or of empty space.</summary>
    public void TestContextMenu(bool background) => OnContextMenu(background ? Array.Empty<FileItem>() : FileList.SelectedItems, background);

    private void OnContextMenu(IReadOnlyList<FileItem> items, bool background)
    {
        var sel = background ? Array.Empty<FileItem>() : items;
        if (InBin)   // recycled items: Windows' file menu would act on the hidden $R copies, so the bin has its own
        {
            var bin = new ContextMenu();
            void Add(string header, string cmd, bool enabled = true) { var mi = new MenuItem { Header = header, IsEnabled = enabled }.Id(cmd); mi.Click += (_, _) => ExecuteFor(cmd, sel); bin.Items.Add(mi); }
            if (sel.Count > 0) { Add("Restore", "restore"); Add("Delete for good", "delete"); bin.Items.Add(new Separator()); }
            Add("Restore all items", "restoreall"); Add("Empty Recycle Bin", "emptybin"); Add("Refresh", "refresh");
            bin.PlacementTarget = FileList; bin.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint; bin.IsOpen = true;
            return;
        }
        if (InZip)   // nothing here is on disk: Windows' menu and the file commands don't apply
        {
            var zm = new ContextMenu();
            void Add(string header, string cmd) { var mi = new MenuItem { Header = header }.Id(cmd); mi.Click += (_, _) => ExecuteFor(cmd, sel); zm.Items.Add(mi); }
            if (sel.Count > 0) { Add("Open", "open"); Add("Copy", "copy"); }
            AddZipEntries(sel, Add);
            Add($"Extract {(sel.Count > 0 ? "selected" : "all")} to \"{ZipExtractFolderName()}\"", "zipextract");
            zm.Items.Add(new Separator());
            Add("Refresh", "refresh");
            zm.PlacementTarget = FileList; zm.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint; zm.IsOpen = true;
            return;
        }
        var menu = ContextMenuBuilder.Build(this, sel, Tab.IsVirtual && !Core.Shell.WpdService.IsWpd(Tab.Path) ? null : Tab.Path, cmd => ExecuteFor(cmd, sel), Tab.SortChoices, Tab.Sort, Tab.GroupBy);
        menu.PlacementTarget = FileList; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint; menu.IsOpen = true;
    }

    /// <summary>Runs an action that reads or writes files; a sleeping drive is woken first, off the window's thread, with a note
    /// in the status bar, so the window never hangs while the disk spins up.</summary>
    internal void WakeThen(IReadOnlyCollection<string> paths, string what, Action action)
    {
        string waking = DriveState.WhenAwake(paths, Dispatcher, () => { if (StatusText.Text.StartsWith("Waking")) StatusText.Text = ""; action(); });
        if (waking.Length > 0) StatusText.Text = $"Waking {waking} to {what}…";
    }

    private void OnRename(FileItem item, string newName) => OnRename(item, newName, woken: false);

    private void OnRename(FileItem item, string newName, bool woken)
    {
        if (item.InArchive) { RenameInZip(item, newName); return; }
        // once only: a drive still reported asleep after the wake just gets the rename (Windows spins it up itself)
        if (!woken && DriveState.IsAsleep(item.FullPath)) { WakeThen(new[] { item.FullPath }, "rename", () => OnRename(item, newName, woken: true)); return; }
        if (FileOperations.Rename(Hwnd, item.FullPath, newName))
        {
            string newPath = Path.Combine(Path.GetDirectoryName(item.FullPath) ?? "", newName);
            Touched([newPath, item.FullPath], new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [item.FullPath] = newPath }, () => _pendingSelect = newPath);
        }
    }

    /// <summary>After file work, whether or not it all went through: the tabs showing these paths change at once, and this one re-reads.</summary>
    private void Touched(IEnumerable<string> paths, IReadOnlyDictionary<string, string>? renamed = null, Action? ready = null) => _ = ExplorerTab.FilesTouched(paths, Tab, renamed, ready);

    private void PasteInto(string folder)
    {
        if (PasteIntoZip(folder)) return;
        string[] files;   // read first: a cut's paste empties the clipboard
        try { files = PasteAsFile.TestClipboard == null && Clipboard.ContainsFileDropList() ? Clipboard.GetFileDropList().Cast<string>().ToArray() : []; } catch { files = []; }
        if (files.Length == 0) { if (!Tab.IsSearch && PasteAsFile.Read() is { } content) PasteContent(folder, content); return; }
        FileOperations.Paste(Hwnd, folder);
        if (files.Length > 0) Touched(ExplorerTab.WithCopiesIn(folder, files));
    }

    private void RestoreFromBin(IReadOnlyList<BinItem> items) { if (RecycleBin.Restore(items) > 0) Touched(items.Select(i => i.OriginalPath)); }

    private void DeletePaths(List<string> paths, bool permanent)
    {
        if (paths.Count == 0) return;
        FileOperations.Delete(Hwnd, paths, permanent);
        Touched(paths);
    }

    private void OnFilesDropped(string[] files, string target, bool move)
    {
        if (DropIntoZip(files, target, move)) return;
        // after the drop returns, not inside it: the program the files came from (and its drag picture) stayed stuck in
        // its drag until a big copy or move finished
        Dispatcher.BeginInvoke(() =>
        {
            if (move) FileOperations.Move(Hwnd, files, target); else FileOperations.Copy(Hwnd, files, target);
            Touched(ExplorerTab.WithCopiesIn(target, files));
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
    private void SetSortForTree(string? root, SortLevel[] sort)
    {
        string label = "Sort by " + string.Join(", then ", sort.Select(l => $"{SortFields.Label(l.Key)} ({(l.Descending ? "descending" : "ascending")})"));
        string note = AppSettings.Current.Explorer.SortAllFolders ? " (one sort for all folders is on: it shows once that's off)" : "";
        SetForTree(root, fv => { fv.SortBy = sort[0].Key; fv.SortDescending = sort[0].Descending; fv.ThenBy = SortLevel.Then(sort); }, () => Tab.SetSortLevels(sort), label, note);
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
                             ?? new FolderView { SortBy = ex.DefaultSortBy, SortDescending = ex.DefaultSortDescending, ThenBy = ex.DefaultThenBy };   // its sort and columns stay as they were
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

    private bool InZip => !Tab.IsVirtual && !Tab.IsSearch && (Tab.Items.Count > 0 ? Tab.Items[0].InArchive : ZipFolder.IsAt(Tab.Path, out _, out _));

    /// <summary>The folder "Extract to" makes beside the zip: the zip's name without .zip.</summary>
    private string ZipExtractFolderName() => ZipFolder.TrySplit(Tab.Path, out var zip, out _) ? Path.GetFileNameWithoutExtension(zip) : "";

    private static string ZipExtractFolder(string zip) => Path.Combine(Path.GetDirectoryName(zip)!, Path.GetFileNameWithoutExtension(zip));

    private void ExtractZip(string zip, string inner, IReadOnlyList<FileItem> sel)
    {
        var names = sel.Count > 0 ? sel.Select(i => Path.GetFileName(i.FullPath)).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
        if (ExtractZip(Hwnd, zip, inner, names, s => StatusText.Text = s) && Directory.Exists(ZipExtractFolder(zip)) && Window.GetWindow(this) is ExplorerWindow w) w.OpenTab(ZipExtractFolder(zip));
    }

    /// <summary>"Extract to" for a .zip: straight into the folder beside it (which then opens in a tab, but not for a redo). Nothing there is replaced.
    /// Static, so the history doesn't hold on to a closed tab. False when it was cancelled or failed as a whole.</summary>
    private static bool ExtractZip(IntPtr hwnd, string zip, string inner, HashSet<string>? names, Action<string> tell)
    {
        string dest = ZipExtractFolder(zip), name = Path.GetFileName(dest);
        Unzip.Result r;
        try
        {
            r = Unzip.Run(zip, inner, names, dest, there =>
            {
                string ask = $"{(there == 1 ? "1 file is" : $"{there:N0} files are")} already in \"{name}\". Nothing there is replaced.\n\nKeep both? (Yes: the new ones get a number. No: those are left out.)";
                if (App.TestMode) { Log.Info("Test unzip question (answered Yes): " + ask); return Unzip.Clash.KeepBoth; }
                return MessageBox.Show(ask, "Extract", MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
                {
                    MessageBoxResult.Yes => Unzip.Clash.KeepBoth, MessageBoxResult.No => Unzip.Clash.Skip, _ => Unzip.Clash.Cancel,
                };
            }, wrong => UI.Tools.ZipPasswordWindow.Ask(hwnd, zip, wrong));
        }
        catch (OperationCanceledException) { tell("Extracting was cancelled."); return false; }
        catch (Exception e) { tell("Couldn't extract: " + e.Message); return false; }
        if (r.Made.Count > 0)
            ActionHistory.Add($"Extracted {(r.Files == 1 ? "a file" : $"{r.Files:N0} files")} from {Path.GetFileName(zip)} to {name}",
                h => { var left = r.Made.Where(Path.Exists).ToList(); return left.Count > 0 && FileOperations.Delete(h, left); },
                h => ExtractZip(h, zip, inner, names, s => FastFileWork.Report("Redo", [Path.GetFileName(zip) + ": " + s])));
        if (r.Problems.Count > 0)
        {
            foreach (var p in r.Problems.Take(500)) Log.Warn($"Unzip {zip}: {p}");
            string say = $"{(r.Files == 1 ? "1 file was" : $"{r.Files:N0} files were")} extracted. {(r.Problems.Count == 1 ? "This one wasn't" : $"These {r.Problems.Count:N0} weren't")}:\n\n" +
                         string.Join("\n", r.Problems.Take(12)) + (r.Problems.Count > 12 ? $"\n… and {r.Problems.Count - 12:N0} more (see the log)" : "");
            if (App.TestMode) Log.Info("Test unzip message: " + say);
            else MessageBox.Show(say, "Extract", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        return true;
    }

    private string[]? ExtractOrSay(IReadOnlyList<FileItem> items)
    {
        try { return ZipFolder.Extract(items.Select(i => i.FullPath).ToList(), (zip, wrong) => UI.Tools.ZipPasswordWindow.Ask(Hwnd, zip, wrong)); }
        catch (OperationCanceledException) { StatusText.Text = "Cancelled."; return null; }
        catch (Exception e) { StatusText.Text = "Couldn't extract: " + e.Message; return null; }
    }

    /// <param name="woken">after a wake: runs once, never re-checking (a drive still reported asleep looped here)</param>
    private void ExecuteFor(string cmd, IReadOnlyList<FileItem> sel, bool woken = false)
    {
        // Ctrl+B, G and the rest on a phone or in the bin: only what their menus offer there
        if (cmd is "compress" or "pin" or "openterminal" or "openwith" or "showinexplorer" or "openhub" or "newtab" && InBin) return;
        // a --press key never writes the owner's clipboard, nor pastes what is on it
        if (KeyInput.Sent && cmd is "copy" or "cut" or "copypath" or "paste" or "pasteinto") { Log.Info($"Test clipboard: {cmd} of {sel.Count} (not touched)"); return; }
        if (sel.Any(i => i.IsDevice))   // a phone etc.: read-only; its files work through local copies (DeviceActions)
        {
            switch (cmd)
            {
                case "open": KeyInput.Plain(() => { foreach (var i in sel.Take(10)) OnItemActivated(i); }); return;   // a folder opens in this tab
                case "newtab": if (sel[0].IsDirectory && Window.GetWindow(this) is ExplorerWindow tw) tw.OpenTab(sel[0].FullPath); return;
            }
            if (DeviceActions.Run(cmd, sel, FileList, s => StatusText.Text = s)) return;
        }
        var paths = sel.Where(i => !i.IsVirtual).Select(i => i.FullPath).ToList();
        string? folder = Tab.IsVirtual ? null : Tab.Path;
        // file actions on a sleeping drive: wake it first (the shell would otherwise hold the window while it spins up)
        if (!woken && cmd is "open" or "openwith" or "compress" or "crop" or "paste" or "pasteinto" or "delete" or "permanentdelete" or "properties" or "newfolder" or "newfile" or "showinexplorer" or "openterminal" or "undo" or "redo"
            && (paths.Count > 0 ? paths : folder != null ? new List<string> { folder } : new()) is { Count: > 0 } touched && DriveState.AsleepDrives(touched).Length > 0
            // a folder opens from the index; one file for the viewer shows at once and wakes it from there
            && !(cmd == "open" && (sel.All(i => i.IsDirectory) || sel is [{ IsDirectory: false, InArchive: false } one] && OpensInViewer(one))))
        {
            // Properties on a sleeping drive: FileHub's own window from the index; its button wakes the drive for Windows' window
            if (cmd == "properties")
            {
                var w = new UI.Tools.PropertiesWindow(touched, () => WakeThen(touched, "show properties", () => ExecuteFor(cmd, sel, woken: true))) { Owner = Window.GetWindow(this) };
                App.Present(w);
                return;
            }
            if (cmd == "open") foreach (var i in sel.Where(i => !i.IsDirectory).Take(10)) FileOpenLog.Begin(i.FullPath);   // the clock, and "was asleep", from before the wake
            WakeThen(touched, cmd switch { "delete" or "permanentdelete" => "delete", "paste" or "pasteinto" => "paste", "properties" => "show properties", _ => cmd == "open" ? "open" : "run that" }, () => ExecuteFor(cmd, sel, woken: true));
            return;
        }
        if (InZip)
        {
            if (ZipCommand(cmd, sel)) return;
            switch (cmd)
            {
                case "copy": if (sel.Count > 0 && ExtractOrSay(sel) is { Length: > 0 } copied) FileOperations.CopyToClipboard(copied, false); return;
                case "zipextract":
                    if (AppSettings.Current.Explorer.FastFileWork && ZipFolder.TrySplit(Tab.Path, out var source, out var inner) && source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        ExtractZip(source, inner, sel);
                        return;
                    }
                    if (ZipFolder.TrySplit(Tab.Path, out var zip, out _) && ExtractOrSay(sel.Count > 0 ? sel : Tab.Items) is { Length: > 0 } all)
                    {
                        string dest = ZipExtractFolder(zip);
                        Directory.CreateDirectory(dest);
                        if (FileOperations.Copy(Hwnd, all, dest) && Window.GetWindow(this) is ExplorerWindow w) w.OpenTab(dest);
                    }
                    return;
                case "cut" or "newfile" or "properties" or "openterminal" or "showinexplorer" or "openwith" or "copypath" or "compress" or "pin":
                    return;
            }
        }
        switch (cmd)
        {
            case "open": KeyInput.Plain(() => { foreach (var i in sel.Take(10)) OnItemActivated(i, woken); }); break;
            case "crop": if (sel.Count == 1) { OpenInViewer(sel[0]); if (woken) Media.ViewNow(); Media.CropWhenShown(sel[0].FullPath); } break;
            case "openwith": if (paths.Count == 1 && !sel[0].IsDirectory) ShellUtil.OpenWith(paths[0], Hwnd); break;   // one file, as in the menu
            case "compress": Tools.CompressMenu.Zip(this, sel); break;
            case "pin": if (sel.Count == 1 && paths.Count == 1) { if (App.IsPinnedToStart(paths[0])) App.UnpinFromStart(paths[0]); else App.PinToStart(paths[0]); } break;
            case "newtab": if (sel.Count > 0 && sel[0].IsDirectory && Window.GetWindow(this) is ExplorerWindow ew) ew.OpenTab(sel[0].FullPath); break;
            case "newwindow": if (sel.Count > 0 && sel[0].IsDirectory) App.ShowExplorer(sel[0].FullPath, newWindow: true); break;
            case "cut": if (paths.Count > 0) FileOperations.CopyToClipboard(paths, true); break;
            case "copy": if (paths.Count > 0) FileOperations.CopyToClipboard(paths, false); break;
            case "paste": if (folder != null) PasteInto(folder); break;
            case "pasteinto": if (sel.Count == 1 && sel[0].IsDirectory) PasteInto(sel[0].FullPath); break;
            case "delete" or "permanentdelete" when InBin: if (RecycleBin.DeleteForever(Hwnd, BinItems(paths))) Tab.Refresh(); break;   // already recycled: for good
            case "delete": DeletePaths(paths, permanent: false); break;
            case "permanentdelete": DeletePaths(paths, permanent: true); break;
            case "restore": RestoreFromBin(BinItems(paths)); break;
            case "restoreall": RestoreFromBin(RecycleBin.Items()); break;
            case "emptybin": RecycleBin.Empty(Hwnd); if (InBin) Tab.Refresh(); break;
            case "recyclebin": Tab.Navigate(RecycleBin.Path); break;
            case "rename":
                if (sel.Count > 1 && !sel.Any(i => i.IsVirtual))
                {
                    var br = new BatchRenameWindow(paths) { Owner = Window.GetWindow(this) };
                    if (br.ShowDialog() == true)
                    {
                        WakeThen(paths, "rename", () =>
                        {
                            FileOperations.RenameMany(Hwnd, br.Plan);
                            var to = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            foreach (var (a, b) in br.Plan) to[a] = b;
                            Touched(to.Values.Concat(to.Keys), to);
                        });
                    }
                    FocusList();   // the dialog leaves the keyboard on the window: Ctrl+Z, arrows and Delete need the list
                }
                else FileList.BeginRename(sel.Count == 1 ? sel[0] : null);
                break;
            case "undo": if (ActionHistory.UndoLatest(Hwnd)) Touched(ExplorerTab.RecentlyGone); FocusList(); break;
            case "redo": if (ActionHistory.RedoLatest(Hwnd)) Touched(ExplorerTab.RecentlyGone); FocusList(); break;
            case "properties":
                if (paths.Count > 1 && Platform.ShellDrag.ShowProperties(paths)) break;   // several: Windows' one window with their totals
                if (paths.Count > 0) ShellUtil.ShowProperties(paths[0], Hwnd);
                else if (folder != null) ShellUtil.ShowProperties(folder, Hwnd);
                break;
            case "selectall": FileList.SelectAll(); break;
            case "preview": if (QuickPreviewOpen) CloseQuickPreview(); else OpenQuickPreview(); break;   // as the key does: a test's way in
            case "importdevice": if (Core.Shell.WpdService.IsWpd(Tab.Path)) App.Present(new UI.Tools.ImportDeviceWindow(Core.Shell.WpdService.Parse(Tab.Path).Pnp)); break;
            case "refresh": Refresh(); break;
            case "back": Tab.Back(); break;
            case "forward": Tab.Forward(); break;
            case "up": Tab.Up(); break;
            case "newfolder":
                if (folder != null && FileOperations.NewFolder(folder) is { } nf) Touched([nf], ready: () => _pendingSelect = _renameAfterLoad = nf);
                break;
            case "newfile":
                if (folder != null && FileOperations.NewFile(folder) is { } nfile) Touched([nfile], ready: () => _pendingSelect = _renameAfterLoad = nfile);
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
            case "compare": (Window.GetWindow(this) as ExplorerWindow)?.ToggleCompare(); break;
            case "zoomin": ZoomView(1); break;
            case "zoomout": ZoomView(-1); break;
            default:
                if (cmd.StartsWith("view:") && Enum.TryParse<ViewMode>(cmd[5..], out var vm)) Tab.SetView(vm);
                else if (cmd.StartsWith("group:")) Tab.SetGroupBy(cmd[6..]);
                else if (cmd.StartsWith("viewtree:") && Enum.TryParse<ViewMode>(cmd[9..], out var tv))
                    SetViewForTree(TreeRoot(sel, folder), tv);
                else if (cmd.StartsWith("sorttree:"))
                    // the same start order as picking the sort here; the sort already shown keeps its order
                    SetSortForTree(TreeRoot(sel, folder), SortLevel.Of(cmd[9..], string.Equals(Tab.SortBy, cmd[9..], StringComparison.OrdinalIgnoreCase) ? Tab.SortDescending : SortFields.StartDescending(cmd[9..])));
                else if (cmd.StartsWith("grouptree:"))
                    SetGroupForTree(TreeRoot(sel, folder), cmd[10..]);
                else if (cmd.StartsWith("sorttreedir:"))
                    SetSortForTree(TreeRoot(sel, folder), SortLevel.Ordered(Tab.Sort, cmd == "sorttreedir:desc"));
                else if (cmd.StartsWith("sort:")) PickSort(cmd[5..]);
                else if (cmd == "sorttreecurrent") SetSortForTree(TreeRoot(sel, folder), Tab.Sort.ToArray());
                else if (cmd == "sortdir:asc" || cmd == "sortdir:desc") Tab.SetSortLevels(SortLevel.Ordered(Tab.Sort, cmd == "sortdir:desc"));
                else if (cmd == "sortname") Tab.ResetSortToName();
                else if (cmd == "sortadvanced") OpenAdvancedSort();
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
