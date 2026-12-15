using System.IO;
using System.Windows.Threading;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>
/// App-wide access to portable (MTP/WPD) devices for <em>browsing</em> — an iPhone's camera roll shown and used like a
/// folder. All WPD COM runs on one dedicated STA thread (the apartment the async bulk-property callback needs; on a
/// thread-pool thread it hangs) and open devices are cached, so listing a folder and fetching its thumbnails never
/// reopen the device. Paths are "::WPD:&lt;pnpId&gt;" (the device root) or "::WPD:&lt;pnpId&gt;&gt;&lt;objectId&gt;".
/// </summary>
public static class WpdService
{
    public const string Prefix = "::WPD:";

    public static bool IsWpd(string? path) => path != null && path.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>Splits a WPD path into its device id and object id ("DEVICE" = the root).</summary>
    public static (string Pnp, string Obj) Parse(string path)
    {
        string rest = path[Prefix.Length..];
        int i = rest.IndexOf('>');
        return i < 0 ? (rest, PortableDevice.RootObjectId) : (rest[..i], rest[(i + 1)..]);
    }

    public static string Make(string pnp, string obj) => obj is PortableDevice.RootObjectId or "" ? Prefix + pnp : Prefix + pnp + ">" + obj;

    /// <summary>A device folder's children (path = the device root or a folder inside it), as browse entries.</summary>
    public static List<Entry> ListFolder(string path) => Run(() =>
    {
        var (pnp, obj) = Parse(path);
        var d = Device(pnp);
        if (d == null) return new List<Entry>();
        var list = new List<Entry>();
        foreach (var c in d.Children(obj)) list.Add(new Entry(Make(pnp, c.Id), c.Name, c.IsFolder, c.Size, c.ModifiedUtc));
        return list;
    }, Parse(path).Pnp) ?? new List<Entry>();

    /// <summary>The parent folder's path for "up"; null at the device root (the caller goes to This PC).</summary>
    public static string? Parent(string path) => Run(() =>
    {
        var (pnp, obj) = Parse(path);
        if (obj is PortableDevice.RootObjectId or "") return null;
        var p = Device(pnp)?.ParentOf(obj);
        return string.IsNullOrEmpty(p) || p == PortableDevice.RootObjectId ? Make(pnp, PortableDevice.RootObjectId) : Make(pnp, p);
    }, Parse(path).Pnp);

    /// <summary>The object's thumbnail bytes (the small JPEG the device exposes), or null when it has none.</summary>
    public static byte[]? Thumbnail(string path) => Run(() => { var (pnp, obj) = Parse(path); return Device(pnp)?.Thumbnail(obj); }, Parse(path).Pnp);

    /// <summary>Copies a device file's bytes to a stream (for opening or exporting). Runs on the WPD thread.</summary>
    public static void CopyTo(string path, Stream dest, Action<int>? progress = null)
        => Run<object?>(() => { var (pnp, obj) = Parse(path); Device(pnp)?.CopyTo(obj, dest, progress); return null; }, Parse(path).Pnp);

    /// <summary>The device's friendly name, or null when it isn't connected.</summary>
    public static string? DeviceName(string pnp) => Run(() => Device(pnp)?.FriendlyName, pnp);

    /// <summary>A browse location's display name: the device's name at the root, else the folder's own name.</summary>
    public static string NameOf(string path) => Run(() =>
    {
        var (pnp, obj) = Parse(path);
        return obj is PortableDevice.RootObjectId or "" ? Device(pnp)?.FriendlyName : Device(pnp)?.Info(obj)?.Name;
    }, Parse(path).Pnp) ?? "Device";

    public sealed record Entry(string Path, string Name, bool IsFolder, long Size, DateTime ModifiedUtc);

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

    /// <summary>Runs <paramref name="f"/> on the WPD STA thread. On a COM failure the device is dropped so the next call reopens it.</summary>
    private static T? Run<T>(Func<T> f, string pnp) => Sta().Invoke(() =>
    {
        try { return f(); }
        catch (Exception e)
        {
            Log.Warn("WPD: " + e.Message);
            if (_open.Remove(pnp, out var d)) try { d.Dispose(); } catch { }
            return default;
        }
    });

    /// <summary>The open device for a pnp id, opened and cached on first use (call only on the STA thread).</summary>
    private static PortableDevice? Device(string pnp)
    {
        if (_open.TryGetValue(pnp, out var d)) return d;
        var name = PortableDevices.List().FirstOrDefault(x => x.Id == pnp).Name;
        if (name == null) return null;
        d = new PortableDevice(pnp, name);
        _open[pnp] = d;
        return d;
    }
}
