using System.IO;
using FileHub.Core.Shell;

namespace FileHub.Core;

/// <summary>Self-checks for fast deleting and the Recycle Bin's record format (temp files only).</summary>
public static partial class SelfTest
{
    /// <summary>"" when every case holds, else the ones that don't.</summary>
    private static string FastDeleteChecks()
    {
        var bad = new List<string>();
        void Must(bool ok, string what) { if (!ok) bad.Add(what); }

        // the record, byte for byte: 1,234 bytes, deleted at FILETIME 0x01DB000000000001, C:\a\ğ.txt (10 letters and the null)
        var when = DateTime.FromFileTimeUtc(0x01DB000000000001);
        Must(Convert.ToHexString(RecycleBin.Record(1234, when, @"C:\a\ğ.txt")) ==
             "0200000000000000" + "D204000000000000" + "010000000000DB01" + "0B000000" + "43003A005C0061005C001F012E0074007800740000" + "00", "$I bytes");
        Must(System.Text.RegularExpressions.Regex.IsMatch(RecycleBin.BinName(@"C:\x\a.tar.gz"), @"^[A-Z0-9]{6}\.gz$"), "bin name of a file");
        Must(System.Text.RegularExpressions.Regex.IsMatch(RecycleBin.BinName(@"C:\x\a.txt "), @"^[A-Z0-9]{6}\.txt$") && RecycleBin.BinName(@"C:\x\a.").Length == 6, "bin name of one ending in a space or dot");
        Must(System.Text.RegularExpressions.Regex.IsMatch(RecycleBin.BinName(@"C:\x.y\folder"), "^[A-Z0-9]{6}$"), "bin name of a folder");
        Must(RecycleBin.BinName(@"C:\x\a." + new string('e', 240)).Length == 6, "bin name with an endless extension");

        // what the fast way needs, and when the bin is no place at all
        const string me = "S-1-5-21-1-2-3-1001";
        const FileAttributes dir = FileAttributes.Directory, link = dir | FileAttributes.ReparsePoint;
        Must(RecycleBin.OwnBin(true, dir, dir, me, me) && RecycleBin.OwnBin(true, dir, dir, "S-1-5-32-544", me) && RecycleBin.OwnBin(true, dir, dir, "S-1-5-18", me), "a good bin");
        Must(!RecycleBin.OwnBin(false, dir, dir, me, me), "not NTFS");
        Must(!RecycleBin.OwnBin(true, dir, null, me, me) && !RecycleBin.OwnBin(true, null, null, me, me), "no bin folder yet");
        Must(!RecycleBin.OwnBin(true, link, dir, me, me) && !RecycleBin.OwnBin(true, dir, link, me, me), "a bin that is a link");
        Must(!RecycleBin.OwnBin(true, dir, dir, "S-1-5-21-1-2-3-1002", me) && !RecycleBin.OwnBin(true, dir, dir, null, me), "someone else's bin");
        var bin = new RecycleBin.DriveBin("C:", true, true, 1000, true) { Held = 600 };
        static string J((bool Fast, string? Why) j) => j.Why != null ? "no" : j.Fast ? "fast" : "windows";
        Must(J(RecycleBin.Judge(bin, 400, false)) == "fast", "fits exactly");
        Must(J(RecycleBin.Judge(bin, 401, false)) == "no", "no room left");
        Must(J(RecycleBin.Judge(bin, 1001, false)) == "no" && RecycleBin.Judge(bin, 1001, false).Why!.Contains("bigger"), "too big");
        Must(J(RecycleBin.Judge(bin with { On = false }, 1, false)) == "no", "bin off");
        Must(J(RecycleBin.Judge(bin with { Has = false }, 1, false)) == "no", "no bin");
        Must(J(RecycleBin.Judge(bin, 1, true)) == "no", "online only");
        Must(J(RecycleBin.Judge(bin with { Own = false }, 1, false)) == "windows" && J(RecycleBin.Judge(bin with { Own = false }, 301, false)) == "no", "for Windows' engine");
        Must(RecycleBin.DefaultMax(20L << 30) == (20L << 30) / 10 && RecycleBin.DefaultMax(240L << 30) == 14L << 30, "a bin's usual size");

        // what's left to Windows' own warnings
        var keep = new[] { @"C:\Users\me\Documents", @"C:\Program Files" };
        bool G(string p) => FastDelete.IsGuarded(p, @"C:\Windows", keep);
        Must(G(@"C:\") && G("C:") && G(@"\\?\D:\") && G(@"\\server\share") && G(@"\\server\share\") && G("::RecycleBin") && G("x.txt"), "drives and no paths");
        Must(G(@"C:\WINDOWS") && G(@"C:\Windows\System32\x.dll") && G(@"C:\x\..\Windows") && G(@"C:\Users") && G(@"c:\users\me\documents\") && G(@"C:\Program Files"), "Windows' folders");
        Must(!G(@"C:\Windows.old") && !G(@"C:\Users\me\Documents\a.txt") && !G(@"D:\a") && !G(@"\\server\share\a"), "ordinary paths");
        Must(string.Join("|", FastDelete.Outermost(new[] { @"C:\a\b", @"C:\a", @"C:\A\", @"C:\ab", @"C:\a\b\c" })) == @"C:\a|C:\ab", "each path once");
        Must(FastDelete.Normal(@"\\?\C:\a.\") == @"C:\a." && !FastDelete.Plain(@"C:\a.") && FastDelete.Plain(@"C:\a"), "names ending in a dot");

        // real files, in the temp folder
        string t = Path.Combine(Path.GetTempPath(), "FileHub-delete-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            string tree = Path.Combine(t, "tree"), target = Path.Combine(t, "target"), deep = tree;
            for (int i = 0; i < 6; i++) deep = Path.Combine(deep, new string((char)('a' + i), 60));   // over 300 letters
            Directory.CreateDirectory(deep); Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(target, "keep.txt"), "kept"); File.WriteAllText(Path.Combine(deep, "deep.txt"), "deep");
            for (int i = 0; i < 20; i++) File.WriteAllText(Path.Combine(tree, $"{i}.txt"), "12345");
            string locked = Path.Combine(tree, "read-only.txt"), junction = Path.Combine(tree, "junction");
            File.WriteAllText(locked, "x"); File.SetAttributes(locked, FileAttributes.ReadOnly);
            using (var mk = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{target}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!) mk.WaitForExit(5000);
            Must(File.Exists(Path.Combine(junction, "keep.txt")), "the junction was made");
            // "x." and "x" side by side: only the one asked for goes
            string dotted = Path.Combine(t, "x.");
            File.WriteAllText(FastDelete.Long(dotted), "dot"); File.WriteAllText(Path.Combine(t, "x"), "plain");

            var (size, room, online) = RecycleBin.Measure(tree);
            Must(size == 4 + 20 * 5 + 1 && room == 22 * 4096 && !online, $"measured without the link ({size}, {room})");
            Must(FastDelete.Run(IntPtr.Zero, new[] { tree, dotted }, null, silent: true) && !Directory.Exists(tree), "a tree is gone");
            Must(File.ReadAllText(Path.Combine(target, "keep.txt")) == "kept", "the junction's target stays");
            Must(!FastDelete.Exists(dotted) && File.ReadAllText(Path.Combine(t, "x")) == "plain", "x. is not x");

            // a stand-in bin: the record goes in and reads back, nothing is written over, and an item in use stays with no record left behind
            string myBin = Path.Combine(t, "bin"), item = Path.Combine(t, "item.txt"), used = Path.Combine(t, "used.txt");
            Directory.CreateDirectory(myBin); File.WriteAllText(item, "bytes"); File.WriteAllText(used, "used");
            int waits = 0;
            string? data = null;
            RecycleBin.Into(myBin, new[] { (item, 5L) }, ref waits, (_, to) => data = to);
            var back = data == null ? null : RecycleBin.ForDataPath(data);
            Must(back is { Size: 5 } && back.OriginalPath == item && File.ReadAllText(back.DataPath) == "bytes" && !File.Exists(item), "into the bin and read back");
            File.WriteAllBytes(Path.Combine(myBin, "$IABCDEF.txt"), RecycleBin.Record(900, when, @"C:\restored.txt"));   // its item was restored by Explorer
            Must(RecycleBin.Held(myBin) == 5, "what the bin holds");
            using (new FileStream(used, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                string other = Path.Combine(t, "other.txt"); File.WriteAllText(other, "goes");
                var went = new List<string?>();
                RecycleBin.Into(myBin, new[] { (used, 4L), (Path.Combine(t, "not there"), 4L), (other, 4L) }, ref waits, (_, to) => went.Add(to));
                Must(went is [null, null, { } o] && File.ReadAllText(o) == "goes" && File.Exists(used) && Directory.GetFiles(myBin).Length == 5, "in use: stays, no record, and the others go");
            }

            // cancelled on the way: what's left is whole, and Windows' engine doesn't finish the job
            string many = Path.Combine(t, "many");
            Directory.CreateDirectory(many);
            for (int i = 0; i < 400; i++) File.WriteAllText(Path.Combine(many, $"{i}.txt"), "whole");
            var (ok, before) = FileJob.Run("Deleting", new[] { many }, job =>
            {
                new Thread(() => { SpinWait.SpinUntil(() => job.DoneItems >= 5, 5000); job.Cancel(); }) { IsBackground = true }.Start();
                bool all = FastDelete.Run(IntPtr.Zero, new[] { many }, job, silent: true);
                return (all, job.DoneItems);
            });
            Must(ok ? !Directory.Exists(many) : before < 401 && Directory.Exists(many) && Directory.GetFiles(many).All(f => new FileInfo(f).Length == 5), "cancelled halfway");
            Must(FileJob.Run("Deleting", new[] { target }, job => { job.Cancel(); return !FastDelete.Run(IntPtr.Zero, new[] { target }, job, true) && RecycleBin.Send(new[] { target }, job) is { Done.Count: 0, Left.Count: 1 }; })
                 && File.Exists(Path.Combine(target, "keep.txt")), "cancelled before it began");
        }
        catch (Exception e) { bad.Add(e.ToString()); }
        finally { try { Directory.Delete(t, true); } catch { } }
        return string.Join("; ", bad);
    }
}
