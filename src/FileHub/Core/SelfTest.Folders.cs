using System.IO;
using Microsoft.Data.Sqlite;
using FileHub.Core.Database;
using FileHub.UI.Common;
using FileHub.UI.Explorer;

namespace FileHub.Core;

/// <summary>Self-checks for opening folders: saved views kept in memory, and lists changed at once after FileHub's own file work (temp files only).</summary>
public static partial class SelfTest
{
    /// <summary>"" when every case holds against a temp meta.db, else the ones that don't.</summary>
    private static string FolderViews()
    {
        var bad = new List<string>();
        void Must(bool ok, string what) { if (!ok) bad.Add(what); }
        string dir = Path.Combine(Path.GetTempPath(), "FileHub-selftest-views-" + Environment.ProcessId), file = Path.Combine(dir, "meta.db");
        try
        {
            using (var db = new MetaDb(file))
            {
                db.SetFolderView(@"C:\a", "1"); db.SetFolderView(@"C:\A", "2"); db.SetFolderView(@"C:\b", "3"); db.SetFolderView(@"E:\x\y", "4");
                db.SetFolderView(@"C:\b", null);
                Must(db.ViewsInMemory && db.GetFolderView(@"C:\nothing") == null, "none is remembered");
            }
            using (var db = new MetaDb(file))
            {
                Must(db.ListFolderViews().Count == 3 && db.ViewsInMemory, "loaded at start");
                Must(db.GetFolderView(@"c:\A") == "2" && db.GetFolderView(@"C:\b") == null, "the newest of two spellings, and a forgotten one");
                db.UpdateFolderViews([@"C:\a", @"C:\new"], old => old + "+");
                Must(db.GetFolderView(@"C:\a") == "2+" && db.GetFolderView(@"C:\new") == "+", "many at once");
                db.MovePrefix(@"E:\", @"F:\");
                Must(db.GetFolderView(@"E:\x\y") == null && db.GetFolderView(@"F:\x\y") == "4", "a drive under a new letter");
                db.SetFolderView(@"C:\a", null);
                Must(!db.ListFolderViews().Any(p => p.Equals(@"C:\a", StringComparison.OrdinalIgnoreCase)), "forgotten in both spellings");
                db.Recover();
                Must(db.GetFolderView(@"F:\x\y") == "4" && db.ListFolderViews().Count == 2, "carried over to a fresh database");
            }
            using (var db = new MetaDb(file))
            {
                _ = db.ListFolderViews();
                Must(db.GetFolderView(@"F:\x\y") == "4" && db.GetFolderView(@"E:\x\y") == null, "kept over a restart");
                db.ClearFolderViews();
                Must(db.GetFolderView(@"F:\x\y") == null && db.ListFolderViews().Count == 0, "all forgotten");
            }
        }
        catch (Exception ex) { bad.Add(ex.ToString()); }
        finally { SqliteConnection.ClearAllPools(); try { Directory.Delete(dir, true); } catch { } }
        return string.Join("; ", bad);
    }

    /// <summary>What a list shows after touched items are merged in ("-" = nothing to change, "*" = to be sorted again).</summary>
    private static string Merged(string? folder, string shown, string now, string renamed = "")
    {
        static FileItem Item(string p) => FileItem.FromPath(p);   // none of these is on disk: name and path only
        var list = shown.Split(' ').Select(Item).ToList();
        var touched = new Dictionary<string, FileItem?>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in now.Split(' ')) touched[t.TrimStart('!')] = t[0] == '!' ? null : Item(t);   // "!" = gone
        var to = renamed.Length == 0 ? null : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [renamed.Split('>')[0]] = renamed.Split('>')[1] };
        var next = ExplorerTab.Merge(list, folder, touched, to, out bool sort);
        return next == null ? "-" : string.Join(" ", next.Select(i => i.FullPath)) + (sort ? "*" : "");
    }

    private static void FolderChecks()
    {
        Eq("folder views in memory", FolderViews, "");
        Eq("list after a delete", () => Merged(@"Q:\f", @"Q:\f\a Q:\f\b Q:\f\c", @"!Q:\f\B"), @"Q:\f\a Q:\f\c");
        Eq("list after a failed delete", () => Merged(@"Q:\f", @"Q:\f\a Q:\f\b", @"Q:\f\b"), "-");
        Eq("list after a rename", () => Merged(@"Q:\f", @"Q:\f\a Q:\f\b", @"!Q:\f\a Q:\f\z"), @"Q:\f\b Q:\f\z*");
        Eq("list after a rename of only the case", () => Merged(@"Q:\f", @"Q:\f\a Q:\f\b", @"Q:\f\A"), @"Q:\f\A Q:\f\b*");
        Eq("list after a paste elsewhere", () => Merged(@"Q:\f", @"Q:\f\a", @"Q:\g\a Q:\f\sub\b"), "-");
        Eq("list of a drive's root", () => Merged(@"Q:\", @"Q:\a", @"Q:\b"), @"Q:\a Q:\b*");
        Eq("a changed folder reloads", () => string.Join(" ", ExplorerTab.ReloadIn(1000, 1000, 1000), ExplorerTab.ReloadIn(1200, 1000, 1100), ExplorerTab.ReloadIn(1400, 1000, 1100), ExplorerTab.ReloadIn(1900, 1000, 1890), ExplorerTab.ReloadIn(2000, 1000, 1999)), "300 200 0 100 0");   // after 300 ms of quiet, or a second of changes that never stop
        Eq("search results after a folder's delete", () => Merged(null, @"Q:\f\a Q:\g\b Q:\f\s\c", @"!Q:\f Q:\new"), @"Q:\g\b");
        Eq("search results after a rename", () => Merged(null, @"Q:\f\a Q:\g\b", @"!Q:\f\a Q:\f\z", @"Q:\f\a>Q:\f\z"), @"Q:\f\z Q:\g\b");
    }
}
