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
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var list = Run(() => Device(pnp) is { } d
            ? d.Children(obj).Select(c => new Entry(Make(pnp, c.Id), c.Name, c.IsFolder, c.Size, c.ModifiedUtc)).ToList()
            : null, pnp);
        // a locked phone lists nothing at its root: that's not "the phone is empty", so the kept listing stands
        bool lockedRoot = list is { Count: 0 } && (obj is PortableDevice.RootObjectId or "") && _lists.ContainsKey(path);
        if (list == null || lockedRoot) return _lists.TryGetValue(path, out var old) ? old.Entries : new List<Entry>();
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

    /// <summary>Copies a device file's bytes to a stream (for opening or exporting). Runs on the WPD thread.</summary>
    public static void CopyTo(string path, Stream dest, Action<int>? progress = null)
        => Run<object?>(() => { var (pnp, obj) = Parse(path); Device(pnp)?.CopyTo(obj, dest, progress); return null; }, Parse(path).Pnp);

    /// <summary>The file as a local copy, made once and reused while its size still matches — what Copy, Open with and
    /// Windows' menu work on. Null when it couldn't be copied (the caller says so).</summary>
    public static string? LocalCopy(string path)
    {
        CleanOldCopies();
        _entry.TryGetValue(path, out var e);
        string name = e?.Name ?? NameOf(path);
        string dir = Path.Combine(CopiesRoot, Safe(Parse(path).Obj));
        string local = Path.Combine(dir, name);
        try
        {
            if (File.Exists(local) && (e == null || new FileInfo(local).Length == e.Size)) return local;
            Directory.CreateDirectory(dir);
            string tmp = local + ".fhpart";
            using (var fs = File.Create(tmp)) CopyTo(path, fs);
            long got = new FileInfo(tmp).Length;
            if (e != null ? got != e.Size : got == 0) { File.Delete(tmp); return null; }   // the device stopped part way
            File.Move(tmp, local, true);
            if (e != null && e.ModifiedUtc != default) File.SetLastWriteTimeUtc(local, e.ModifiedUtc);
            return local;
        }
        catch (Exception ex) { Log.Warn($"Device copy {name}: {ex.Message}"); return null; }
    }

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
    }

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
    private static T? Run<T>(Func<T> f, string pnp, DispatcherPriority priority = DispatcherPriority.Send) => Sta().Invoke(() =>
    {
        try { return f(); }
        catch (Exception e)
        {
            Log.Warn("WPD: " + e.Message);
            if (_open.Remove(pnp, out var d)) try { d.Dispose(); } catch { }
            return default;
        }
    }, priority);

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
