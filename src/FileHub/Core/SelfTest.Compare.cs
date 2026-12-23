using System.IO;
using FileHub.Core.Indexing;
using FileHub.Core.Shell;

namespace FileHub.Core;

/// <summary>Self-checks for comparing two folders: an index made in memory (as a sleeping drive is compared), then real temp folders.</summary>
public static partial class SelfTest
{
    /// <summary>The marks of one comparison, "name=Kind" for each side.</summary>
    private static string Marks(FolderCompare c)
    {
        if (!c.Items()) return "can't";
        c.Folders();
        static string Side(Dictionary<string, CompareMark> m) => string.Join(" ", m.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase).Select(x => x.Key + "=" + x.Value.Kind));
        return Side(c.Left) + " | " + Side(c.Right);
    }

    private static string CompareByIndex(string left, string right)
    {
        // "name:seconds:size", folders "name(…)", "@" = a link, "!" = a folder the index leaves out
        var ix = new FileIndex(64);
        int root = ix.AddRoot(@"Q:\");
        long now = L(2026, 5, 1).ToUniversalTime().Ticks;
        void Fill(int parent, string text)
        {
            for (int i = 0; i < text.Length;)
            {
                if (text[i] == ' ') { i++; continue; }
                int end = text.IndexOfAny([' ', '('], i) is >= 0 and var e ? e : text.Length;
                string word = text[i..end];
                if (end < text.Length && text[end] == '(')
                {
                    int close = end, depth = 0;
                    do { depth += text[close] == '(' ? 1 : text[close] == ')' ? -1 : 0; close++; } while (depth > 0);
                    int id = ix.Add(word.TrimStart('@'), parent, 0, now, now, FileAttributes.Directory | (word[0] == '@' ? FileAttributes.ReparsePoint : 0));
                    Fill(id, text[(end + 1)..(close - 1)]);
                    i = close;
                }
                else { var p = word.Split(':'); ix.Add(p[0], parent, long.Parse(p[2]), now + (long)(double.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture) * TimeSpan.TicksPerSecond), now, FileAttributes.Archive); i = end; }
            }
        }
        Fill(ix.Add("l", root, 0, now, now, FileAttributes.Directory), left);
        Fill(ix.Add("r", root, 0, now, now, FileAttributes.Directory), right);
        CompareSide S(string path) => new(path, ix, asleep: true, p => Path.GetFileName(p).StartsWith('!'));   // asleep: a disk read would say "can't"
        return Marks(new FolderCompare(S(@"Q:\l"), S(@"Q:\r")));
    }

    private static void CompareChecks()
    {
        Eq("compare: only here, any case", () => CompareByIndex("a:0:1 B:0:1", "b:0:1 c:0:1"), "a=OnlyHere B=Same | B=Same c=OnlyHere");
        Eq("compare: newer, older, 2 seconds apart is equal", () => CompareByIndex("a:2:1 b:2.1:1 c:0:1 d:0:1", "a:0:1 b:0:1 c:3:9 d:2:1"), "a=Same b=Newer c=Older d=Same | a=Same b=Older c=Newer d=Same");
        Eq("compare: another size", () => CompareByIndex("a:0:1", "a:1:2"), "a=OtherSize | a=OtherSize");
        Eq("compare: a folder and a file of one name", () => CompareByIndex("a()", "a:0:0"), @"a\=OnlyHere | a=OnlyHere");
        Eq("compare: folders the same, and different deep inside", () => CompareByIndex("x(y(z:0:1) q:0:1) d(y(z:0:1)) e(y())", "X(Y(Z:1:1) Q:0:1) d(y(z:9:1)) e(y(n:0:1))"), @"d\=Inside e\=Inside x\=Same | d\=Inside e\=Inside X\=Same");
        Eq("compare: links aren't followed", () => CompareByIndex("a(@k(x:0:1)) b(@k())", "a(@k(y:0:1)) b(k())"), @"a\=Same b\=Inside | a\=Same b\=Inside");
        Eq("compare: a folder the index leaves out isn't called the same", () => CompareByIndex("a(!o()) b(!o() z:0:1)", "a(!o()) b(!o())"), @"a\=Unread b\=Inside | a\=Unread b\=Inside");
        Eq("compare: real folders, and their contents", CompareOnDisk, "");
    }

    private static string CompareOnDisk()
    {
        var bad = new List<string>();
        void Must(string got, string want, string what) { if (got != want) bad.Add($"{what}: {got}"); }
        string dir = Path.Combine(Path.GetTempPath(), "FileHub-selftest-compare-" + Environment.ProcessId), l = Path.Combine(dir, "l"), r = Path.Combine(dir, "r");
        try
        {
            var at = L(2026, 5, 1);
            foreach (var root in new[] { l, r })
            {
                Directory.CreateDirectory(Path.Combine(root, @"sub\deep"));
                foreach (var f in new[] { "same.bin", "other.bin", @"sub\deep\x.bin" })
                {
                    var bytes = new byte[3 << 20];
                    if (f != "same.bin" && root == r) bytes[^1] = 1;   // the last byte only
                    File.WriteAllBytes(Path.Combine(root, f), bytes);
                    File.SetLastWriteTime(Path.Combine(root, f), at);
                }
            }
            CompareSide S(string p) => new(p, null, false, _ => false);
            var read = new System.Collections.Concurrent.ConcurrentDictionary<string, FolderCompare.Pair>(StringComparer.OrdinalIgnoreCase);
            var c = new FolderCompare(S(l), S(r), read);
            Must(Marks(c), @"other.bin=Same same.bin=Same sub\=Same | other.bin=Same same.bin=Same sub\=Same", "by date and size");
            Must(c.Unread.Count.ToString(), "3", "files to read");
            FileJob.Run("Self-test", [l, r], job => { FolderCompare.Read(job, l, r, c.Unread, 2, read); return job.DoneBytes == job.TotalBytes && job.DoneItems == 3; });
            c = new FolderCompare(S(l), S(r), read);
            Must(Marks(c), @"other.bin=Contents same.bin=Same sub\=Inside | other.bin=Contents same.bin=Same sub\=Inside", "by contents");
            Must(c.Unread.Count.ToString(), "0", "nothing left to read");
            File.SetLastWriteTime(Path.Combine(l, "other.bin"), at.AddSeconds(1));   // saved again: what was read no longer counts
            c = new FolderCompare(S(l), S(r), read);
            Must(Marks(c), @"other.bin=Same same.bin=Same sub\=Inside | other.bin=Same same.bin=Same sub\=Inside", "a file saved since");
            read.Clear();
            using (File.Open(Path.Combine(r, "same.bin"), FileMode.Open, FileAccess.Read, FileShare.None))
                FileJob.Run("Self-test", [l, r], job => { FolderCompare.Read(job, l, r, c.Unread.Append(new("same.bin", 3 << 20, at.ToUniversalTime().Ticks, at.ToUniversalTime().Ticks)).ToList(), 1, read); return true; });
            c = new FolderCompare(S(l), S(r), read);
            Must(Marks(c).Split(' ')[1] + c.Unread.Count(p => p.Path == "same.bin"), "same.bin=Unread1", "a file in use: not called the same, and can be tried again");
            Must(Marks(new FolderCompare(S(l), S(Path.Combine(dir, "none")))), "can't", "a folder that's gone");
        }
        catch (Exception ex) { bad.Add(ex.ToString()); }
        finally { try { Directory.Delete(dir, true); } catch { } }
        return string.Join("; ", bad);
    }
}
