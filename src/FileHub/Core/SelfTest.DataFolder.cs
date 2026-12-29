using System.IO;
using FileHub.Platform;

namespace FileHub.Core;

/// <summary>Self-checks for changing the data folder: what is refused, where things would go (temp files only).</summary>
public static partial class SelfTest
{
    /// <summary>"" when every case holds, else the ones that don't.</summary>
    private static string DataFolderDecisions()
    {
        var bad = new List<string>();
        void Must(bool ok, string what) { if (!ok) bad.Add(what); }
        string root = Path.Combine(Path.GetTempPath(), "FileHub-selftest-data-" + Environment.ProcessId);
        try
        {
            string Make(string dir, int version = 1, string? marker = null, int schema = 2)
            {
                dir = Path.Combine(root, dir);
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "settings.json"), $$$"""{"Version":{{{version}}},"General":{},"Index":{},"StartMenu":{"Pinned":[{"Path":"E:\\Was & é\\FileHub-Data\\Pins\\a.lnk"}]}}""");
                if (marker != null) File.WriteAllText(Path.Combine(dir, "filehub-data.json"), $$"""{"Version":"{{marker}}","Folder":"X:\\Before\\FileHub-Data"}""");
                var head = new byte[100];
                "SQLite format 3\0"u8.CopyTo(head);
                System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(60), schema);
                File.WriteAllBytes(Path.Combine(dir, "meta.db"), head);
                return dir;
            }
            string now = Make(@"app\FileHub-Data"), good = Make(@"old\FileHub-Data"), empty = Path.Combine(root, "empty"), full = Path.Combine(root, "full");
            string portable = Path.Combine(root, @"app\FileHub-Data"), elsewhere = Path.Combine(root, @"usb\FileHub-Data");
            Directory.CreateDirectory(empty); Directory.CreateDirectory(Path.Combine(full, "FileHub-Data"));
            File.WriteAllText(Path.Combine(full, @"FileHub-Data\mine.txt"), "x");
            (string? Error, string Source, string Target) C(DataOp op, string folder, string? current = null) => DataFolder.Check(op, folder, current ?? now, portable);

            Must(C(DataOp.Move, empty) is { Error: null } m && m.Target == Path.Combine(empty, "FileHub-Data") && m.Source == now, "a move goes into a FileHub-Data inside the picked folder");
            Must(C(DataOp.Move, Path.Combine(empty, "FileHub-Data")).Target == Path.Combine(empty, "FileHub-Data"), "a picked FileHub-Data folder is itself the target");
            Must(DataFolder.Check(DataOp.Move, empty, now, portable, exact: true).Target == empty, "a recorded target is taken as it is");
            Must(C(DataOp.Move, full).Error != null && C(DataOp.Copy, full).Error != null, "a target with files is refused");
            Must(C(DataOp.Copy, now).Error != null && C(DataOp.Copy, Path.Combine(now, "sub")).Error != null && C(DataOp.Move, "relative").Error != null, "the data folder itself, inside it, and a part path are refused");
            Must(C(DataOp.Use, good) is { Error: null } u && u.Source == good && u.Target == good, "an existing folder is used where it is");
            Must(C(DataOp.Use, Path.Combine(root, "old")).Source == good, "its parent finds the FileHub-Data inside");
            Must(C(DataOp.Use, empty).Error != null && C(DataOp.Use, Path.Combine(full, "FileHub-Data")).Error != null && C(DataOp.Use, now).Error != null, "not FileHub data, or in use already, is refused");
            Must(C(DataOp.Use, Make("n1", version: 999)).Error?.Contains("newer") == true, "newer settings are refused");
            Must(C(DataOp.Use, Make("n2", marker: "999.0.0")).Error?.Contains("newer") == true, "data last used by a newer FileHub is refused");
            Must(C(DataOp.Bring, Make("n3", schema: 3)).Error?.Contains("newer") == true, "a newer database is refused");
            string broken = Make("broken");
            File.WriteAllText(Path.Combine(broken, "meta.db"), "not a database");
            Must(C(DataOp.Use, broken).Error?.Contains("damaged") == true, "a damaged database is refused");
            using (new FileStream(Path.Combine(good, "meta.db"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                Must(C(DataOp.Bring, good, elsewhere).Error != null, "a database another program writes is refused");
            Must(C(DataOp.Bring, good, elsewhere) is { Error: null } b && b.Target == portable + " (2)", "copying here never takes a folder that has files");
            Directory.Delete(portable, true);
            Must(C(DataOp.Bring, good, elsewhere).Target == portable, "copying here goes beside the exe when that's free");

            Must(DataFolder.OldFolders(good).SequenceEqual(new[] { @"E:\Was & é\FileHub-Data" }), "older data's place is read off its pins");
            Must(DataFolder.OldFolders(Make("n4", marker: "0.3.1")).SequenceEqual(new[] { @"X:\Before\FileHub-Data" }), "the marker says where data was last used");
            Must(string.Join("", new[] { "settings.json", @"backups\tags-1.json", "index.fhdb", "meta.db-wal", "ocr.db", "thumbs.db", @"logs\a.log", @"mpv\x" }.Select(DataFolder.PartOf)) == "00122345", "each file counts in its part");
            Must(DataFolder.MayBin(@"D:\x\FileHub-Data", @"C:\L\FileHub") && DataFolder.MayBin(@"C:\L\FileHub", @"C:\L\FileHub") && !DataFolder.MayBin(@"D:\My stuff", @"C:\L\FileHub"), "only FileHub's own folder is ever binned");
        }
        catch (Exception e) { bad.Add(e.ToString()); }
        finally { try { Directory.Delete(root, true); } catch { } }
        return string.Join("; ", bad);
    }
}
