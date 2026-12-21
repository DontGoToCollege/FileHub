using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text;

namespace FileHub.Core.Indexing;

/// <summary>One indexed file or directory. Kept as a compact struct in a flat array (Everything-style); its name lives in
/// the index's name pool (<see cref="FileIndex.Name"/>, <see cref="FileIndex.NameOf"/>).</summary>
public struct Entry
{
    internal long NameRef;      // where the name is in the pool (FileIndex.Pack), -1 == deleted (tombstone); one 8-byte write, so never torn
    public int Parent;          // index of parent entry, -1 for volume roots
    internal int NextSibling;   // id + 1 of the previous child added to the same folder, 0 = none (fills padding: still 48 bytes)
    public long Size;
    public long Modified;       // DateTime UTC ticks
    public long Created;        // DateTime UTC ticks
    public FileAttributes Attributes;
    internal int FirstChild;    // id + 1 of the newest child, 0 = none (padding too)

    public readonly bool IsDirectory => (Attributes & FileAttributes.Directory) != 0;
    public readonly bool IsDeleted => NameRef < 0;
}

/// <summary>
/// In-memory, columnar-ish file index. Reads are lock-free (readers grab the array reference and
/// count once); mutations (add / remove / rename) are serialized with a lock.
/// </summary>
public sealed class FileIndex
{
    private Entry[] _entries;
    private int _count;
    private int _deleted;
    private readonly object _lock = new();
    private readonly Dictionary<string, int> _dirs;              // full path -> id (directories only)

    // Names, Everything-style: one pool of 4 MB chunks instead of a string per entry (2.6M strings were ~300 MB of the heap
    // and 2.6M objects for the GC to walk). A name whose characters all fit in a byte (Latin-1: nearly all) takes 1 byte
    // a character, any other 2 (UTF-16, kept at an even offset). Chunks are only ever added, never moved, so a reader holding
    // an old chunk array still finds every name it can see. Renamed and deleted names stay in the pool until the next
    // rebuild or start (a few MB a day).
    private const int ChunkBits = 22, ChunkSize = 1 << ChunkBits;
    private const int MaxNameLength = 0xFFFF;
    private byte[][] _chunks;
    private int _chunkUsed;   // bytes used in the last chunk

    public FileIndex(int capacity = 1 << 16)
    {
        _entries = new Entry[Math.Max(16, capacity)];
        _dirs = new Dictionary<string, int>(Math.Max(16, capacity / 8), StringComparer.OrdinalIgnoreCase);
        _chunks = new[] { new byte[(int)Math.Clamp(capacity * 24L, 4096, ChunkSize)] };   // a small part-index gets a small pool
    }

    // packed name reference: length bits 0-15, 2-byte characters bit 16, offset bits 17-38, chunk bits 39-62
    private static long Pack(int chunk, int offset, int length, bool wide) => (long)chunk << 39 | (long)offset << 17 | (wide ? 1L << 16 : 0) | (uint)length;

    /// <summary>Copies a name into the pool and returns its reference; caller holds the lock.</summary>
    private long StoreName(ReadOnlySpan<char> name)
    {
        if (name.Length > MaxNameLength) name = name[..MaxNameLength];   // NTFS names stop at 255; only an odd root path could get near
        bool wide = name.IndexOfAnyExceptInRange((char)0, (char)0xFF) >= 0;
        int bytes = wide ? name.Length * 2 : name.Length;
        var chunk = _chunks[^1];
        int at = wide ? (_chunkUsed + 1) & ~1 : _chunkUsed;
        if (at + bytes > chunk.Length)
        {
            chunk = new byte[Math.Max(ChunkSize, bytes)];
            var grown = new byte[_chunks.Length + 1][];
            _chunks.CopyTo(grown, 0);
            grown[^1] = chunk;
            Volatile.Write(ref _chunks, grown);   // published before any entry points into it
            at = 0;
        }
        if (wide) MemoryMarshal.AsBytes(name).CopyTo(chunk.AsSpan(at));
        else Encoding.Latin1.GetBytes(name, chunk.AsSpan(at));
        _chunkUsed = at + bytes;
        return Pack(_chunks.Length - 1, at, name.Length, wide);
    }

    /// <summary>
    /// An entry's name, without allocating: a view into the pool, or (for 1-byte names, nearly all) decoded into
    /// <paramref name="buffer"/> (256 characters covers every NTFS name; a longer root path gets an array of its own).
    /// Empty for a deleted entry.
    /// </summary>
    /// <param name="max">only the first this many characters (the name-sort key needs 8)</param>
    public ReadOnlySpan<char> Name(in Entry e, Span<char> buffer, int max = int.MaxValue)
    {
        long r = e.NameRef;   // one aligned 8-byte read: never half of an old reference and half of a new one
        if (r < 0) return default;
        int length = Math.Min((int)(r & 0xFFFF), max), offset = (int)((r >> 17) & (ChunkSize - 1)), chunk = (int)(r >> 39);
        var bytes = Volatile.Read(ref _chunks)[chunk];
        if ((r & 1L << 16) != 0) return MemoryMarshal.Cast<byte, char>(bytes.AsSpan(offset, length * 2));
        if (length > buffer.Length) buffer = new char[length];
        Widen(bytes.AsSpan(offset, length), buffer);
        return buffer[..length];
    }

    /// <summary>The name as its stored Latin-1 bytes, without decoding (nearly every name); false for a 2-byte name or a
    /// deleted entry. Lets sorting compare two names without turning either into characters.</summary>
    public bool TryLatin1(in Entry e, out ReadOnlySpan<byte> name)
    {
        long r = e.NameRef;
        if (r < 0 || (r & 1L << 16) != 0) { name = default; return false; }
        name = Volatile.Read(ref _chunks)[(int)(r >> 39)].AsSpan((int)((r >> 17) & (ChunkSize - 1)), (int)(r & 0xFFFF));
        return true;
    }

    /// <summary>The extension (after the last dot, like <see cref="Search.FileTypes.ExtensionSpan"/>), decoding only that part.</summary>
    public ReadOnlySpan<char> Extension(in Entry e, Span<char> buffer)
    {
        long r = e.NameRef;
        if (r < 0) return default;
        int length = (int)(r & 0xFFFF), offset = (int)((r >> 17) & (ChunkSize - 1)), chunk = (int)(r >> 39);
        var bytes = Volatile.Read(ref _chunks)[chunk];
        if ((r & 1L << 16) != 0) return Search.FileTypes.ExtensionSpan(MemoryMarshal.Cast<byte, char>(bytes.AsSpan(offset, length * 2)));
        var name = bytes.AsSpan(offset, length);
        int dot = name.LastIndexOf((byte)'.');
        if (dot < 0 || dot == length - 1) return default;
        var ext = name[(dot + 1)..];
        if (ext.Length > buffer.Length) buffer = new char[ext.Length];
        Widen(ext, buffer);
        return buffer[..ext.Length];
    }

    /// <summary>Latin-1 bytes to UTF-16, 16 at a time (Encoding.Latin1.GetChars's checks cost more than a short name's copy:
    /// searches over 2.6M names ran up to twice as slow with it).</summary>
    private static void Widen(ReadOnlySpan<byte> src, Span<char> dst)
    {
        ref byte s = ref MemoryMarshal.GetReference(src);
        ref ushort d = ref Unsafe.As<char, ushort>(ref MemoryMarshal.GetReference(dst));
        int i = 0, n = src.Length;
        if (Vector128.IsHardwareAccelerated)
            for (; i + 16 <= n; i += 16)
            {
                var (lo, hi) = Vector128.Widen(Vector128.LoadUnsafe(ref s, (nuint)i));
                lo.StoreUnsafe(ref d, (nuint)i);
                hi.StoreUnsafe(ref d, (nuint)i + 8);
            }
        for (; i < n; i++) Unsafe.Add(ref d, i) = Unsafe.Add(ref s, i);
    }

    public ReadOnlySpan<char> Name(int id, Span<char> buffer) => Name(in _entries[id], buffer);

    /// <summary>An entry's name as a string (allocates): for display and the few callers that keep it. Empty when deleted.</summary>
    [SkipLocalsInit]
    public string NameOf(int id)
    {
        if (id < 0 || id >= _count) return string.Empty;
        return new string(Name(in _entries[id], stackalloc char[256]));
    }

    /// <summary>Pool bytes in use, for the Hub and the bench.</summary>
    public long NameBytes { get { var c = Volatile.Read(ref _chunks); return (long)(c.Length - 1) * ChunkSize + _chunkUsed; } }

    public int Count => Volatile.Read(ref _count);
    public int DeletedCount => Volatile.Read(ref _deleted);
    public int LiveCount => Count - DeletedCount;
    public Entry[] Entries => _entries;          // snapshot; use together with Count
    public object SyncRoot => _lock;
    public DateTime BuiltUtc { get; set; }
    public IReadOnlyList<int> Roots => _roots;
    private readonly List<int> _roots = new();

    public ref Entry this[int id] => ref _entries[id];

    // ------------------------------------------------------------------ mutation

    public int AddRoot(string rootPath)
    {
        lock (_lock)
        {
            string norm = NormalizeDir(rootPath);
            if (_dirs.TryGetValue(norm, out int existing)) return existing;
            int id = AppendNoLock(norm, -1, 0, 0, 0, FileAttributes.Directory);
            _dirs[norm] = id;
            _roots.Add(id);
            return id;
        }
    }

    public int Add(ReadOnlySpan<char> name, int parent, long size, long modified, long created, FileAttributes attrs)
    {
        lock (_lock)
        {
            int id = AppendNoLock(name, parent, size, modified, created, attrs);
            if ((attrs & FileAttributes.Directory) != 0) _dirs[PathOf(id)] = id;
            return id;
        }
    }

    /// <summary>Fast append used by the crawler; caller guarantees the directory dictionary is kept in sync via <see cref="RegisterDirectory"/>.</summary>
    public int AppendRaw(ReadOnlySpan<char> name, int parent, long size, long modified, long created, FileAttributes attrs)
    {
        lock (_lock) return AppendNoLock(name, parent, size, modified, created, attrs);
    }

    public void RegisterDirectory(string fullPath, int id)
    {
        lock (_lock) _dirs[NormalizeDir(fullPath)] = id;
    }

    private int AppendNoLock(ReadOnlySpan<char> name, int parent, long size, long modified, long created, FileAttributes attrs)
    {
        // a big index grows by an eighth: built or loaded at its exact size, doubling on the first few new files left
        // half of a 2.5M-entry array (~100 MB) empty
        if (_count == _entries.Length) Array.Resize(ref _entries, _entries.Length < 1 << 20 ? _entries.Length * 2 : _entries.Length + (_entries.Length >> 3));
        int id = _count;
        _entries[id] = new Entry { NameRef = StoreName(name), Parent = parent, Size = size, Modified = modified, Created = created, Attributes = attrs,
                                   NextSibling = parent >= 0 ? _entries[parent].FirstChild : 0 };
        if (parent >= 0) _entries[parent].FirstChild = id + 1;
        Volatile.Write(ref _count, id + 1);
        _changes++;
        return id;
    }

    public void Remove(int id)
    {
        lock (_lock)
        {
            if (id < 0 || id >= _count || _entries[id].IsDeleted) return;
            RemoveNoLock(id);
        }
    }

    private void RemoveNoLock(int id)
    {
        ref var e = ref _entries[id];
        if (e.IsDeleted) return;
        _changes++;
        if (!e.IsDirectory) { Volatile.Write(ref e.NameRef, -1); _deleted++; return; }
        // a folder: find its whole subtree in one forward pass (a child's id is always above its parent's, since entries
        // are only appended and moves are remove + add), not one full-index scan per subfolder
        var entries = _entries; int count = _count;
        var inTree = new bool[count - id];
        inTree[0] = true;
        var gone = new List<int> { id };
        for (int i = id + 1; i < count; i++)
        {
            int p = entries[i].Parent;
            if (p >= id && !entries[i].IsDeleted && inTree[p - id]) { inTree[i - id] = true; gone.Add(i); }
        }
        foreach (int i in gone)
            if (entries[i].IsDirectory) _dirs.Remove(PathOf(i));   // paths read before any name is cleared
        foreach (int i in gone) Volatile.Write(ref entries[i].NameRef, -1);
        _deleted += gone.Count;
    }

    /// <summary>Drops a root and its whole tree (a drive unplugged or set aside).</summary>
    public void RemoveRoot(int rootId)
    {
        lock (_lock) { if (rootId >= 0 && rootId < _count && !_entries[rootId].IsDeleted) RemoveNoLock(rootId); _roots.Remove(rootId); }
    }

    /// <summary>A copy of one root's tree as an index of its own (a drive set aside while it's unplugged).</summary>
    [SkipLocalsInit]
    public FileIndex ExtractRoot(int rootId)
    {
        lock (_lock)
        {
            var entries = _entries; int count = _count;
            var part = new FileIndex(1 << 16) { BuiltUtc = BuiltUtc };
            var map = new int[count - rootId];   // a child's id is always above its parent's (see RemoveNoLock)
            Array.Fill(map, -1);
            Span<char> buf = stackalloc char[256];
            map[0] = part.AddRoot(NameOf(rootId));
            for (int i = rootId + 1; i < count; i++)
            {
                ref var e = ref entries[i];
                if (e.IsDeleted || e.Parent < rootId || map[e.Parent - rootId] < 0) continue;
                int id = map[i - rootId] = part.AppendRaw(Name(in e, buf), map[e.Parent - rootId], e.Size, e.Modified, e.Created, e.Attributes);
                if (e.IsDirectory) part.RegisterDirectory(part.PathOf(id), id);
            }
            return part;
        }
    }

    /// <summary>Adds another index's trees; <paramref name="rootName"/> renames its root (a drive back under another letter).</summary>
    [SkipLocalsInit]
    public void Merge(FileIndex part, string? rootName = null)
    {
        var map = new int[part.Count];
        var entries = part.Entries;
        Span<char> buf = stackalloc char[256];
        for (int i = 0; i < part.Count; i++)
        {
            ref var e = ref entries[i];
            if (e.IsDeleted || (e.Parent >= 0 && map[e.Parent] < 0)) { map[i] = -1; continue; }
            if (e.Parent < 0) map[i] = AddRoot(rootName ?? part.NameOf(i));
            else
            {
                map[i] = AppendRaw(part.Name(in e, buf), map[e.Parent], e.Size, e.Modified, e.Created, e.Attributes);
                if (e.IsDirectory) RegisterDirectory(PathOf(map[i]), map[i]);
            }
        }
    }

    public void Rename(int id, string newName)
    {
        lock (_lock)
        {
            if (id < 0 || id >= _count) return;
            ref var e = ref _entries[id];
            if (e.IsDeleted) return;
            if (e.IsDirectory)
            {
                string oldPath = PathOf(id);
                // rebuild directory keys for this subtree
                var affected = _dirs.Where(kv => kv.Key.Length >= oldPath.Length && kv.Key.StartsWith(oldPath, StringComparison.OrdinalIgnoreCase)
                                                 && (kv.Key.Length == oldPath.Length || kv.Key[oldPath.Length] == '\\')).ToList();
                foreach (var kv in affected) _dirs.Remove(kv.Key);
                Volatile.Write(ref e.NameRef, StoreName(newName));
                foreach (var kv in affected) _dirs[PathOf(kv.Value)] = kv.Value;
            }
            else Volatile.Write(ref e.NameRef, StoreName(newName));
        }
    }

    public void Update(int id, long size, long modified, FileAttributes attrs)
    {
        lock (_lock)
        {
            if (id < 0 || id >= _count) return;
            ref var e = ref _entries[id];
            if (e.IsDeleted) return;
            e.Size = size; e.Modified = modified; e.Attributes = attrs;
            _changes++;
        }
    }

    private long[]? _folderSizes;
    private int _changes, _sizesStamp;
    private long _sizesAt;

    /// <summary>Total size of everything under a folder, from one reverse pass over the whole index (a child's id is
    /// always above its parent's). Recomputed after changes, at most every 2 s, so a busy folder can't make every lookup pay.</summary>
    public long FolderSize(int id)
    {
        lock (_lock)
        {
            if (id < 0 || id >= _count) return 0;
            if (_folderSizes == null || _sizesStamp != _changes && Environment.TickCount64 - _sizesAt > 2000)
            {
                var t = new long[_count];
                for (int i = _count - 1; i >= 0; i--)
                {
                    ref var e = ref _entries[i];
                    if (e.IsDeleted) continue;
                    if (!e.IsDirectory) t[i] = e.Size;
                    if (e.Parent >= 0 && e.Parent < i) t[e.Parent] += t[i];
                }
                _folderSizes = t; _sizesStamp = _changes; _sizesAt = Environment.TickCount64;
            }
            return id < _folderSizes.Length ? _folderSizes[id] : 0;
        }
    }

    /// <summary>Size, files and folders under the given folders (not counting them), in one forward pass over the index (a
    /// child's id is always above its parent's): ~10 ms for millions of entries, however many subfolders there are.</summary>
    public (long Bytes, int Files, int Folders) SubtreeTotals(IReadOnlyCollection<int> roots)
    {
        lock (_lock)
        {
            var inside = new bool[_count];
            foreach (int r in roots) if (r >= 0 && r < _count) inside[r] = true;
            long bytes = 0; int files = 0, folders = 0;
            for (int i = 0; i < _count; i++)
            {
                ref var e = ref _entries[i];
                if (e.IsDeleted || inside[i] || e.Parent < 0 || e.Parent >= i || !inside[e.Parent]) continue;
                inside[i] = true;
                if (e.IsDirectory) folders++; else { files++; bytes += e.Size; }
            }
            return (bytes, files, folders);
        }
    }

    // ------------------------------------------------------------------ queries

    /// <summary>The full path, each name decoded straight into the path being built.</summary>
    [SkipLocalsInit]
    public string PathOf(int id)
    {
        var entries = _entries;
        if (id < 0 || id >= _count) return string.Empty;
        Span<int> chain = stackalloc int[512];
        int depth = 0;
        int cur = id;
        while (cur >= 0 && depth < chain.Length)
        {
            chain[depth++] = cur;
            cur = entries[cur].Parent;
        }
        Span<char> buf = stackalloc char[1024];
        int len = 0;
        var chunks = Volatile.Read(ref _chunks);
        for (int i = depth - 1; i >= 0; i--)
        {
            long r = entries[chain[i]].NameRef;
            if (r < 0) continue;
            int n = (int)(r & 0xFFFF), offset = (int)((r >> 17) & (ChunkSize - 1));
            if (len + 1 + n > buf.Length)
            {
                var bigger = new char[Math.Max(buf.Length * 2, len + 1 + n)];
                buf[..len].CopyTo(bigger);
                buf = bigger;
            }
            if (len > 0 && buf[len - 1] != '\\') buf[len++] = '\\';
            var bytes = chunks[(int)(r >> 39)];
            if ((r & 1L << 16) != 0) MemoryMarshal.Cast<byte, char>(bytes.AsSpan(offset, n * 2)).CopyTo(buf[len..]);
            else Widen(bytes.AsSpan(offset, n), buf[len..]);
            len += n;
        }
        return new string(buf[..len]);
    }

    public string ParentPathOf(int id)
    {
        int p = _entries[id].Parent;
        return p < 0 ? string.Empty : PathOf(p);
    }

    public int FindDirectory(string path)
    {
        lock (_lock) return _dirs.TryGetValue(NormalizeDir(path), out int id) ? id : -1;
    }

    [SkipLocalsInit]
    public int FindChild(int parent, string name)
    {
        lock (_lock)
        {
            if ((uint)parent >= (uint)_count) return -1;
            Span<char> buf = stackalloc char[256];
            for (ref int link = ref _entries[parent].FirstChild; LiveChild(ref link) is int i and >= 0; link = ref _entries[i].NextSibling)
                if (Name(in _entries[i], buf).Equals(name, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }

    public int FindByPath(string fullPath)
    {
        fullPath = fullPath.TrimEnd('\\');
        int dir = FindDirectory(fullPath);
        if (dir >= 0) return dir;
        int sep = fullPath.LastIndexOf('\\');
        if (sep <= 0) return -1;
        string parentPath = sep == 2 && fullPath[1] == ':' ? fullPath[..3] : fullPath[..sep];
        int parent = FindDirectory(parentPath);
        if (parent < 0) return -1;
        return FindChild(parent, fullPath[(sep + 1)..]);
    }

    public int[] Children(int parent)
    {
        lock (_lock) return ChildrenNoLock(parent);
    }

    private int[] ChildrenNoLock(int parent) => ChildListNoLock(parent).ToArray();

    /// <summary>A folder's live children, ids ascending, from its own chain (FirstChild → NextSibling, kept by every append):
    /// never a scan of the whole index, which took ~5-15 ms a folder under the lock and held up folder loads (0.3.210).</summary>
    private List<int> ChildListNoLock(int parent)
    {
        var list = new List<int>();
        if ((uint)parent >= (uint)_count) return list;
        for (ref int link = ref _entries[parent].FirstChild; LiveChild(ref link) is int i and >= 0; link = ref _entries[i].NextSibling) list.Add(i);
        list.Reverse();   // the chain runs newest first
        return list;
    }

    /// <summary>The live child a chain link points to (-1 at the end), unlinking deleted ones on the way so a folder with
    /// heavy churn doesn't keep walking its old tombstones. Caller holds the lock.</summary>
    private int LiveChild(ref int link)
    {
        var entries = _entries;
        while (link > 0 && entries[link - 1].IsDeleted) link = entries[link - 1].NextSibling;
        return link - 1;
    }

    public bool IsDescendantOf(int id, int ancestor)
    {
        var entries = _entries;
        int cur = entries[id].Parent;
        int guard = 0;
        while (cur >= 0 && guard++ < 512)
        {
            if (cur == ancestor) return true;
            cur = entries[cur].Parent;
        }
        return false;
    }

    public IEnumerable<string> DirectoryPaths()
    {
        lock (_lock) return _dirs.Keys.ToArray();
    }

    public static string NormalizeDir(string path)
    {
        if (path.Length == 3 && path[1] == ':' && path[2] == '\\') return path.ToUpperInvariant();
        if (path.Length == 2 && path[1] == ':') return path.ToUpperInvariant() + "\\";
        return path.TrimEnd('\\');
    }

    /// <summary>
    /// Writes the live entries for the snapshot (index.fhdb format 1: built ticks, count, then per entry the name as
    /// BinaryWriter writes a string, parent, size, modified, created, attributes), ids renumbered without deleted and
    /// orphaned ones. Copies the entry array under the lock (~30 ms) and writes outside it; the names stay put in the pool.
    /// </summary>
    [SkipLocalsInit]
    public void WriteCompact(BinaryWriter bw)
    {
        Entry[] copy; int count;
        lock (_lock) { count = _count; copy = new Entry[count]; Array.Copy(_entries, copy, count); }
        var map = new int[count];
        int live = 0;
        for (int i = 0; i < count; i++)
        {
            ref var e = ref copy[i];
            map[i] = e.IsDeleted || (e.Parent >= 0 && map[e.Parent] < 0) ? -1 : live++;   // orphans go too
        }
        bw.Write(BuiltUtc.Ticks);
        bw.Write(live);
        Span<char> chars = stackalloc char[256];
        Span<byte> utf8 = stackalloc byte[256 * 3];
        for (int i = 0; i < count; i++)
        {
            if (map[i] < 0) continue;
            ref var e = ref copy[i];
            var name = Name(in e, chars);
            var bytes = name.Length * 3 <= utf8.Length ? utf8 : new byte[name.Length * 3];
            int n = Encoding.UTF8.GetBytes(name, bytes);
            bw.Write7BitEncodedInt(n);
            bw.Write(bytes[..n]);
            bw.Write(e.Parent < 0 ? -1 : map[e.Parent]);
            bw.Write(e.Size);
            bw.Write(e.Modified);
            bw.Write(e.Created);
            bw.Write((int)e.Attributes);
        }
    }
}
