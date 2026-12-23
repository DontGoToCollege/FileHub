using System.Collections.Concurrent;
using System.IO;
using System.IO.Enumeration;
using FileHub.Core.Indexing;

namespace FileHub.Core.Shell;

/// <summary>What the comparison says about an item, seen from its own side.</summary>
public enum CompareKind { Same, OnlyHere, Newer, Older, OtherSize, Inside, Contents, Unread }

/// <param name="Tip">What exactly was found, for the tooltip.</param>
public sealed record CompareMark(CompareKind Kind, string Tip);

/// <summary>A file or folder as the comparison sees it.</summary>
public readonly record struct CompareItem(string Name, bool IsFolder, bool IsLink, long Size, long Modified);

/// <summary>One of the two folders: where its listings come from. The index (no disk reads) where it knows the folder; the disk
/// otherwise, but never a sleeping one.</summary>
public sealed class CompareSide(string root, FileIndex? index, bool asleep, Func<string, bool> leftOut)
{
    public string Root => root;

    /// <summary>What's in a folder, hidden items too; null when that can't be known (no access, or asleep and not in the index).</summary>
    /// <param name="fresh">From the disk when it's awake: the index hears of a change a moment later.</param>
    public List<CompareItem>? List(string path, bool fresh = false)
    {
        if (index != null && (!fresh || asleep) && index.FindDirectory(path) is >= 0 and var dir && (index[dir].Attributes & FileAttributes.ReparsePoint) == 0)
        {
            var ids = index.Children(dir);
            var list = new List<CompareItem>(ids.Length);
            foreach (int id in ids)
            {
                var e = index[id];
                if (!e.IsDeleted) list.Add(new(index.NameOf(id), e.IsDirectory, (e.Attributes & FileAttributes.ReparsePoint) != 0, e.IsDirectory ? 0 : e.Size, e.Modified));
            }
            // nothing listed: empty, or a folder the index leaves out or couldn't read. The disk knows
            if (list.Count > 0 || asleep && !leftOut(path)) return list;
        }
        if (asleep) return null;
        try
        {
            return new FileSystemEnumerable<CompareItem>(path, (ref FileSystemEntry e) => new(e.FileName.ToString(), e.IsDirectory, (e.Attributes & FileAttributes.ReparsePoint) != 0, e.IsDirectory ? 0 : e.Length, e.LastWriteTimeUtc.UtcTicks),
                new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>
/// Compares two folders: by name (ignoring case), then date (2 seconds of slack: FAT drives keep even seconds only) and size.
/// A folder on both sides is different when anything in it is, at any depth; links aren't followed. Plain logic, any thread.
/// </summary>
/// <param name="read">Files whose contents were read already, by their path under the two folders; what isn't in it goes by date and size.</param>
public sealed class FolderCompare(CompareSide left, CompareSide right, IReadOnlyDictionary<string, FolderCompare.Pair>? read = null, CancellationToken stop = default)
{
    private const long Slack = 2 * TimeSpan.TicksPerSecond;
    private const int MaxDepth = 400;   // a deeper tree than anyone has would run the thread's stack out

    /// <summary>A file on both sides that looks the same, and what reading it said (Same until it's read).</summary>
    public readonly record struct Pair(string Path, long Size, long Left, long Right, CompareKind Kind = CompareKind.Same);

    public Dictionary<string, CompareMark> Left { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, CompareMark> Right { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The files that look the same and weren't read, the ones in folders that are the same included.</summary>
    public List<Pair> Unread { get; } = new();
    private readonly List<(CompareItem L, CompareItem R)> _folders = new();

    /// <summary>Marks are kept by name; a file and a folder of one name are two things.</summary>
    public static string Key(string name, bool folder) => folder ? name + "\\" : name;

    /// <summary>The first step, which is quick: everything but folders that are on both sides. False when a folder can't be listed.</summary>
    /// <param name="shown">The keys on screen on either side: what's hidden on both isn't looked at.</param>
    public bool Items(IReadOnlySet<string>? shown = null)
    {
        if (left.List(left.Root, fresh: true) is not { } l || right.List(right.Root, fresh: true) is not { } r) return false;
        var there = ByKey(r);
        foreach (var a in l)
        {
            string key = Key(a.Name, a.IsFolder);
            bool both = there.Remove(key, out var b);
            if (shown != null && !shown.Contains(key)) continue;
            if (!both) { Left[key] = new(CompareKind.OnlyHere, "Only here: the other folder doesn't have it"); continue; }
            if (a.IsFolder) { _folders.Add((a, b)); continue; }
            var kind = File(a.Name, a, b);
            Left[key] = Mark(kind, a, b); Right[key] = Mark(Mirror(kind), b, a);
        }
        foreach (var key in there.Keys) if (shown == null || shown.Contains(key)) Right[key] = new(CompareKind.OnlyHere, "Only here: the other folder doesn't have it");
        return true;
    }

    /// <summary>The second step: looks inside the folders that are on both sides.</summary>
    public void Folders()
    {
        foreach (var (a, b) in _folders)
        {
            var (kind, tip) = Inside(a.Name, a, b, 0);
            Left[Key(a.Name, true)] = Right[Key(b.Name, true)] = new(kind, tip);
        }
    }

    private static Dictionary<string, CompareItem> ByKey(List<CompareItem> items)
    {
        var d = new Dictionary<string, CompareItem>(items.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var i in items) d[Key(i.Name, i.IsFolder)] = i;
        return d;
    }

    /// <summary>A folder on both sides. Stops at the first difference, which the tooltip names.</summary>
    private (CompareKind Kind, string Tip) Inside(string path, in CompareItem a, in CompareItem b, int depth)
    {
        stop.ThrowIfCancellationRequested();
        if (a.IsLink && b.IsLink) return (CompareKind.Same, "A link on both sides (links aren't followed)");
        if (a.IsLink || b.IsLink) return (CompareKind.Inside, $"\"{path}\" is a link on one side only");
        var l = depth > MaxDepth ? null : left.List(System.IO.Path.Combine(left.Root, path));
        var r = l == null ? null : right.List(System.IO.Path.Combine(right.Root, path));
        if (l == null || r == null) return (CompareKind.Unread, $"\"{path}\" couldn't be read, so it isn't compared");
        int unread = Unread.Count;   // a folder that turns out different has nothing left to read
        (CompareKind, string) Different(string tip) { Unread.RemoveRange(unread, Unread.Count - unread); return (CompareKind.Inside, "Different inside: " + tip); }

        var there = ByKey(r);
        List<(CompareItem, CompareItem)>? folders = null;
        (CompareKind Kind, string Tip)? unknown = null;   // only when nothing else says it's different
        foreach (var x in l)
        {
            if (!there.Remove(Key(x.Name, x.IsFolder), out var y)) return Different($"\"{path}\\{x.Name}\" is only on one side");
            if (x.IsFolder) { (folders ??= new()).Add((x, y)); continue; }
            string file = path + "\\" + x.Name;
            switch (File(file, x, y))
            {
                case CompareKind.Same: break;
                case CompareKind.OtherSize: return Different($"\"{file}\" has another size");
                case CompareKind.Contents: return Different($"\"{file}\" has other contents");
                case CompareKind.Unread: unknown ??= (CompareKind.Unread, $"\"{file}\" couldn't be read, so it isn't compared"); break;
                default: return Different($"\"{file}\" has another date");
            }
        }
        if (there.Count > 0) return Different($"\"{path}\\{there.Values.First().Name}\" is only on one side");
        foreach (var (x, y) in folders ?? [])
        {
            var (kind, tip) = Inside(path + "\\" + x.Name, x, y, depth + 1);
            if (kind == CompareKind.Inside) { Unread.RemoveRange(unread, Unread.Count - unread); return (kind, tip); }
            if (kind == CompareKind.Unread) unknown ??= (kind, tip);
        }
        return unknown ?? (CompareKind.Same, "The same: everything in it has the same name, date and size on both sides");
    }

    private CompareKind File(string path, in CompareItem a, in CompareItem b)
    {
        long apart = a.Modified - b.Modified;
        if (Math.Abs(apart) > Slack) return apart > 0 ? CompareKind.Newer : CompareKind.Older;
        if (a.Size != b.Size) return CompareKind.OtherSize;
        if (a.Size == 0 || a.IsLink || b.IsLink) return CompareKind.Same;
        bool unread = false;
        if (read != null && read.TryGetValue(path, out var known) && known.Size == a.Size && known.Left == a.Modified && known.Right == b.Modified)
        {
            if (known.Kind != CompareKind.Unread) return known.Kind;
            unread = true;   // it couldn't be read last time: it may be tried again
        }
        Unread.Add(new(path, a.Size, a.Modified, b.Modified));
        return unread ? CompareKind.Unread : CompareKind.Same;
    }

    private static CompareKind Mirror(CompareKind k) => k switch { CompareKind.Newer => CompareKind.Older, CompareKind.Older => CompareKind.Newer, _ => k };

    private static CompareMark Mark(CompareKind kind, in CompareItem a, in CompareItem b)
    {
        static string When(long ticks) => new DateTime(Math.Max(0, ticks), DateTimeKind.Utc).ToLocalTime().ToString("G");
        string dates = $"here {When(a.Modified)}, there {When(b.Modified)}", sizes = $"here {a.Size:N0} bytes, there {b.Size:N0}";
        return new(kind, kind switch
        {
            CompareKind.Newer => $"Newer: {dates}" + (a.Size != b.Size ? $" ({sizes})" : ""),
            CompareKind.Older => $"Older: {dates}" + (a.Size != b.Size ? $" ({sizes})" : ""),
            CompareKind.OtherSize => $"Another size: {sizes}, with the same date",
            CompareKind.Contents => "Other contents, with the same date and size",
            CompareKind.Unread => "It couldn't be read, so its contents aren't compared",
            _ => "The same date and size on both sides",
        });
    }

    /// <summary>Reads the pairs on both sides and puts what each says into <paramref name="found"/>, one by one, so a cancelled job keeps what it did.</summary>
    public static void Read(FileJob job, string left, string right, List<Pair> pairs, int atOnce, ConcurrentDictionary<string, Pair> found)
    {
        job.TotalItems = pairs.Count;
        job.TotalBytes = pairs.Sum(p => p.Size);
        int chunk = atOnce == 1 ? 4 << 20 : 1 << 20;   // one disk with both folders on it goes back and forth between them: seldom, then
        Parallel.ForEach(pairs, new ParallelOptions { MaxDegreeOfParallelism = atOnce, CancellationToken = job.Token }, () => (new byte[chunk], new byte[chunk]), (p, _, two) =>
        {
            job.Step();
            job.Current = p.Path;
            long done = 0;
            CompareKind kind;
            try
            {
                kind = SameBytes(System.IO.Path.Combine(left, p.Path), System.IO.Path.Combine(right, p.Path), two.Item1, two.Item2, n => { job.Step(); done += n; job.Add(n); }) ? CompareKind.Same : CompareKind.Contents;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Platform.Log.Warn($"Comparing contents of {p.Path}: {ex.Message}"); kind = CompareKind.Unread; }
            found[p.Path] = p with { Kind = kind };
            job.Add(p.Size - done, 1);
            return two;
        }, _ => { });
    }

    private static bool SameBytes(string a, string b, byte[] one, byte[] two, Action<long> count)
    {
        const FileShare All = FileShare.ReadWrite | FileShare.Delete;
        using var f = System.IO.File.OpenHandle(a, FileMode.Open, FileAccess.Read, All, FileOptions.SequentialScan);
        using var g = System.IO.File.OpenHandle(b, FileMode.Open, FileAccess.Read, All, FileOptions.SequentialScan);
        for (long at = 0; ;)
        {
            int n = Fill(f, one, at), m = Fill(g, two, at);
            if (n != m || !one.AsSpan(0, n).SequenceEqual(two.AsSpan(0, m))) return false;
            if (n == 0) return true;
            at += n;
            count(n);
        }
    }

    private static int Fill(Microsoft.Win32.SafeHandles.SafeFileHandle h, byte[] into, long at)
    {
        int got = 0;
        for (int n; got < into.Length && (n = RandomAccess.Read(h, into.AsSpan(got), at + got)) > 0;) got += n;
        return got;
    }
}
