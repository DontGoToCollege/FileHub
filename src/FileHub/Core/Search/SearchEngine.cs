using System.IO;
using System.Diagnostics;
using FileHub.Core.Database;
using FileHub.Core.Indexing;

namespace FileHub.Core.Search;

public sealed class SearchResult
{
    public required FileIndex Index { get; init; }
    public required int[] Ids { get; init; }
    public int TotalMatches { get; init; }
    public TimeSpan Elapsed { get; init; }
    public string? Error { get; init; }
    /// <summary>The query searched file contents and the ids are in best-match order (your documents first).</summary>
    public bool Ranked { get; init; }
    /// <summary>Where the content-only matches added by IncludeContent start in Ids (Ids.Length when there are none).</summary>
    public int ContentFrom { get; init; }
    /// <summary>Phone files that match (kept listings, phone connected or not), in the search's order; counted in TotalMatches.</summary>
    public IReadOnlyList<FileHub.Core.Shell.WpdService.SearchItem> Device { get; init; } = Array.Empty<FileHub.Core.Shell.WpdService.SearchItem>();
    public bool Truncated => Ids.Length + Device.Count < TotalMatches;
}

/// <summary>Runs parsed queries over the in-memory index in parallel, then sorts/caps.</summary>
public sealed class SearchEngine
{
    private readonly Func<FileIndex> _index;
    private readonly Func<string, int, CancellationToken, List<string>> _content;

    public SearchEngine(IndexService indexService, MetaDb db)
        : this(() => indexService.Index, (q, limit, ct) => db.SearchContent(q, limit, ct: ct), db.SearchDetails) { }

    private readonly Func<DetailTerm, CancellationToken, DetailSet>? _details;

    internal SearchEngine(Func<FileIndex> index, Func<string, int, CancellationToken, List<string>> content,
        Func<DetailTerm, CancellationToken, DetailSet>? details = null)
    {
        _index = index; _content = content; _details = details;
    }

    private static readonly string[] UserPlaces = new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.Desktop), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), Environment.GetEnvironmentVariable("OneDrive") ?? "",
    }.Where(p => p.Length > 0).Select(p => p.TrimEnd('\\') + "\\").ToArray();

    private static readonly string[] SystemPlaces = new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
    }.Where(p => p.Length > 0).Select(p => p.TrimEnd('\\') + "\\").ToArray();

    private static readonly string[] CodeLibraryParts = { "\\node_modules\\", "\\site-packages\\", "\\venv\\", "\\.venv\\", "\\.git\\", "\\bin\\", "\\obj\\", "\\$Recycle.Bin\\" };

    /// <summary>0 = your folders (Desktop, Documents…), 1 = elsewhere, 2 = Windows / programs / app data / code libraries.</summary>
    internal static int PlaceTier(string path)
    {
        if (CodeLibraryParts.Any(s => path.Contains(s, StringComparison.OrdinalIgnoreCase)) || Shell.ZipFolder.IsTemp(path)) return 2;
        if (SystemPlaces.Any(s => path.StartsWith(s, StringComparison.OrdinalIgnoreCase))) return 2;
        if (UserPlaces.Any(s => path.StartsWith(s, StringComparison.OrdinalIgnoreCase))) return 0;
        return 1;
    }

    /// <param name="namesFirst">Given, and the query also looks in file contents: called (on this thread) with the name matches
    /// alone while the contents are still being searched. The returned result is the same with or without it.</param>
    public SearchResult Search(string text, SearchOptions options, CancellationToken ct, Action<SearchResult>? namesFirst = null)
    {
        var sw = Stopwatch.StartNew();
        var content = options.ContentSearch ?? ((q, limit) => _content(q, limit, ct));
        if (namesFirst == null || QueryParser.PlainContentText(text, options) is not { } plain) return Run(text, options, content, sw, ct);
        var pending = Task.Run(() => content(plain, options.ContentLimit), ct);
        // the name pass may throw (cancelled) before anyone waits for this one: its error is still looked at
        _ = pending.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        var names = Run(text, options, null, sw, ct);
        if (!pending.IsCompleted) namesFirst(names);
        var paths = pending.GetAwaiter().GetResult();
        return paths.Count == 0 ? names : Run(text, options, (_, _) => paths, sw, ct);
    }

    private SearchResult Run(string text, SearchOptions options, Func<string, int, List<string>>? content, Stopwatch sw, CancellationToken ct)
    {
        var index = _index();
        // a phone folder as the scope (searching from inside it): that folder's phone files only, no drives
        string? phoneScope = FileHub.Core.Shell.WpdService.IsWpd(options.ScopePath) ? options.ScopePath : null;
        if (phoneScope != null) options.ScopePath = null;
        QueryParser.ParseResult parsed;
        var given = options.ContentSearch;
        options.ContentSearch = content;
        var givenDetails = options.DetailSearch;
        if (_details != null) options.DetailSearch ??= term => _details(term, ct);
        try { parsed = QueryParser.Parse(text, options, index); }
        finally { options.ContentSearch = given; options.DetailSearch = givenDetails; if (phoneScope != null) options.ScopePath = phoneScope; }
        var root = parsed.Root;

        int count = phoneScope != null ? 0 : index.Count;
        var entries = index.Entries;
        int workers = Math.Clamp(Environment.ProcessorCount, 1, 32);
        int chunk = Math.Max(4096, (count + workers - 1) / workers);
        var buckets = new List<int>[(count + chunk - 1) / chunk + 1];
        bool matchAll = root.IsMatchAll;

        var filter = matchAll ? null : root.Filter(index);

        try
        {
            Parallel.For(0, buckets.Length, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = workers }, b =>
            {
                int start = b * chunk, end = Math.Min(count, start + chunk);
                if (start >= end) { buckets[b] = new List<int>(0); return; }
                buckets[b] = Scan(index, entries, start, end, root, matchAll, filter, ct);
            });
        }
        catch (OperationCanceledException) { throw; }
        catch (AggregateException ex) when (ex.InnerExceptions.Any(x => x is OperationCanceledException)) { throw new OperationCanceledException(); }

        int total = 0;
        foreach (var b in buckets) total += b?.Count ?? 0;
        var all = new int[total];
        int pos = 0;
        foreach (var b in buckets) { if (b == null) continue; b.CopyTo(all, pos); pos += b.Count; }

        ct.ThrowIfCancellationRequested();

        bool thenBy = options.ThenBy is { Count: > 0 };
        if (options.Sort == SortKey.Name && !thenBy && all.Length > 20_000)
            all = SortByName(index, all, options.SortDescending, options.MaxResults);
        else if (options.Sort != SortKey.None && all.Length > 1)
        {
            var cmp = MakeComparer(index, options.Sort, options.SortDescending, options.ThenBy);
            if (all.Length > options.MaxResults * 8)   // below that a plain sort is as quick
                all = SmallestSorted(all, cmp, options.MaxResults);
            else
                Array.Sort(all, cmp);
        }
        int nameHits = all.Length;
        if (options.Sort == SortKey.None && parsed.ContentRank is { Count: > 0 } rank && all.Length > 0)
        {
            // no sort chosen: content searches list the best matches first, not in disk order
            // your own documents before program files and code libraries that happen to mention the word
            // with IncludeContent, name matches stay first in disk order and the content-only matches follow
            var nameRoot = parsed.NameRoot;
            var key = new long[all.Length];
            // on every core: a path and its place for each of ~10,000 content matches took 15-25 ms on one
            Parallel.For(0, all.Length, k =>
            {
                string? p = null;
                if (nameRoot != null && nameRoot.Match(index, all[k], ref entries[all[k]], index.Name(in entries[all[k]], stackalloc char[256]), ref p)) { key[k] = k; return; }
                p ??= index.PathOf(all[k]);
                // within each place: documents (txt, md, docx, pdf…) before source code
                int group = PlaceTier(p) * 2 + (FileTypes.IsIn("document", FileTypes.ExtensionOf(p)) ? 0 : 1);
                key[k] = 1L << 40 | (long)group << 32 | (uint)(rank.TryGetValue(p, out int r) ? r : int.MaxValue);
            });
            nameHits = nameRoot == null ? all.Length : key.Count(x => x < 1L << 40);
            Array.Sort(key, all);
        }

        var ids = all.Length > options.MaxResults ? all[..options.MaxResults] : all;
        var device = MatchDevice(index, root, options, phoneScope, out int deviceTotal);
        ct.ThrowIfCancellationRequested();
        return new SearchResult { Index = index, Ids = ids, Device = device, TotalMatches = total + deviceTotal, Elapsed = sw.Elapsed, Error = parsed.Error,
            Ranked = options.Sort == SortKey.None && parsed.ContentRank is { Count: > 0 } && parsed.NameRoot == null,
            ContentFrom = Math.Min(nameHits, ids.Length) };
    }

    /// <summary>
    /// Phone files matched by the same query (name, ext:, type:, size:, date:, path…): each kept phone listing's entries,
    /// phone connected or not, with its readable path ("Apple iPhone\Internal Storage\…") as the path. Id -1 marks them
    /// as outside the index (folder scopes and tag/content sets never match them). In the search's order.
    /// </summary>
    private static List<FileHub.Core.Shell.WpdService.SearchItem> MatchDevice(FileIndex index, QueryNode root, SearchOptions options, string? scope, out int total)
    {
        var hits = new List<FileHub.Core.Shell.WpdService.SearchItem>();
        bool all = root.IsMatchAll;
        foreach (var s in FileHub.Core.Shell.WpdService.SearchSet())
        {
            if (scope != null && !FileHub.Core.Shell.WpdService.IsUnder(s.Entry.Path, scope)) continue;
            var e = new Entry
            {
                Parent = -1, Size = s.Entry.Size, Modified = s.Entry.ModifiedUtc.Ticks, Created = s.Entry.ModifiedUtc.Ticks,
                Attributes = s.Entry.IsFolder ? FileAttributes.Directory : FileAttributes.Normal,
            };
            string? path = s.DisplayPath;
            if (all || root.Match(index, -1, ref e, s.Entry.Name, ref path)) hits.Add(s);
        }
        total = hits.Count;
        Comparison<FileHub.Core.Shell.WpdService.SearchItem> cmp = options.Sort switch
        {
            SortKey.Path => (a, b) => string.Compare(a.DisplayPath, b.DisplayPath, StringComparison.OrdinalIgnoreCase),
            SortKey.Size => (a, b) => a.Entry.Size.CompareTo(b.Entry.Size),
            SortKey.Modified or SortKey.Created => (a, b) => a.Entry.ModifiedUtc.CompareTo(b.Entry.ModifiedUtc),
            SortKey.Extension or SortKey.Type => (a, b) => string.Compare(FileTypes.ExtensionOf(a.Entry.Name), FileTypes.ExtensionOf(b.Entry.Name), StringComparison.OrdinalIgnoreCase) is var c and not 0
                ? c : CompareNames(a.Entry.Name, b.Entry.Name),
            _ => (a, b) => CompareNames(a.Entry.Name, b.Entry.Name),
        };
        hits.Sort(options.SortDescending && options.Sort != SortKey.None ? (a, b) => cmp(b, a) : cmp);
        return hits.Count > options.MaxResults ? hits.GetRange(0, options.MaxResults) : hits;
    }

    /// <summary>
    /// The first <paramref name="k"/> of <paramref name="items"/> in sorted order, without sorting the rest (only those are
    /// shown): each core keeps the k smallest of its share, then the shares are merged. 1.1M by name: 7 s before.
    /// Shuffles <paramref name="items"/> in place.
    /// </summary>
    public static T[] SmallestSorted<T>(T[] items, IComparer<T> cmp, int k)
    {
        // results come in index order, where neighbours have similar names and sizes, so a share would keep replacing its
        // kept k; in random order nearly every item loses to the root in one comparison (785k by name: 275 → ~115 ms)
        Random.Shared.Shuffle(items);
        int parts = Math.Clamp(items.Length / 50_000, 1, Environment.ProcessorCount);
        var shares = new T[parts][];
        Parallel.For(0, parts, p => shares[p] = HeapTop(items.AsSpan(items.Length * p / parts, items.Length * (p + 1) / parts - items.Length * p / parts).ToArray(), cmp, k));
        // k-way merge of the sorted shares
        var next = new PriorityQueue<(int share, int pos), T>(parts, cmp);
        for (int p = 0; p < parts; p++) if (shares[p].Length > 0) next.Enqueue((p, 0), shares[p][0]);
        var top = new T[Math.Min(k, shares.Sum(s => s.Length))];
        for (int i = 0; i < top.Length; i++)
        {
            if (!next.TryDequeue(out var at, out var item)) break;   // never: top.Length <= items in the shares
            top[i] = item;
            if (at.pos + 1 < shares[at.share].Length) next.Enqueue((at.share, at.pos + 1), shares[at.share][at.pos + 1]);
        }
        return top;
    }

    private static T[] HeapTop<T>(T[] items, IComparer<T> cmp, int k)
    {
        // max-heap of the k smallest so far: its root is the one to beat, and most items lose to it in one comparison
        var heap = new PriorityQueue<T, T>(k, Comparer<T>.Create((a, b) => cmp.Compare(b, a)));
        foreach (var item in items)
        {
            if (heap.Count < k) heap.Enqueue(item, item);
            else if (cmp.Compare(item, heap.Peek()) < 0) heap.DequeueEnqueue(item, item);
        }
        var top = new T[heap.Count];
        for (int i = top.Length - 1; i >= 0; i--) top[i] = heap.Dequeue();
        return top;
    }

    /// <summary>One worker's share of the index: each name is read from the pool once and handed to the query.</summary>
    [System.Runtime.CompilerServices.SkipLocalsInit]
    private static List<int> Scan(FileIndex index, Entry[] entries, int start, int end, QueryNode root, bool matchAll, EntryFilter? filter, CancellationToken ct)
    {
        var list = new List<int>(matchAll ? end - start : 256);
        Span<char> buf = stackalloc char[256];
        string? path = null;
        for (int i = start; i < end; i++)
        {
            if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            ref var e = ref entries[i];
            if (e.IsDeleted || filter != null && !filter(in e)) continue;
            path = null;
            if (matchAll || root.Match(index, i, ref e, index.Name(in e, buf), ref path)) list.Add(i);
        }
        return list;
    }

    [System.Runtime.CompilerServices.SkipLocalsInit]
    private static ulong NameKeyOf(FileIndex index, Entry[] entries, int id) => NameKey(index.Name(in entries[id], stackalloc char[8], 8));

    /// <summary><see cref="CompareNames"/> of two entries, read from the name pool (a deleted one compares as ""): straight
    /// on the stored bytes when both are 1-byte names (nearly always), so a big sort decodes nothing.</summary>
    [System.Runtime.CompilerServices.SkipLocalsInit]
    private static int CompareNameIds(FileIndex index, Entry[] entries, int a, int b)
        => index.TryLatin1(in entries[a], out var x) && index.TryLatin1(in entries[b], out var y)
            ? CompareNamesCore(x, y)
            : CompareNames(index.Name(in entries[a], stackalloc char[256]), index.Name(in entries[b], stackalloc char[256]));

    /// <summary>Two entries' names ignoring case, as string.Compare OrdinalIgnoreCase orders them.</summary>
    [System.Runtime.CompilerServices.SkipLocalsInit]
    private static int CompareNamesIgnoreCase(FileIndex index, Entry[] entries, int a, int b)
        => index.TryLatin1(in entries[a], out var x) && index.TryLatin1(in entries[b], out var y)
            ? CompareIgnoreCaseLatin1(x, y)
            : index.Name(in entries[a], stackalloc char[256]).CompareTo(index.Name(in entries[b], stackalloc char[256]), StringComparison.OrdinalIgnoreCase);

    /// <summary>Extensions of two entries compared ignoring case, like <see cref="FileTypes.ExtensionOf"/> but without copies.</summary>
    [System.Runtime.CompilerServices.SkipLocalsInit]
    private static int CompareExtIds(FileIndex index, Entry[] entries, int a, int b)
    {
        if (index.TryLatin1(in entries[a], out var x) && index.TryLatin1(in entries[b], out var y))
            return CompareIgnoreCaseLatin1(ExtLatin1(x), ExtLatin1(y));
        return index.Extension(in entries[a], stackalloc char[256]).CompareTo(index.Extension(in entries[b], stackalloc char[256]), StringComparison.OrdinalIgnoreCase);
    }

    private static ReadOnlySpan<byte> ExtLatin1(ReadOnlySpan<byte> name)
    {
        int dot = name.LastIndexOf((byte)'.');
        return dot < 0 || dot == name.Length - 1 ? default : name[(dot + 1)..];
    }

    /// <summary>OrdinalIgnoreCase order of two Latin-1 names: the same upper-casing of each character, then length.</summary>
    private static int CompareIgnoreCaseLatin1(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        for (int i = a.CommonPrefixLength(b); i < a.Length && i < b.Length; i++)
        {
            int r = char.ToUpperInvariant((char)a[i]).CompareTo(char.ToUpperInvariant((char)b[i]));
            if (r != 0) return r;
        }
        return a.Length.CompareTo(b.Length);
    }

    /// <summary>
    /// Name sort of a big result set: comparing two names mostly waits on memory (two strings scattered among a million),
    /// so each result carries its name's first 8 letters packed in a number, side by side, and the names themselves are
    /// read only when those can't tell. Same order as <see cref="MakeComparer"/>.
    /// </summary>
    private static int[] SortByName(FileIndex index, int[] ids, bool desc, int max)
    {
        var entries = index.Entries;
        var keyed = new (ulong key, int id)[ids.Length];
        Parallel.For(0, ids.Length, i => keyed[i] = (NameKeyOf(index, entries, ids[i]), ids[i]));
        int sign = desc ? -1 : 1;
        var cmp = Comparer<(ulong key, int id)>.Create((a, b) =>
        {
            int r = CompareNameKeys(a.key, b.key);
            if (r == 0) r = CompareNameIds(index, entries, a.id, b.id);
            return r != 0 ? sign * r : a.id.CompareTo(b.id);
        });
        if (ids.Length > max * 8) keyed = SmallestSorted(keyed, cmp, max); else Array.Sort(keyed, cmp);
        return Array.ConvertAll(keyed, x => x.id);
    }

    /// <summary>
    /// A name's first 8 characters as bytes, first in the top byte, so that keys order like <see cref="CompareNames"/>:
    /// letters upper-cased, 0 where the name ends, and the key stops at the first digit ('0': a number's value needs the
    /// whole name) or non-ASCII character: 0xFE, after every ASCII one (é, 한, Ж…), or 0xFF "can't tell" for the few
    /// that upper-case to ASCII (ı → I) or are digits (٣).
    /// </summary>
    public static ulong NameKey(ReadOnlySpan<char> s)
    {
        ulong key = 0;
        for (int i = 0; i < 8; i++)
        {
            int b = i >= s.Length ? 0
                : s[i] < 128 ? (char.IsAsciiDigit(s[i]) ? '0' : char.ToUpperInvariant(s[i]))
                : char.IsDigit(s[i]) || char.ToUpperInvariant(s[i]) < 128 ? 0xFF : 0xFE;
            key |= (ulong)b << (56 - 8 * i);
            if (b is 0 or 0xFE or 0xFF or '0') break;
        }
        return key;
    }

    /// <summary>Order of two <see cref="NameKey"/>s, or 0 when equal or when they differ at a "can't tell" byte.</summary>
    public static int CompareNameKeys(ulong x, ulong y)
    {
        if (x == y) return 0;
        int shift = 56 - (System.Numerics.BitOperations.LeadingZeroCount(x ^ y) & ~7);
        if ((byte)(x >> shift) == 0xFF || (byte)(y >> shift) == 0xFF) return 0;
        return x < y ? -1 : 1;
    }

    /// <summary>
    /// Path order, folder by folder (a folder's files stay together), by walking both parent chains instead of
    /// building both paths for every comparison: sorting 100k results by path took 2.8 s.
    /// </summary>
    [System.Runtime.CompilerServices.SkipLocalsInit]   // the chains are written before they are read; zeroing 4 KB per comparison was a third of its time
    private static int ComparePaths(FileIndex index, Entry[] entries, int a, int b)
    {
        Span<int> ca = stackalloc int[512], cb = stackalloc int[512];
        int na = 0, nb = 0;
        for (int x = a; x >= 0 && na < ca.Length; x = entries[x].Parent) ca[na++] = x;
        for (int y = b; y >= 0 && nb < cb.Length; y = entries[y].Parent) cb[nb++] = y;
        for (int i = 1; i <= Math.Min(na, nb); i++)   // chains are leaf first: compare from the drive down
        {
            int x = ca[na - i], y = cb[nb - i];
            if (x != y) return CompareNamesIgnoreCase(index, entries, x, y);
        }
        return na.CompareTo(nb);   // a folder before what is inside it
    }

    public static IComparer<int> MakeComparer(FileIndex index, SortKey key, bool desc, IReadOnlyList<(SortKey Key, bool Descending)>? thenBy = null)
    {
        var levels = new List<(Comparison<int> Cmp, int Sign)> { (KeyComparison(index, key), desc ? -1 : 1) };
        if (thenBy != null) foreach (var (k, d) in thenBy) if (k != SortKey.None) levels.Add((KeyComparison(index, k), d ? -1 : 1));
        if (levels.Count == 1)
        {
            var (c, sign) = levels[0];
            return Comparer<int>.Create((a, b) => { int r = c(a, b); return r != 0 ? sign * r : a.CompareTo(b); });
        }
        var arr = levels.ToArray();
        return Comparer<int>.Create((a, b) =>
        {
            foreach (var (c, sign) in arr) { int r = c(a, b); if (r != 0) return sign * r; }
            return a.CompareTo(b);
        });
    }

    private static Comparison<int> KeyComparison(FileIndex index, SortKey key)
    {
        // a file deleted by the live indexer mid-sort has a null name; compare it as "" instead of crashing
        var entries = index.Entries;
        return key switch
        {
            SortKey.Name => (a, b) => CompareNameIds(index, entries, a, b),
            SortKey.Size => (a, b) => entries[a].Size.CompareTo(entries[b].Size),
            SortKey.Modified => (a, b) => entries[a].Modified.CompareTo(entries[b].Modified),
            SortKey.Created => (a, b) => entries[a].Created.CompareTo(entries[b].Created),
            SortKey.Extension => (a, b) => CompareExtIds(index, entries, a, b),
            SortKey.Type => (a, b) =>
            {
                int d = entries[b].IsDirectory.CompareTo(entries[a].IsDirectory);
                return d != 0 ? d : CompareExtIds(index, entries, a, b);
            },
            SortKey.Path => (a, b) => ComparePaths(index, entries, a, b),
            _ => (a, b) => a.CompareTo(b),
        };
    }

    /// <summary>Natural ("logical") string comparison like Explorer: file2 &lt; file10.</summary>
    public static int CompareNames(ReadOnlySpan<char> a, ReadOnlySpan<char> b) => CompareNamesCore(a, b);

    /// <summary><see cref="CompareNames"/> on characters or on Latin-1 bytes (the JIT makes one copy of each, no checks left).</summary>
    private static int CompareNamesCore<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b) where T : unmanaged, IEquatable<T>, IComparable<T>
    {
        // skip the identical start in one vectorised step (sibling names often share 50+ characters), backing up to the
        // start of a number it cuts through so "file9" vs "file10" still compare by value. Sorting 81k names: 2 s → 0.3 s
        int ia = a.CommonPrefixLength(b);
        while (ia > 0 && char.IsDigit(C(a[ia - 1]))) ia--;
        int ib = ia;
        while (ia < a.Length && ib < b.Length)
        {
            char ca = C(a[ia]), cb = C(b[ib]);
            if (char.IsDigit(ca) && char.IsDigit(cb))
            {
                int sa = ia, sb = ib;
                while (ia < a.Length && char.IsDigit(C(a[ia]))) ia++;
                while (ib < b.Length && char.IsDigit(C(b[ib]))) ib++;
                var na = a.Slice(sa, ia - sa).TrimStart(Zero<T>.Value);
                var nb = b.Slice(sb, ib - sb).TrimStart(Zero<T>.Value);
                if (na.Length != nb.Length) return na.Length.CompareTo(nb.Length);
                int r = na.SequenceCompareTo(nb);
                if (r != 0) return r;
                continue;
            }
            int cr = char.ToUpperInvariant(ca).CompareTo(char.ToUpperInvariant(cb));
            if (cr != 0) return cr;
            ia++; ib++;
        }
        return (a.Length - ia).CompareTo(b.Length - ib);
    }

    private static char C<T>(T x) where T : unmanaged => typeof(T) == typeof(byte) ? (char)System.Runtime.CompilerServices.Unsafe.As<T, byte>(ref x) : System.Runtime.CompilerServices.Unsafe.As<T, char>(ref x);

    private static class Zero<T> where T : unmanaged
    {
        public static readonly T Value = typeof(T) == typeof(byte) ? (T)(object)(byte)'0' : (T)(object)'0';
    }

    /// <summary>
    /// The files a Start menu lists: the best name matches, and content matches (best first) getting at least a third of the
    /// <paramref name="take"/> places, so file names can't crowd them out. namesOnly (contents still coming): just the name
    /// rows that stay where they are once those arrive. keep drops files the menu already lists elsewhere.
    /// </summary>
    public static List<int> QuickList(SearchResult result, string text, int take, bool namesOnly, Func<int, bool>? keep = null)
    {
        keep ??= _ => true;
        // a typed content: search is already best-match first (your documents first); re-ranking by name would bury them
        var list = (result.Ranked ? result.Ids : RankForQuickSearch(result, text, take * 2)).Where(keep).Take(take).ToList();
        if (namesOnly) return list.Take(take - take / 3).ToList();
        var content = result.Ids.Skip(result.ContentFrom).Where(keep).Take(take).ToList();
        int room = Math.Min(content.Count, Math.Max(take - list.Count, take / 3));
        if (list.Count > take - room) list.RemoveRange(take - room, list.Count - (take - room));
        list.AddRange(content.Take(room));
        return list;
    }

    /// <summary>Ranks a capped result set for the Start-menu style quick search: apps and exact/prefix name matches first.</summary>
    public static IEnumerable<int> RankForQuickSearch(SearchResult result, string query, int take)
    {
        var index = result.Index;
        var entries = index.Entries;
        string q = query.Trim();
        var scored = new List<(int id, int score)>(Math.Min(result.Ids.Length, 20000));
        int limit = Math.Min(result.ContentFrom, 20000);   // name matches only; content-only matches are merged in by the caller
        for (int i = 0; i < limit; i++)
        {
            int id = result.Ids[i];
            ref var e = ref entries[id];
            if (e.IsDeleted) continue; // deleted since the search ran
            string name = index.NameOf(id);
            int score = 0;
            string ext = FileTypes.ExtensionOf(name);
            bool isApp = ext.Equals("lnk", StringComparison.OrdinalIgnoreCase) || ext.Equals("exe", StringComparison.OrdinalIgnoreCase) || ext.Equals("url", StringComparison.OrdinalIgnoreCase);
            string stem = ext.Length > 0 ? name[..^(ext.Length + 1)] : name;
            if (stem.Equals(q, StringComparison.OrdinalIgnoreCase)) score += 1000;
            else if (stem.StartsWith(q, StringComparison.OrdinalIgnoreCase)) score += 600;
            else if (name.Contains(q, StringComparison.OrdinalIgnoreCase)) score += 200;
            if (isApp)
            {
                score += 300;
                string path = index.PathOf(id);
                if (path.Contains("\\Start Menu\\", StringComparison.OrdinalIgnoreCase)) score += 500;
                if (path.Contains("\\Desktop\\", StringComparison.OrdinalIgnoreCase)) score += 200;
            }
            if (e.IsDirectory) score += 100;
            score -= Math.Min(90, name.Length / 2);
            scored.Add((id, score));
        }
        return scored.OrderByDescending(s => s.score).ThenBy(s => s.id).Select(s => s.id).Take(take);
    }
}
