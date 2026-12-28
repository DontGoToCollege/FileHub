using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>
/// App-wide access to portable (MTP/WPD) devices for <em>browsing</em> — an iPhone's camera roll shown and used like a
/// folder. All WPD COM runs on one dedicated STA thread (the apartment the async bulk-property callback needs; on a
/// thread-pool thread it hangs) and open devices are cached, so listing a folder and fetching its thumbnails never
/// reopen the device. Paths are "::WPD:&lt;pnpId&gt;" (the device root) or "::WPD:&lt;pnpId&gt;&gt;&lt;objectId&gt;".
/// Every folder's listing is kept (memory + FileHub-Data\device-folders.json), so going back to a folder — Back/Forward,
/// a hotkey, the next session, even with the phone locked or unplugged — shows at once; the device is asked again only
/// when the listing is older than <see cref="FreshFor"/> or on F5.
/// </summary>
public static class WpdService
{
    public const string Prefix = "::WPD:";

    /// <summary>How long a folder's listing is trusted without asking the device again (Refresh always asks).</summary>
    private static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(2);

    public static bool IsWpd(string? path) => path != null && path.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>Splits a WPD path into its device id and object id ("DEVICE" = the root).</summary>
    public static (string Pnp, string Obj) Parse(string path)
    {
        string rest = path[Prefix.Length..];
        int i = rest.IndexOf('>');
        return i < 0 ? (rest, PortableDevice.RootObjectId) : (rest[..i], rest[(i + 1)..]);
    }

    public static string Make(string pnp, string obj) => obj is PortableDevice.RootObjectId or "" ? Prefix + pnp : Prefix + pnp + ">" + obj;

    /// <summary>A device folder's children (path = the device root or a folder inside it), as browse entries: the kept
    /// listing while it's fresh (no device call), else the device's. With <paramref name="refresh"/> the device is always
    /// asked. When the device can't answer (unplugged, locked, a COM error) the kept listing stands.</summary>
    public static List<Entry> ListFolder(string path, bool refresh = false)
    {
        EnsureLoaded();
        var (pnp, obj) = Parse(path);
        // fresh = listed recently over the device's current connection: a phone renumbers its folders when it's
        // reconnected, so a listing from an earlier connection (or session) is only ever a preview
        if (!refresh && _lists.TryGetValue(path, out var kept) && _session.TryGetValue(pnp, out var current)
            && kept.Session == current && DateTime.UtcNow - kept.At < FreshFor) return kept.Entries;
        var list = AskDevice(path);
        // not connected, a COM error, or a locked phone (its root lists nothing): the kept listing stands
        if (list == null || (list.Count == 0 && IsRoot(path))) return _lists.TryGetValue(path, out var old) ? old.Entries : new List<Entry>();
        return list;
    }

    private static bool IsRoot(string path) => Parse(path).Obj is PortableDevice.RootObjectId or "";

    /// <summary>The device's own listing of a folder, kept when it's a real answer. Null when the device couldn't answer;
    /// empty at the root when the phone is locked (not kept: a locked phone isn't an empty one).</summary>
    private static List<Entry>? AskDevice(string path)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (pnp, obj) = Parse(path);
        var list = Run(() => Device(pnp) is { } d
            ? d.Children(obj).Select(c => new Entry(Make(pnp, c.Id), c.Name, c.IsFolder, c.Size, c.ModifiedUtc)).ToList()
            : null, pnp);
        if (list == null || (list.Count == 0 && IsRoot(path))) return list;
        Log.Info($"WPD list {obj}: {list.Count:N0} items in {sw.ElapsedMilliseconds} ms");
        _lists[path] = new Listing(DateTime.UtcNow, _session.GetValueOrDefault(pnp), list);
        Remember(path, list);
        SaveSoon();
        return list;
    }

    /// <summary>A folder's kept listing however old (null if it was never listed): shown at once while the device is asked.</summary>
    public static List<Entry>? CachedListing(string path)
    {
        EnsureLoaded();
        return _lists.TryGetValue(path, out var kept) ? kept.Entries : null;
    }

    /// <summary>The parent folder's path for "up"; null at the device root (the caller goes to This PC). Cache-only, so
    /// it never blocks the UI thread; falls back to the device root for a path we didn't descend through.</summary>
    public static string? Parent(string path)
    {
        EnsureLoaded();
        var (pnp, obj) = Parse(path);
        if (obj is PortableDevice.RootObjectId or "") return null;
        return _parent.TryGetValue(path, out var p) ? p : Make(pnp, PortableDevice.RootObjectId);
    }

    /// <summary>The object's thumbnail bytes (the small JPEG the device exposes), or null when it has none. Runs at
    /// background priority so it never delays navigation on the shared WPD thread.</summary>
    public static byte[]? Thumbnail(string path) => Run(() => { var (pnp, obj) = Parse(path); return Device(pnp)?.Thumbnail(obj); }, Parse(path).Pnp, DispatcherPriority.Background);

    /// <summary>A stable key for a device file's stored thumbnail (thumbs.db): its name and size, which survive
    /// reconnects and restarts (object ids may not). Null for a path we haven't listed.</summary>
    public static string? ThumbKey(string path) => _entry.TryGetValue(path, out var e) ? "wpd:" + e.Name + "|" + e.Size : null;

    /// <summary>Copies a device file's bytes to a stream (for opening or exporting). Runs on the WPD thread. False when the
    /// phone couldn't give all of it.</summary>
    public static bool CopyTo(string path, Stream dest, Action<int>? progress = null)
        => Run(() => { var (pnp, obj) = Parse(path); if (Device(pnp) is not { } d) return false; d.CopyTo(obj, dest, progress); return true; }, Parse(path).Pnp);

    /// <summary>The file as a local copy, made once and reused while its size still matches — what Copy, Open with and
    /// Windows' menu work on. Null when it couldn't be copied (the caller says so).</summary>
    public static string? LocalCopy(string path)
    {
        CleanOldCopies();
        _entry.TryGetValue(path, out var e);
        string name = e?.Name ?? NameOf(path);
        string dir = Path.Combine(CopiesRoot, Safe(Parse(path).Obj));
        string local = Path.Combine(dir, name);
        // one copy per file at a time: a second asker (the same file dropped twice) waits and then reuses it, instead of
        // failing on the half-written .fhpart. Copies queue on the phone's one thread anyway.
        lock (_copyLocks.GetOrAdd(local, _ => new object()))
        try
        {
            if (File.Exists(local) && (e == null || new FileInfo(local).Length == e.Size)) return local;
            Directory.CreateDirectory(dir);
            string tmp = local + ".fhpart";
            bool whole;
            using (var fs = File.Create(tmp)) whole = CopyTo(path, fs);
            long got = new FileInfo(tmp).Length;
            if (!whole || (e != null ? got != e.Size : got == 0)) { File.Delete(tmp); return null; }   // the device stopped part way
            File.Move(tmp, local, true);
            if (e != null && e.ModifiedUtc != default) File.SetLastWriteTimeUtc(local, e.ModifiedUtc);
            return local;
        }
        catch (Exception ex) { Log.Warn($"Device copy {name}: {ex.Message}"); return null; }
    }

    private static readonly ConcurrentDictionary<string, object> _copyLocks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A listed phone file's entry (name, size, date), or null.</summary>
    public static Entry? EntryOf(string path) { EnsureLoaded(); return _entry.TryGetValue(path, out var e) ? e : null; }

    /// <summary>The device's friendly name, or null when it isn't connected. Only off the UI thread.</summary>
    public static string? DeviceName(string pnp) => Run(() => Device(pnp)?.FriendlyName, pnp);

    /// <summary>Remembers a device's friendly name (from the This PC listing) so the root's title shows instantly, and
    /// starts reading the kept listings in the background so the first click into the phone is instant too.</summary>
    public static void CacheDeviceName(string pnp, string name)
    {
        _name[Make(pnp, PortableDevice.RootObjectId)] = name;
        if (!_loaded) ThreadPool.QueueUserWorkItem(_ => EnsureLoaded());
    }

    /// <summary>A browse location's display name — cache-only, so it never blocks the UI thread.</summary>
    public static string NameOf(string path)
    {
        EnsureLoaded();
        if (_name.TryGetValue(path, out var n)) return n;
        var (pnp, obj) = Parse(path);
        return obj is PortableDevice.RootObjectId or "" && _name.TryGetValue(Make(pnp, PortableDevice.RootObjectId), out var dn) ? dn
             : obj is PortableDevice.RootObjectId or "" ? "iPhone" : "Folder";
    }

    public sealed record Entry(string Path, string Name, bool IsFolder, long Size, DateTime ModifiedUtc);

    // ---- kept listings -------------------------------------------------------------------------

    /// <summary>A folder's listing, when it was made, and over which connection (<see cref="_session"/>).</summary>
    private sealed record Listing(DateTime At, int Session, List<Entry> Entries);

    private static readonly ConcurrentDictionary<string, Listing> _lists = new();   // folder wpd path -> its last listing
    private static readonly ConcurrentDictionary<string, int> _session = new();     // pnp id -> its current connection's number
    private static int _sessionCounter = Random.Shared.Next(1, int.MaxValue / 2);   // random start: a saved listing never matches
    private static readonly ConcurrentDictionary<string, string> _name = new();     // wpd path -> display name
    private static readonly ConcurrentDictionary<string, string> _parent = new();   // wpd path -> parent wpd path
    private static readonly ConcurrentDictionary<string, Entry> _entry = new();     // file wpd path -> its entry (name, size, date)
    private static readonly object _cacheGate = new();
    private static volatile bool _loaded;
    private static System.Threading.Timer? _saveTimer;

    private static string CacheFile => Path.Combine(Paths.DataDir, "device-folders.json");

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        lock (_cacheGate)
        {
            if (_loaded) return;
            try
            {
                if (File.Exists(CacheFile) && JsonSerializer.Deserialize<Dictionary<string, Listing>>(File.ReadAllBytes(CacheFile)) is { } saved)
                    foreach (var (folder, l) in saved) if (_lists.TryAdd(folder, l)) Remember(folder, l.Entries);
            }
            catch (Exception e) { Log.Warn("Device folder cache unreadable: " + e.Message); }
            _loaded = true;
        }
    }

    private static void Remember(string folder, List<Entry> entries)
    {
        foreach (var e in entries)
        {
            _name[e.Path] = e.Name;
            _parent[e.Path] = folder;
            if (!e.IsFolder) _entry[e.Path] = e;
        }
        lock (_searchGate) _search = null;
    }

    // ---- phone index: every folder of a connected phone, kept, so search finds its files (unplugged too) ----------

    /// <summary>A phone file or folder as search sees it: its entry, the folder it's in as a readable path
    /// ("Apple iPhone\Internal Storage\202611_a"), and its own readable path (what path searches match).</summary>
    public sealed record SearchItem(Entry Entry, string Folder, string DisplayPath);

    /// <summary>The phone pass's line for indexing status ("" until a phone has been seen).</summary>
    public static string StatusText { get; private set; } = "";
    public static bool IsIndexing { get; private set; }
    public static event Action? StatusChanged;

    private static List<SearchItem>? _search;   // made again after any listing changes (Remember)
    private static readonly object _searchGate = new();

    /// <summary>Every kept phone file and folder, connected or not: what search matches.</summary>
    public static List<SearchItem> SearchSet()
    {
        EnsureLoaded();
        lock (_searchGate)
        {
            if (_search != null) return _search;
            var list = new List<SearchItem>();
            foreach (var (folder, l) in _lists)
            {
                string where = DisplayFolder(folder);
                foreach (var e in l.Entries) list.Add(new SearchItem(e, where, where + "\\" + e.Name));
            }
            return _search = list;
        }
    }

    /// <summary>A phone folder as a readable path from the device's name down ("Apple iPhone\Internal Storage\202611_a").</summary>
    public static string DisplayFolder(string path)
    {
        var parts = new List<string>();
        string p = path;
        for (int guard = 0; guard < 64; guard++)
        {
            parts.Add(NameOf(p));
            if (IsRoot(p)) break;
            p = _parent.TryGetValue(p, out var up) ? up : Make(Parse(p).Pnp, PortableDevice.RootObjectId);
        }
        parts.Reverse();
        return string.Join("\\", parts);
    }

    /// <summary>A phone folder's key for its saved view: the device id plus the folder names below its root (object ids
    /// change on every connection, names don't). Null while a name or parent on the way isn't known yet.</summary>
    public static string? ViewKey(string path)
    {
        EnsureLoaded();
        var (pnp, _) = Parse(path);
        var parts = new List<string>();
        string p = path;
        for (int guard = 0; !IsRoot(p); guard++)
        {
            if (guard == 64 || !_name.TryGetValue(p, out var n) || !_parent.TryGetValue(p, out var up)) return null;
            parts.Add(n);
            p = up;
        }
        parts.Reverse();
        return parts.Count == 0 ? Prefix + pnp : Prefix + pnp + "\\" + string.Join("\\", parts);
    }

    /// <summary>Every kept phone folder below <paramref name="root"/> (the phone index keeps them all).</summary>
    public static List<string> FoldersUnder(string root)
    {
        EnsureLoaded();
        return _lists.Keys.Where(f => IsUnder(f, root)).ToList();
    }

    /// <summary>True when a phone path is inside a phone folder (any depth).</summary>
    public static bool IsUnder(string path, string folder)
    {
        if (IsRoot(folder)) return Parse(path).Pnp == Parse(folder).Pnp && path != folder;
        string p = path;
        for (int guard = 0; guard < 64 && _parent.TryGetValue(p, out var up); guard++)
        {
            if (up == folder) return true;
            p = up;
        }
        return false;
    }

    private static readonly ConcurrentDictionary<string, DateTime> _nextWalk = new();   // pnp id -> when to walk it again
    private static readonly ConcurrentDictionary<string, int> _fails = new();           // pnp id -> walks in a row that couldn't finish
    private static System.Threading.Timer? _watch;
    private static string _present = "\0";
    private static int _watching;

    /// <summary>Starts watching for phones: every 3 s one cheap call lists the portable devices plugged in (no COM, no
    /// phone access); a phone that appears is walked in the background, and again every 10 minutes while it stays.</summary>
    /// <summary>Raised on a worker thread when a portable device is plugged in or out, with the phones connected now.</summary>
    public static event Action<List<(string Id, string Name)>>? DevicesChanged;

    public static void StartWatching() => _watch ??= new System.Threading.Timer(_ => Watch(), null, 5000, 3000);

    private static void Watch()
    {
        if (Interlocked.Exchange(ref _watching, 1) == 1) return;   // a walk is still running
        try
        {
            string present = PresentDevices();
            bool changed = present != _present;
            _present = present;
            if (!changed && !_nextWalk.Values.Any(due => DateTime.UtcNow >= due)) return;
            // a USB drive shows up as a portable device too: it's already indexed by its drive letter
            var phones = PortableDevices.Phones();
            if (changed) DevicesChanged?.Invoke(phones);   // before the walk, which can take a while
            foreach (var gone in _nextWalk.Keys.Except(phones.Select(p => p.Id)).ToList()) _nextWalk.TryRemove(gone, out _);   // walked again when it's back
            foreach (var (id, name) in phones)
            {
                CacheDeviceName(id, name);
                if (_nextWalk.TryGetValue(id, out var due) && DateTime.UtcNow < due) continue;
                int files = Walk(id, name);
                // done: again in 10 minutes. Locked or stopped part way: again in 30 s, then 1, 2, 4… up to 10 minutes while
                // it stays that way (each try holds the phone thread for a few seconds)
                int fails = files >= 0 ? 0 : _fails.AddOrUpdate(id, 1, (_, n) => n + 1);
                if (files >= 0) _fails.TryRemove(id, out _);
                _nextWalk[id] = DateTime.UtcNow + (files >= 0 ? TimeSpan.FromMinutes(10) : TimeSpan.FromSeconds(Math.Min(600, 30 << Math.Min(fails - 1, 5))));
            }
        }
        catch (Exception e) { Log.Warn("Phone watch: " + e.Message); }
        finally { Interlocked.Exchange(ref _watching, 0); }
    }

    /// <summary>
    /// Lists every folder of a phone from the device (a few hundred ms for thousands of photos), then drops the kept
    /// folders it didn't find: an earlier connection's folder numbers (a reconnected phone renumbers them) would otherwise
    /// show every photo twice in search. Returns the number of files, or -1 when the phone is locked (nothing to read).
    /// </summary>
    private static int Walk(string pnp, string name)
    {
        IsIndexing = true; StatusText = $"Phone: reading {name}…"; StatusChanged?.Invoke();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        string root = Make(pnp, PortableDevice.RootObjectId);
        var seen = new HashSet<string>();
        var stack = new Stack<string>();
        stack.Push(root);
        int files = 0;
        bool complete = true, locked = false;
        while (stack.Count > 0)
        {
            string folder = stack.Pop();
            if (!seen.Add(folder)) continue;
            var list = AskDevice(folder);
            if (list == null) { complete = false; break; }   // unplugged part way: keep what we have
            if (list.Count == 0 && folder == root) { locked = true; break; }
            foreach (var e in list) if (e.IsFolder) stack.Push(e.Path); else files++;
        }
        if (complete && !locked)
        {
            foreach (var key in _lists.Keys)
                if ((key == root || key.StartsWith(root + ">", StringComparison.Ordinal)) && !seen.Contains(key) && _lists.TryRemove(key, out var stale))
                    foreach (var e in stale.Entries) _entry.TryRemove(e.Path, out _);
            lock (_searchGate) _search = null;
            SaveSoon();
            Log.Info($"Phone indexed: {name}, {files:N0} files in {seen.Count:N0} folders, {sw.ElapsedMilliseconds} ms");
        }
        IsIndexing = false;
        StatusText = locked || !complete ? $"Phone: unlock {name} to finish indexing it" : $"Phone: {files:N0} files on {name}";
        StatusChanged?.Invoke();
        if (!complete) Log.Info($"Phone index of {name} stopped part way after {seen.Count:N0} folders (locked?); trying again later");
        return locked || !complete ? -1 : files;   // -1: try again in 30 s
    }

    /// <summary>A phone the index keeps: its files and folders, whether it's plugged in now, when it was last read.</summary>
    public sealed record KeptPhone(string Pnp, string Name, int Files, int Folders, bool Connected, DateTime LastReadUtc);

    /// <summary>Every phone with kept listings, plugged in or not (Hub → Index &amp; database).</summary>
    public static List<KeptPhone> KeptPhones()
    {
        EnsureLoaded();
        string present = _present;
        return _lists.GroupBy(kv => Parse(kv.Key).Pnp).Select(g => new KeptPhone(g.Key, NameOf(Make(g.Key, PortableDevice.RootObjectId)),
                g.Sum(kv => kv.Value.Entries.Count(e => !e.IsFolder)), g.Count(),
                present.Contains(g.Key, StringComparison.OrdinalIgnoreCase), g.Max(kv => kv.Value.At)))
            .ToList();
    }

    /// <summary>The kept listings file's size (all phones).</summary>
    public static long KeptBytes => File.Exists(CacheFile) ? new FileInfo(CacheFile).Length : 0;

    private static readonly Guid WpdInterface =new("6AC27878-A6FA-4155-BA85-F98F491D4F33");   // GUID_DEVINTERFACE_WPD

    /// <summary>The portable devices plugged in now, as one string to compare (a config-manager call: no COM, no device access).</summary>
    private static string PresentDevices()
    {
        var g = WpdInterface;
        if (CM_Get_Device_Interface_List_SizeW(out int len, ref g, null, 0) != 0 || len <= 1) return "";
        var buf = new char[len];
        return CM_Get_Device_Interface_ListW(ref g, null, buf, len, 0) == 0 ? new string(buf) : "";
    }

    [System.Runtime.InteropServices.DllImport("cfgmgr32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_List_SizeW(out int len, ref Guid guid, string? deviceId, int flags);
    [System.Runtime.InteropServices.DllImport("cfgmgr32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_ListW(ref Guid guid, string? deviceId, char[] buffer, int len, int flags);

    /// <summary>Writes the kept listings 3 s after the last change (one write for a burst of browsing).</summary>
    private static void SaveSoon()
    {
        lock (_cacheGate) (_saveTimer ??= new System.Threading.Timer(_ => Save())).Change(3000, Timeout.Infinite);
    }

    private static void Save()
    {
        try
        {
            // folders not seen for a month go (a reconnected phone's old folder numbers would otherwise pile up)
            var cutoff = DateTime.UtcNow.AddDays(-30);
            var snapshot = _lists.Where(kv => kv.Value.At > cutoff).ToDictionary(kv => kv.Key, kv => kv.Value);
            string tmp = CacheFile + ".tmp";
            File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(snapshot));
            File.Move(tmp, CacheFile, true);
        }
        catch (Exception e) { Log.Warn("Device folder cache not saved: " + e.Message); }
    }

    // ---- local copies --------------------------------------------------------------------------

    private static string CopiesRoot => Path.Combine(Path.GetTempPath(), "FileHub-Device");
    private static bool _cleaned;

    private static string Safe(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    /// <summary>Once a session: local copies older than a day go (they're only a cache).</summary>
    private static void CleanOldCopies()
    {
        if (_cleaned) return;
        _cleaned = true;
        try
        {
            if (!Directory.Exists(CopiesRoot)) return;
            var cutoff = DateTime.UtcNow.AddDays(-1);
            foreach (var d in new DirectoryInfo(CopiesRoot).EnumerateDirectories()) if (d.LastWriteTimeUtc < cutoff) try { d.Delete(true); } catch { }
            foreach (var f in new DirectoryInfo(CopiesRoot).EnumerateFiles()) if (f.LastWriteTimeUtc < cutoff) try { f.Delete(); } catch { }
        }
        catch { }
    }

    // ---- one STA thread owns every open device -------------------------------------------------

    private static Dispatcher? _sta;
    private static readonly object _gate = new();
    private static readonly Dictionary<string, PortableDevice> _open = new();   // pnpId -> cached open device

    private static Dispatcher Sta()
    {
        if (_sta != null) return _sta;
        lock (_gate)
        {
            if (_sta != null) return _sta;
            var ready = new TaskCompletionSource<Dispatcher>();
            var t = new Thread(() => { ready.SetResult(Dispatcher.CurrentDispatcher); Dispatcher.Run(); }) { IsBackground = true, Name = "FileHub.Wpd" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            _sta = ready.Task.Result;
        }
        return _sta;
    }

    /// <summary>Runs <paramref name="f"/> on the WPD STA thread. Navigation runs at Send (highest) so it jumps ahead of
    /// queued background thumbnail work; on a COM failure the device is dropped so the next call reopens it.</summary>
    private static T? Run<T>(Func<T> f, string pnp, DispatcherPriority priority = DispatcherPriority.Send)
    {
        Log.OffUiThread("A wait for the phone (WPD)");
        return Sta().Invoke(() =>
        {
            try { return f(); }
            catch (Exception e)
            {
                Log.Warn("WPD: " + e.Message);
                if (_open.Remove(pnp, out var d)) try { d.Dispose(); } catch { }
                return default;
            }
        }, priority);
    }

    /// <summary>The open device for a pnp id, opened and cached on first use (call only on the STA thread).</summary>
    private static PortableDevice? Device(string pnp)
    {
        if (_open.TryGetValue(pnp, out var d)) return d;
        var name = PortableDevices.List().FirstOrDefault(x => x.Id == pnp).Name;
        if (name == null) return null;
        d = new PortableDevice(pnp, name);
        _open[pnp] = d;
        _session[pnp] = Interlocked.Increment(ref _sessionCounter);   // a new connection: earlier listings become previews
        return d;
    }
}
