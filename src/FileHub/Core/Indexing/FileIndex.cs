using System.IO;

namespace FileHub.Core.Indexing;

/// <summary>One indexed file or directory. Kept as a compact struct in a flat array (Everything-style).</summary>
public struct Entry
{
    public string? Name;        // null == deleted (tombstone)
    public int Parent;          // index of parent entry, -1 for volume roots
    public long Size;
    public long Modified;       // DateTime UTC ticks
    public long Created;        // DateTime UTC ticks
    public FileAttributes Attributes;

    public readonly bool IsDirectory => (Attributes & FileAttributes.Directory) != 0;
    public readonly bool IsDeleted => Name is null;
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
    private readonly Dictionary<int, List<int>> _childrenCache = new();   // parent id -> live child ids, kept up to date incrementally

    public FileIndex(int capacity = 1 << 16)
    {
        _entries = new Entry[Math.Max(16, capacity)];
        _dirs = new Dictionary<string, int>(Math.Max(16, capacity / 8), StringComparer.OrdinalIgnoreCase);
    }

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

    public int Add(string name, int parent, long size, long modified, long created, FileAttributes attrs)
    {
        lock (_lock)
        {
            int id = AppendNoLock(name, parent, size, modified, created, attrs);
            if ((attrs & FileAttributes.Directory) != 0) _dirs[PathOf(id)] = id;
            return id;
        }
    }

    /// <summary>Fast append used by the crawler; caller guarantees the directory dictionary is kept in sync via <see cref="RegisterDirectory"/>.</summary>
    public int AppendRaw(string name, int parent, long size, long modified, long created, FileAttributes attrs)
    {
        lock (_lock) return AppendNoLock(name, parent, size, modified, created, attrs);
    }

    public void RegisterDirectory(string fullPath, int id)
    {
        lock (_lock) _dirs[NormalizeDir(fullPath)] = id;
    }

    private int AppendNoLock(string name, int parent, long size, long modified, long created, FileAttributes attrs)
    {
        // a big index grows by an eighth: built or loaded at its exact size, doubling on the first few new files left
        // half of a 2.5M-entry array (~100 MB) empty
        if (_count == _entries.Length) Array.Resize(ref _entries, _entries.Length < 1 << 20 ? _entries.Length * 2 : _entries.Length + (_entries.Length >> 3));
        int id = _count;
        _entries[id] = new Entry { Name = name, Parent = parent, Size = size, Modified = modified, Created = created, Attributes = attrs };
        Volatile.Write(ref _count, id + 1);
        _changes++;
        if (parent >= 0 && _childrenCache.Count > 0 && _childrenCache.TryGetValue(parent, out var siblings)) siblings.Add(id);
        return id;
    }

    public void Remove(int id)
    {
        lock (_lock)
        {
            if (id < 0 || id >= _count || _entries[id].Name is null) return;
            RemoveNoLock(id);
        }
    }

    private void RemoveNoLock(int id)
    {
        ref var e = ref _entries[id];
        if (e.Name is null) return;
        _changes++;
        if (_childrenCache.TryGetValue(e.Parent, out var siblings)) siblings.Remove(id);
        if (!e.IsDirectory) { e.Name = null; _deleted++; return; }
        // a folder: find its whole subtree in one forward pass (a child's id is always above its parent's, since entries
        // are only appended and moves are remove + add), not one full-index scan per subfolder
        var entries = _entries; int count = _count;
        var inTree = new bool[count - id];
        inTree[0] = true;
        var gone = new List<int> { id };
        for (int i = id + 1; i < count; i++)
        {
            int p = entries[i].Parent;
            if (p >= id && entries[i].Name is not null && inTree[p - id]) { inTree[i - id] = true; gone.Add(i); }
        }
        foreach (int i in gone)
            if (entries[i].IsDirectory) { _dirs.Remove(PathOf(i)); _childrenCache.Remove(i); }   // paths read before any name is cleared
        foreach (int i in gone) entries[i].Name = null;
        _deleted += gone.Count;
    }

    /// <summary>Drops a root and its whole tree (a drive unplugged or set aside).</summary>
    public void RemoveRoot(int rootId)
    {
        lock (_lock) { if (rootId >= 0 && rootId < _count && _entries[rootId].Name is not null) RemoveNoLock(rootId); _roots.Remove(rootId); }
    }

    /// <summary>A copy of one root's tree as an index of its own (a drive set aside while it's unplugged).</summary>
    public FileIndex ExtractRoot(int rootId)
    {
        lock (_lock)
        {
            var entries = _entries; int count = _count;
            var part = new FileIndex(1 << 16) { BuiltUtc = BuiltUtc };
            var map = new int[count - rootId];   // a child's id is always above its parent's (see RemoveNoLock)
            Array.Fill(map, -1);
            map[0] = part.AddRoot(entries[rootId].Name!);
            for (int i = rootId + 1; i < count; i++)
            {
                ref var e = ref entries[i];
                if (e.Name is null || e.Parent < rootId || map[e.Parent - rootId] < 0) continue;
                int id = map[i - rootId] = part.AppendRaw(e.Name, map[e.Parent - rootId], e.Size, e.Modified, e.Created, e.Attributes);
                if (e.IsDirectory) part.RegisterDirectory(part.PathOf(id), id);
            }
            return part;
        }
    }

    /// <summary>Adds another index's trees; <paramref name="rootName"/> renames its root (a drive back under another letter).</summary>
    public void Merge(FileIndex part, string? rootName = null)
    {
        var map = new int[part.Count];
        var entries = part.Entries;
        for (int i = 0; i < part.Count; i++)
        {
            ref var e = ref entries[i];
            if (e.Name is null || (e.Parent >= 0 && map[e.Parent] < 0)) { map[i] = -1; continue; }
            if (e.Parent < 0) map[i] = AddRoot(rootName ?? e.Name);
            else
            {
                map[i] = AppendRaw(e.Name, map[e.Parent], e.Size, e.Modified, e.Created, e.Attributes);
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
            if (e.Name is null) return;
            if (e.IsDirectory)
            {
                string oldPath = PathOf(id);
                // rebuild directory keys for this subtree
                var affected = _dirs.Where(kv => kv.Key.Length >= oldPath.Length && kv.Key.StartsWith(oldPath, StringComparison.OrdinalIgnoreCase)
                                                 && (kv.Key.Length == oldPath.Length || kv.Key[oldPath.Length] == '\\')).ToList();
                foreach (var kv in affected) _dirs.Remove(kv.Key);
                e.Name = newName;
                foreach (var kv in affected) _dirs[PathOf(kv.Value)] = kv.Value;
            }
            else e.Name = newName;
        }
    }

    public void Update(int id, long size, long modified, FileAttributes attrs)
    {
        lock (_lock)
        {
            if (id < 0 || id >= _count) return;
            ref var e = ref _entries[id];
            if (e.Name is null) return;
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
                    if (e.Name is null) continue;
                    if (!e.IsDirectory) t[i] = e.Size;
                    if (e.Parent >= 0 && e.Parent < i) t[e.Parent] += t[i];
                }
                _folderSizes = t; _sizesStamp = _changes; _sizesAt = Environment.TickCount64;
            }
            return id < _folderSizes.Length ? _folderSizes[id] : 0;
        }
    }

    // ------------------------------------------------------------------ queries

    [ThreadStatic] private static System.Text.StringBuilder? _pathBuilder;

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
        var sb = _pathBuilder ??= new System.Text.StringBuilder(260);
        sb.Clear();
        for (int i = depth - 1; i >= 0; i--)
        {
            var name = entries[chain[i]].Name ?? string.Empty;
            if (sb.Length > 0 && sb[^1] != '\\') sb.Append('\\');
            sb.Append(name);
        }
        return sb.ToString();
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

    public int FindChild(int parent, string name)
    {
        lock (_lock)
        {
            var entries = _entries;
            foreach (int i in ChildListNoLock(parent))
                if (entries[i].Name is { } n && string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) return i;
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

    /// <summary>Child list for a folder: one full scan the first time, then maintained by Add/Remove.</summary>
    private List<int> ChildListNoLock(int parent)
    {
        if (_childrenCache.TryGetValue(parent, out var cached)) return cached;
        var list = new List<int>();
        var entries = _entries; int count = _count;
        for (int i = 0; i < count; i++)
            if (entries[i].Parent == parent && entries[i].Name is not null) list.Add(i);
        if (_childrenCache.Count > 4096) _childrenCache.Clear();
        _childrenCache[parent] = list;
        return list;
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

    /// <summary>Copies live entries into a new compacted index with remapped ids.</summary>
    public FileIndex Compact()
    {
        lock (_lock)
        {
            var map = new int[_count];
            var result = new FileIndex(LiveCount + 1024) { BuiltUtc = BuiltUtc };
            for (int i = 0; i < _count; i++)
            {
                ref var e = ref _entries[i];
                if (e.Name is null) { map[i] = -1; continue; }
                int parent = e.Parent < 0 ? -1 : map[e.Parent];
                if (e.Parent >= 0 && parent < 0) { map[i] = -1; continue; } // orphan
                if (parent < 0) map[i] = result.AddRoot(e.Name);
                else
                {
                    map[i] = result.AppendRaw(e.Name, parent, e.Size, e.Modified, e.Created, e.Attributes);
                    if (e.IsDirectory) result.RegisterDirectory(result.PathOf(map[i]), map[i]);
                }
            }
            return result;
        }
    }
}
