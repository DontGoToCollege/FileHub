using FileHub.Core.Settings;

namespace FileHub.Core;

/// <summary>Self-checks for tags and settings following drive moves (in memory, made-up drives).</summary>
public static partial class SelfTest
{
    private static string DriveMoves()
    {
        var bad = new List<string>();
        void Must(bool ok, string what) { if (!ok) bad.Add(what); }
        const string A = @"::a|NTFS|1\", B = @"::b|NTFS|2\";
        var t = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\"] = "Red", [@"d:\x\a.txt"] = "Blue", [@"E:\b.txt"] = "Green", [@"C:\c"] = "Grey",
        };
        var s = new AppSettings();
        s.Explorer.QuickAccess = [@"D:\q", @"E:\q"];
        s.Explorer.RecentFolders = [@"d:\r"];
        s.Explorer.LastTabs = [@"D:\t", "::Home"];
        s.Explorer.FolderViews[@"D:\v"] = new FolderView();
        s.ContextMenu.FavoriteFolders = [@"D:\f"];
        s.Associations["txt"] = @"D:\n.exe";
        s.StartMenu.Pinned = [new PinnedItem { Path = @"D:\p.exe" }, new PinnedItem { Path = "::Hub" }];
        s.Taskbar.Pins = [@"D:\p.lnk"];
        s.Taskbar.TaskOrder = [@"pin:D:\p.lnk", "Some.App"];
        s.Index.Roots = [@"D:\", @"D:\music"];
        s.Index.CompactDrives = [@"D:\", @"E:\"]; s.Index.CompactCursor = @"D:\m\z.jpg";
        s.Index.WebpDrives[@"D:\"] = 80; s.Index.WebpDrives[@"E:\"] = 70;
        void Move(string from, string to) { Shell.Tags.Carry(t, from, to); DriveMove.Apply(s, from, to); }
        string Tags() => string.Join(" ", t.Select(kv => kv.Key + "=" + kv.Value).Order(StringComparer.Ordinal));

        // D: and E: swap letters, the way the drive sync does it: both parked, then each to its new letter
        Move(@"D:\", A); Move(@"E:\", B);
        Must(Tags() == @"::a|NTFS|1\=Red ::a|NTFS|1\x\a.txt=Blue ::b|NTFS|2\b.txt=Green C:\c=Grey", "parked tags: " + Tags());
        Must(s.Explorer.QuickAccess[0] == A + "q" && DriveMove.IsParked(s.Explorer.LastTabs[0]) && !DriveMove.IsParked("::Home") && s.Index.CompactCursor == A + @"m\z.jpg", "parked settings");
        Move(A, @"E:\"); Move(B, @"D:\");
        Must(Tags() == @"C:\c=Grey D:\b.txt=Green E:\=Red E:\x\a.txt=Blue", "swapped tags: " + Tags());
        string got = string.Join(" ", s.Explorer.QuickAccess.Concat(s.Explorer.RecentFolders).Concat(s.Explorer.LastTabs).Concat(s.Explorer.FolderViews.Keys)
            .Concat(s.ContextMenu.FavoriteFolders).Append(s.Associations["txt"]).Concat(s.StartMenu.Pinned.Select(p => p.Path)).Concat(s.Taskbar.Pins!).Concat(s.Taskbar.TaskOrder));
        Must(got == @"E:\q D:\q E:\r E:\t ::Home E:\v E:\f E:\n.exe E:\p.exe ::Hub E:\p.lnk pin:E:\p.lnk Some.App", "swapped settings: " + got);
        Must(s.Index.Roots.SequenceEqual([@"D:\", @"E:\music"]) && s.Index.CompactDrives.SequenceEqual([@"E:\", @"D:\"]) && s.Index.CompactCursor == @"E:\m\z.jpg"
            && s.Index.WebpDrives[@"E:\"] == 80 && s.Index.WebpDrives[@"D:\"] == 70, "swapped index settings");

        // a tag already at the new path is another drive's: kept aside, never overwritten
        t[@"G:\b.txt"] = "Purple";
        Move(@"D:\", @"G:\");
        Must(t[@"G:\b.txt"] == "Green" && t[@"::displaced\G:\b.txt"] == "Purple" && t.Count == 5, "clash: " + Tags());

        // another drive sits on the old letter: what's on it stays, the drive's own root and index settings go, nothing is lost
        t = new(StringComparer.OrdinalIgnoreCase) { [@"E:\"] = "Red", [@"E:\mine.txt"] = "Blue", [@"E:\stick.txt"] = "Green" };
        s = new AppSettings();
        s.Explorer.QuickAccess = [@"E:\stick.txt", @"E:\mine.txt"];
        s.Index.Excludes = [@"E:\stick.txt"];
        Func<string, bool> onStick = p => p == @"E:\stick.txt";
        Shell.Tags.Carry(t, @"E:\", @"F:\", onStick);
        DriveMove.Apply(s, @"E:\", @"F:\", onStick);
        Must(Tags() == @"E:\stick.txt=Green F:\=Red F:\mine.txt=Blue", "tags beside another drive: " + Tags());
        Must(s.Explorer.QuickAccess.SequenceEqual([@"E:\stick.txt", @"F:\mine.txt"]) && s.Index.Excludes[0] == @"F:\stick.txt", "settings beside another drive: " + string.Join(" ", s.Explorer.QuickAccess));

        // which those are is asked of the disk
        string here = System.IO.Path.GetTempFileName(), root = System.IO.Path.GetPathRoot(here)!;
        try
        {
            var stays = DriveMove.Stays(root);
            Must(stays(here) && !stays(here + ".gone") && !stays(root) && !DriveMove.Stays(@"::k\")(@"::k\x"), "what stays is what's there");
        }
        finally { System.IO.File.Delete(here); }
        return string.Join("; ", bad);
    }
}
