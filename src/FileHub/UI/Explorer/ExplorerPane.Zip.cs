using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FileHub.Core.Shell;
using FileHub.Platform;
using FileHub.UI.Common;
using FileHub.UI.Tools;

namespace FileHub.UI.Explorer;

/// <summary>Changing a .zip that's open as a folder: paste, drop, rename, delete and New folder in it (Core\Shell\ZipEdit does the work).</summary>
public partial class ExplorerPane
{
    private const string ReadOnlyArchive = "Only .zip files can be changed from inside. This one is read-only here: extract it to change its files.";

    /// <summary>The .zip a path is in (its top too) and where in it; false for a real folder. For the other archives it says they're read-only.</summary>
    private bool InsideZip(string path, out string? zip, out string inner)
    {
        zip = null;
        if (!ZipFolder.IsAt(path, out string archive, out inner)) return false;
        if (archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) zip = archive; else StatusText.Text = ReadOnlyArchive;
        return true;
    }

    /// <summary>The open archive hides its names: asks for its password once it's on screen, then lists it. Cancel goes back to where the tab was.</summary>
    private void AskPassword()
    {
        if (!Tab.NamesLocked || !IsVisible || !ZipFolder.TrySplit(Tab.Path, out string zip, out _)) return;
        Tab.NamesLocked = false;
        string path = Tab.Path;
        try { FileJob.Run("Opening " + Path.GetFileName(zip), new[] { zip }, job => ZipPassword.With(zip, wrong => job.Ask(() => ZipPasswordWindow.Ask(Hwnd, zip, wrong)), password => ZipFolder.Entries(zip, password))); }
        catch (OperationCanceledException) { if (Tab.Path == path && Tab.CanGoBack) Tab.Back(); return; }
        catch (Exception ex) { StatusText.Text = ex.Message; return; }
        if (Tab.Path == path) Tab.Navigate(path, record: false);
    }

    /// <summary>The right-click entries that change a zip; none in the other archives.</summary>
    private void AddZipEntries(IReadOnlyList<FileItem> sel, Action<string, string> add)
    {
        if (!ZipFolder.IsAt(Tab.Path, out string zip, out _) || !zip.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return;
        bool paste = FileOperations.ClipboardHasFiles();
        if (sel.Count == 0) { if (paste) add("Paste", "paste"); add("New folder", "newfolder"); return; }
        if (paste && sel is [{ IsDirectory: true }]) add("Paste into folder", "pasteinto");
        if (sel.Count == 1) add("Rename", "rename");
        add("Delete", "delete");
    }

    /// <summary>A command in an open archive that would change it; false when it's another one.</summary>
    private bool ZipCommand(string cmd, IReadOnlyList<FileItem> sel)
    {
        switch (cmd)
        {
            case "undo": if (ActionHistory.UndoLatest(Hwnd)) Touched(ExplorerTab.RecentlyGone); FocusList(); return true;
            case "redo": if (ActionHistory.RedoLatest(Hwnd)) Touched(ExplorerTab.RecentlyGone); FocusList(); return true;
            case "paste": PasteInto(Tab.Path); return true;
            case "pasteinto": if (sel is [{ IsDirectory: true }]) PasteInto(sel[0].FullPath); return true;
            case "delete" or "permanentdelete" or "rename" or "newfolder": break;
            default: return false;
        }
        if (!InsideZip(Tab.Path, out var zip, out string inner) || zip == null) return true;
        string name = Path.GetFileName(zip);
        switch (cmd)
        {
            case "newfolder": EditZip(zip, new() { NewFolderIn = inner }, "New folder in " + name, $"Created a folder in {name}", nameIt: true); break;
            case "rename": if (sel.Count > 1) StatusText.Text = "Inside a zip, one item is renamed at a time."; else FileList.BeginRename(sel.Count == 1 ? sel[0] : null); break;
            case "delete" or "permanentdelete" when sel.Count > 0:
                EditZip(zip, new() { Delete = sel.Select(i => InnerPath(zip, i.FullPath)).ToList() }, "Deleting from " + name, $"Deleted {(sel.Count == 1 ? "an item" : $"{sel.Count:N0} items")} in {name}: {ActionHistory.Names(sel.Select(i => i.FullPath))}");
                break;
        }
        return true;
    }

    private static string InnerPath(string zip, string path) => path[zip.Length..].Trim('\\').Replace('\\', '/');

    private void RenameInZip(FileItem item, string newName)
    {
        if (!InsideZip(item.FullPath, out var zip, out string inner) || zip == null) return;
        WakeThen(new[] { zip }, "rename", () => EditZip(zip, new() { Rename = (inner, newName) }, "Renaming in " + Path.GetFileName(zip), $"Renamed \"{ActionHistory.Names(new[] { item.FullPath }, 60)}\" to \"{newName}\" in {Path.GetFileName(zip)}"));
    }

    /// <summary>Pastes the clipboard's files when the folder is in an archive; false when it isn't. A cut's originals go to the Recycle Bin once they're in the zip.</summary>
    private bool PasteIntoZip(string folder)
    {
        if (!InsideZip(folder, out var zip, out string inner)) return false;
        if (zip == null) return true;
        try
        {
            if (!Clipboard.ContainsFileDropList()) return true;
            var files = Clipboard.GetFileDropList().Cast<string>().ToList();
            bool move = Clipboard.GetDataObject()?.GetData("Preferred DropEffect") is MemoryStream { Length: >= 4 } m && (m.ToArray()[0] & (int)DragDropEffects.Move) != 0;
            if (AddToZip(zip, inner, files, move) && move) Clipboard.Clear();
        }
        catch (System.Runtime.InteropServices.ExternalException ex) { Log.Warn("Paste into a zip: " + ex.Message); StatusText.Text = "Couldn't read the clipboard."; }
        return true;
    }

    /// <summary>Drops files into the archive a folder is in; false when it's in none.</summary>
    private bool DropIntoZip(string[] files, string target, bool move)
    {
        if (!InsideZip(target, out var zip, out string inner)) return false;
        // after the drop returns, as for a folder; what was dragged out of an archive is a temporary copy, not worth the bin
        if (zip != null) Dispatcher.BeginInvoke(() => WakeThen(files.Append(zip).ToList(), "add to the zip", () =>
            AddToZip(zip, inner, files, move && !files.Any(f => FastCopy.Inside(f, Path.Combine(Path.GetTempPath(), "FileHub-zip"))))), DispatcherPriority.Background);
        return true;
    }

    private bool AddToZip(string zip, string inner, IReadOnlyList<string> files, bool move)
    {
        if (files.Count == 0) return false;
        string name = Path.GetFileName(zip), what = ActionHistory.Count(files), names = ActionHistory.Names(files);
        return EditZip(zip, new() { Add = (inner, files, move) }, $"{(move ? "Moving" : "Copying")} {what} to {name}", $"{(move ? "Moved" : "Copied")} {what} to {name}: {names}", files);
    }

    /// <summary>Runs an edit and shows the zip as it is now, with what was made selected. True when all of it was done.</summary>
    private bool EditZip(string zip, ZipChange change, string title, string history, IReadOnlyList<string>? files = null, bool nameIt = false)
    {
        if (EditZip(Hwnd, zip, FastCopy.Inside(Tab.Path, zip) ? ZipFolder.SeenAt(Tab.Path) : null, change, title, history, files, s => StatusText.Text = s) is not { } r) return false;
        if (!r.Changed) return true;
        string? select = r.Made is { } made ? zip + "\\" + made.Replace('/', '\\') : null;
        Touched(r.Moved.Select(m => m.From).Append(zip), ready: () => { if (select == null) return; _pendingSelect = select; if (nameIt) _renameAfterLoad = select; });
        ZipShown(zip, except: Tab);
        return r.Left.Count + r.Stayed.Count == 0;
    }

    /// <summary>The edit itself: says what didn't go as asked and remembers how to take it back and do it again. Null when nothing was changed.
    /// Static, so the history doesn't hold on to a closed tab.</summary>
    private static ZipEdit.Result? EditZip(IntPtr hwnd, string zip, Found? seen, ZipChange change, string title, string history, IReadOnlyList<string>? files, Action<string> tell)
    {
        string name = Path.GetFileName(zip);
        FastCopyOptions Options(FileJob job) => new()
        {
            Clashes = c => job.Ask(() => FileClashWindow.Ask(hwnd, c)),
            ReplaceForGood = _ => job.Ask(() => FileReportWindow.Confirm(hwnd, "The Recycle Bin can't take the old zip", "A changed zip takes the old one's place, and the old one would be deleted for good:", new[] { zip }, "Replace for good", "Keep the old")),
        };
        Found? was = FastCopy.SafeStat(zip);
        ZipEdit.Result r;
        try
        {
            r = FileJob.Run(title, (files ?? Array.Empty<string>()).Append(zip), job => { ZipPassword.RefuseEdit(zip); return ZipEdit.Run(job, zip, seen, change, left => FileReportWindow.Confirm(hwnd, title,
                left.Count == 1 ? "This couldn't be read, so it can't go into the zip:" : $"These {left.Count:N0} couldn't be read, so they can't go into the zip:", left, "Go on without " + (left.Count == 1 ? "it" : "them"), "Leave the zip as it is"), Options(job)); });
        }
        catch (OperationCanceledException) { tell($"Cancelled. {name} is as it was."); return null; }
        catch (Exception ex)
        {
            Log.Warn($"{title}: {ex}");
            string why = ex is IOException or InvalidDataException && (ex.HResult & 0xFFFF) is not (32 or 33 or 39 or 112) ? ex.Message : ZipWriter.Why(ex);
            FileReportWindow.Show(title, new[] { $"{name} wasn't changed: {why.TrimEnd('.')}." });
            ZipShown(zip);
            return null;
        }
        if (!r.Changed) return r;
        ActionHistory.Add(history + (r.Left.Count + r.Stayed.Count > 0 ? " (not all of it)" : ""), r.Bin == null || was is not { } before ? null : h =>
        {
            string? why;
            try { why = FileJob.Run("Undoing", new[] { zip }, job => ZipEdit.Undo(job, zip, before, r, new())); }
            catch (OperationCanceledException) { return false; }
            catch (Exception ex) { Log.Error("Undo in a zip", ex); why = "Undo stopped: " + ex.Message; }
            if (why != null) FileReportWindow.Show("Undo", new[] { why });
            ZipShown(zip);
            _ = ExplorerTab.FilesTouched(r.Moved.Select(m => m.From).Append(zip));
            return why == null;
        }, h =>
        {
            // the names are looked up again in the zip as it is by then
            if (EditZip(h, zip, null, change, title, history, files, s => FastFileWork.Report("Redo", [s])) is not { } again) return;
            ZipShown(zip);
            _ = ExplorerTab.FilesTouched(again.Moved.Select(m => m.From).Append(zip));
        });
        var lines = new List<string>();
        void Say(string head, IReadOnlyList<string> more) { if (more.Count == 0) return; if (lines.Count > 0) lines.Add(""); lines.Add(head); lines.AddRange(more); }
        Say("Not in the zip:", r.Left);
        Say("Originals that weren't removed:", r.Stayed);
        Say("Good to know:", r.Notes);
        if (lines.Count > 0) { Log.Warn($"{title}: {string.Join(" | ", lines.Take(50))}"); FileReportWindow.Show(title, lines); }
        return r;
    }

    /// <summary>--pane-files: what needs a mouse, a menu or the clipboard, for tests. copy|move: a drop on a folder; rename: a listed item; delete: listed items; compress, convert: the menu entries.</summary>
    public void TestFiles(string how, string path, string[] what)
    {
        switch (how)
        {
            case "copy" or "move": OnFilesDropped(what, path, how == "move"); break;
            case "rename": if (Tab.Items.FirstOrDefault(i => i.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase)) is { } item) OnRename(item, what[0]); else Log.Warn("--pane-files rename: not listed: " + path); break;
            case "delete": ExecuteFor("delete", Tab.Items.Where(i => i.FullPath == path || what.Contains(i.FullPath)).ToList()); break;
            case "compress": CompressMenu.Run(Hwnd, what, path); break;
            case "lock": CompressMenu.RunLocked(Hwnd, what, path); break;   // path: without its ending
            case "take": Log.Info($"Test taken out: {string.Join(" | ", ExtractOrSay(Tab.Items.Where(i => i.FullPath == path || what.Contains(i.FullPath)).ToList()) ?? Array.Empty<string>())}"); break;   // what Copy, a drag and opening a file do first
            case "convert":   // <listed file> <format> [more listed files]: the entry of the menu itself, pressed
            {
                var menu = new System.Windows.Controls.ContextMenu();
                ConvertMenu.AddTo(menu, this, Tab.Items.Where(i => i.FullPath == path || what.Contains(i.FullPath)).ToList());
                var entries = menu.Items.OfType<System.Windows.Controls.MenuItem>().SelectMany(m => m.Items.OfType<System.Windows.Controls.MenuItem>()).ToList();
                Log.Info("Test convert menu: " + string.Join(" | ", entries.Select(m => m.Header)));
                entries.FirstOrDefault(m => ((string)m.Header).StartsWith(ConvertPlan.Formats.First(f => f.Ext == what[0]).Name))?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                break;
            }
        }
        Log.Info($"Test pane files {how} {path}: status \"{StatusText.Text}\", last action \"{ActionHistory.Entries.FirstOrDefault()?.Text}\"");
    }

    /// <summary>Every open tab showing something in this zip reads it again.</summary>
    private static void ZipShown(string zip, ExplorerTab? except = null)
    {
        foreach (var t in Application.Current.Windows.OfType<ExplorerWindow>().SelectMany(w => w.Tabs).Select(t => t.Tab).Where(t => t != except && !t.IsSearch && !t.IsVirtual && FastCopy.Inside(t.Path, zip)).ToList()) t.Refresh();
    }
}
