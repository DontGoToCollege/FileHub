using System.Diagnostics;
using System.IO;
using System.Runtime;
using FileHub.Core.Indexing;

namespace FileHub.Core.Search;

/// <summary>
/// --test --search-bench &lt;file&gt;: name searches and sorts on the real index, timed, with a hash of each result list, plus
/// the index's heap size and how long a full blocking GC takes. Run before and after a change to the index's layout: the
/// hashes must match and the times must not get worse.
/// </summary>
public static class SearchBench
{
    private static readonly (string q, SortKey sort, int max, bool regex, bool path)[] Cases =
    {
        ("e", SortKey.None, 5000, false, false),
        ("report", SortKey.None, 5000, false, false),
        ("photo 2024", SortKey.None, 5000, false, false),
        ("node_modules", SortKey.None, 5000, false, true),
        ("sw:read", SortKey.Name, 5000, false, false),
        ("ew:.json", SortKey.Name, 5000, false, false),
        ("ext:jpg;png;mp4", SortKey.Size, 5000, false, false),
        ("type:picture", SortKey.Modified, 5000, false, false),
        ("type:code", SortKey.Type, 5000, false, false),
        ("^img_[0-9]+", SortKey.Name, 5000, true, false),
        ("len:40..60", SortKey.Extension, 5000, false, false),
        ("a", SortKey.Name, 5000, false, false),
        ("a", SortKey.Name, 200_000, false, false),
        ("s", SortKey.Path, 100_000, false, false),
        ("o", SortKey.Name, 100_000, false, false),
        ("ext:dll", SortKey.Type, 100_000, false, false),
        ("x", SortKey.Extension, 100_000, false, false),
        ("width:>0", SortKey.None, 5000, false, false),   // detail filters, broad ones
        ("has:location", SortKey.None, 5000, false, false),
        ("type:picture width:>3000 taken:2024", SortKey.None, 5000, false, false),
        ("width:>0", SortKey.Modified, 5000, false, false),
    };

    /// <summary>Names of every kind survive the pool: 1-byte, 2-byte, surrogate pairs, empty, the longest, renames both ways.</summary>
    private static string PoolSelfCheck()
    {
        var names = new[] { "", "plain.txt", "café crème Ü.jpg", "한국어 파일.txt", "emoji 😀.png", new string('x', 255), "ÿ.dat", "Ж", "ı.TXT" };
        var ix = new FileIndex(16);
        int root = ix.AddRoot("C:\\");
        var ids = names.Select(n => ix.Add(n, root, 1, 2, 3, FileAttributes.Normal)).ToArray();
        int dir = ix.Add("Ordner ñ", root, 0, 0, 0, FileAttributes.Directory);
        int inDir = ix.Add("kid.txt", dir, 0, 0, 0, FileAttributes.Normal);
        var bad = new List<string>();
        for (int i = 0; i < names.Length; i++) if (ix.NameOf(ids[i]) != names[i]) bad.Add($"name {i}");
        if (ix.PathOf(inDir) != "C:\\Ordner ñ\\kid.txt") bad.Add("path " + ix.PathOf(inDir));
        if (ix.FindByPath("c:\\ORDNER Ñ\\KID.TXT") != inDir) bad.Add("find by path");
        if (ix.FindChild(root, "CAFÉ CRÈME ü.JPG") != ids[2]) bad.Add("find child ignoring case");
        ix.Rename(ids[1], "now wide 漢字.txt"); ix.Rename(ids[3], "now narrow.txt");
        if (ix.NameOf(ids[1]) != "now wide 漢字.txt" || ix.NameOf(ids[3]) != "now narrow.txt") bad.Add("rename");
        ix.Rename(dir, "Dir2");
        if (ix.FindByPath("C:\\Dir2\\kid.txt") != inDir) bad.Add("folder rename");
        ix.Remove(ids[4]);
        if (!ix[ids[4]].IsDeleted || ix.NameOf(ids[4]) != "") bad.Add("delete");
        // enough names to spill into new chunks
        for (int i = 0; i < 300_000; i++) ix.Add("spill name number " + i + (i % 7 == 0 ? " 字" : ""), root, 0, 0, 0, FileAttributes.Normal);
        int last = ix.Count - 1;
        if (ix.NameOf(last) != "spill name number 299999 字" || ix.NameOf(last - 1) != "spill name number 299998") bad.Add("spill " + ix.NameOf(last));
        Span<char> eb = stackalloc char[16];
        if (!ix.Extension(in ix[ids[2]], eb).SequenceEqual("jpg") || !ix.Extension(in ix[ids[4]], eb).IsEmpty
            || !ix.Extension(in ix[ids[1]], eb).SequenceEqual("txt") || !ix.Name(in ix[ids[2]], eb, 8).SequenceEqual("café crè")) bad.Add("extension / prefix");
        if (ix.NameOf(ids[2]) != names[2]) bad.Add("early name after spill");
        ix.Remove(last - 5); ix.Remove(dir);
        if (!ix.Children(root).SequenceEqual(Enumerable.Range(0, ix.Count).Where(i => ix[i].Parent == root && !ix[i].IsDeleted))) bad.Add("children");
        if (ix.FindChild(root, "spill name number 299994") >= 0 || ix.FindChild(root, "spill name number 299993") != last - 6) bad.Add("find child after delete");
        return bad.Count == 0 ? "ok" : "FAILED: " + string.Join(", ", bad);
    }

    /// <summary>Every 1,000th folder's child list from its chain, timed against a scan of the whole index (the old way, for
    /// 20 of them) and checked against it.</summary>
    private static string ChildLists(FileIndex index)
    {
        var dirs = Enumerable.Range(0, index.Count).Where(i => !index[i].IsDeleted && index[i].IsDirectory).Where((_, n) => n % 1000 == 0).ToList();
        var sw = Stopwatch.StartNew();
        var lists = dirs.Select(index.Children).ToList();
        double chainMs = sw.Elapsed.TotalMilliseconds; sw.Restart();
        var entries = index.Entries; int count = index.Count, bad = 0;
        for (int k = 0; k < dirs.Count; k++)
        {
            var scan = new List<int>();
            for (int i = 0; i < count; i++) if (entries[i].Parent == dirs[k] && !entries[i].IsDeleted) scan.Add(i);
            if (!scan.SequenceEqual(lists[k])) bad++;
            if (k == 19) sw.Stop();
        }
        return $"{(bad == 0 ? "ok" : $"FAILED: {bad} differ")} ({dirs.Count:N0} folders: {chainMs:F2} ms from the chains; a whole-index scan {sw.Elapsed.TotalMilliseconds / Math.Min(20, dirs.Count):F1} ms each)";
    }

    /// <summary>Saves the live index to a temp file, loads it back and compares every entry.</summary>
    private static string SnapshotRoundTrip(FileIndex index)
    {
        string tmp = Path.Combine(Path.GetTempPath(), "fh-bench-roundtrip.fhdb");
        try
        {
            var sw = Stopwatch.StartNew();
            IndexStore.Save(index, tmp);
            long saveMs = sw.ElapsedMilliseconds; sw.Restart();
            var back = IndexStore.Load(tmp);
            long loadMs = sw.ElapsedMilliseconds;
            if (back == null) return "FAILED: did not load";
            if (back.LiveCount != index.LiveCount) return $"FAILED: {back.LiveCount:N0} entries back of {index.LiveCount:N0}";
            int j = 0, diffs = 0;
            for (int i = 0; i < index.Count; i++)
            {
                if (index[i].IsDeleted) continue;
                ref var a = ref index[i]; ref var b = ref back[j];
                if (index.NameOf(i) != back.NameOf(j) || a.Size != b.Size || a.Modified != b.Modified || a.Attributes != b.Attributes
                    || (a.Parent < 0) != (b.Parent < 0)) diffs++;
                j++;
            }
            return diffs == 0 ? $"ok ({index.LiveCount:N0} entries, save {saveMs} ms, load {loadMs} ms)" : $"FAILED: {diffs:N0} entries differ";
        }
        finally { try { File.Delete(tmp); } catch { } }
    }

    public static void Run(string outFile)
    {
        var lines = new List<string> { $"FileHub {App.Version} search bench {DateTime.Now:g}" };
        var index = App.Index.Index;
        lines.Add($"index: {index.LiveCount:N0} live, {index.Count:N0} slots");
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        using (var me = Process.GetCurrentProcess()) lines.Add($"process after load + full GC: private {me.PrivateMemorySize64 / 1048576.0:F0} MB, working set {me.WorkingSet64 / 1048576.0:F0} MB");

        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        lines.Add($"heap after full GC: {GC.GetTotalMemory(false) / 1048576.0:F0} MB");
        var pauses = new List<double>();
        for (int i = 0; i < 3; i++)
        {
            var sw = Stopwatch.StartNew();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
            pauses.Add(sw.Elapsed.TotalMilliseconds);
        }
        lines.Add($"full blocking GC: {string.Join(" / ", pauses.Select(p => p.ToString("F0")))} ms");

        foreach (var c in Cases)
        {
            var opts = new SearchOptions { MaxResults = c.max, Sort = c.sort, RegexMode = c.regex, MatchPath = c.path };
            var times = new List<double>();
            SearchResult? r = null;
            for (int i = 0; i < 5; i++)
            {
                var sw = Stopwatch.StartNew();
                r = App.Search.Search(c.q, opts, CancellationToken.None);
                times.Add(sw.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            ulong h = 1469598103934665603;
            foreach (int id in r!.Ids) h = (h ^ (uint)id) * 1099511628211;
            lines.Add($"{c.q,-16} sort {c.sort,-9} max {c.max,7:N0}: {r.TotalMatches,9:N0} hits, median {times[2],6:F1} ms (best {times[0]:F1}), hash {h:X16}{(r.Error != null ? " ERROR " + r.Error : "")}");
        }
        lines.Add("name pool self-check: " + PoolSelfCheck());
        lines.Add("child lists: " + ChildLists(index));
        lines.Add("snapshot round trip: " + SnapshotRoundTrip(index));
        lines.Add($"name pool: {index.NameBytes / 1048576.0:F0} MB");
        File.WriteAllLines(outFile, lines);
        Platform.Log.Info("Search bench written to " + outFile);
    }
}
