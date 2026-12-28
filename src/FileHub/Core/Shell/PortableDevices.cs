using System.IO;
using System.Runtime.InteropServices;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace FileHub.Core.Shell;

/// <summary>
/// Phones, cameras and other MTP/WPD devices through Windows' built-in Portable Devices API — no Apple software or
/// other dependency. This is how FileHub browses an iPhone's photos and videos (its camera roll) and imports them,
/// faster than Explorer (keeps originals, no HEIC conversion, and the caller can copy several at once).
/// </summary>
public static class PortableDevices
{
    /// <summary>The portable devices plugged in now, as (pnp id, friendly name).</summary>
    public static List<(string Id, string Name)> List()
    {
        Platform.Log.OffUiThread("Listing phones (WPD)");
        var list = new List<(string, string)>();
        var mgr = (IPortableDeviceManager)new PortableDeviceManager();
        uint count = 0;
        mgr.GetDevices(null, ref count);
        if (count == 0) return list;
        var ids = new string[count];
        mgr.GetDevices(ids, ref count);
        foreach (var id in ids.Take((int)count))
        {
            uint n = 0;
            mgr.GetDeviceFriendlyName(id, null, ref n);
            var name = new char[n];
            if (n > 0) mgr.GetDeviceFriendlyName(id, name, ref n);
            list.Add((id, n > 0 ? new string(name, 0, (int)n).TrimEnd('\0') : id));
        }
        return list;
    }

    /// <summary>The devices worth showing as portable devices: phones, cameras… A USB stick (a "wpdbusenum" id) is
    /// listed here too but already has a drive letter.</summary>
    public static List<(string Id, string Name)> Phones() => LastPhones = List().Where(d => !d.Id.Contains("wpdbusenum", StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>What the last <see cref="Phones"/> found: all the window's thread may show without asking Windows.</summary>
    public static List<(string Id, string Name)> LastPhones { get; private set; } = new();

    /// <summary>True when any portable device is connected (an iPhone shows up here even with Apple's daemon stopped).</summary>
    public static bool Any() => List().Count > 0;
}

/// <summary>One open portable device. Not thread-safe; use one per worker, or serialize calls.</summary>
public sealed class PortableDevice : IDisposable
{
    public const string RootObjectId = "DEVICE";
    private static readonly string[] MediaExtensions =
        { ".jpg", ".jpeg", ".heic", ".heif", ".png", ".gif", ".tiff", ".tif", ".webp", ".dng", ".raw", ".bmp",
          ".mov", ".mp4", ".m4v", ".avi", ".hevc", ".3gp" };

    private readonly IPortableDevice _device;
    private readonly IPortableDeviceContent _content;
    private readonly IPortableDeviceProperties _props;
    public string FriendlyName { get; }

    public PortableDevice(string pnpId, string friendlyName)
    {
        Platform.Log.OffUiThread("Opening a phone (WPD)");
        FriendlyName = friendlyName;
        var info = (IPortableDeviceValues)new PortableDeviceValues();
        info.SetStringValue(Keys.ClientName, "FileHub");
        info.SetUnsignedIntegerValue(Keys.ClientMajor, 1);
        info.SetUnsignedIntegerValue(Keys.ClientMinor, 0);
        info.SetUnsignedIntegerValue(Keys.ClientRevision, 0);
        _device = (IPortableDevice)new PortableDeviceFTM();
        Check(_device.Open(pnpId, info), "opening the device");   // a failed open used to leave _content null: "Object reference not set" later
        Check(_device.Content(out _content), "reading its contents");
        Check(_content.Properties(out _props), "reading its properties");
    }

    public sealed record Item(string Id, string Name, bool IsFolder, long Size, DateTime ModifiedUtc, string ParentId = "");

    /// <summary>WPD reports failures as return codes: turn one into an exception that says which step failed.</summary>
    private static void Check(int hr, string what) { if (hr < 0) throw new COMException($"{what} failed (0x{hr:X8})", hr); }

    /// <summary>The object's parent id (WPD_OBJECT_PARENT_ID); "" for the device root. Used by "up" when browsing.</summary>
    public string ParentOf(string objectId)
    {
        var keys = (IPortableDeviceKeyCollection)new PortableDeviceKeyCollection();
        keys.Add(Keys.ParentId);
        return _props.GetValues(objectId, keys, out var v) is (0 or 1) && v.GetStringValue(Keys.ParentId, out var p) == 0 ? p : "";
    }

    /// <summary>The object's thumbnail bytes (WPD_RESOURCE_THUMBNAIL — the small JPEG an iPhone exposes, as Explorer shows),
    /// or null when it has none. Cheap: no full-file copy.</summary>
    public byte[]? Thumbnail(string objectId)
    {
        try
        {
            _content.Transfer(out var res);
            try
            {
                // an iPhone has no WPD_RESOURCE_THUMBNAIL; it exposes a small reduced image under its own resource key instead
                foreach (var key in new[] { Keys.ResourceThumbnail, Keys.ResourceAppleThumb })
                {
                    uint optimal = 0;
                    if (res.GetStream(objectId, key, 0, ref optimal, out var stream) is not 0 || stream == null) continue;
                    try
                    {
                        using var ms = new MemoryStream();
                        var buf = new byte[Math.Max((int)optimal, 1 << 16)];
                        var read = Marshal.AllocCoTaskMem(4);
                        try { while (true) { stream.Read(buf, buf.Length, read); int got = Marshal.ReadInt32(read); if (got <= 0) break; ms.Write(buf, 0, got); } }
                        finally { Marshal.FreeCoTaskMem(read); }
                        if (ms.Length > 0) return ms.ToArray();
                    }
                    finally { Marshal.ReleaseComObject(stream); }
                }
                return null;
            }
            finally { Marshal.ReleaseComObject(res); }
        }
        catch { return null; }
    }

    /// <summary>The children of an object ("DEVICE" is the device root). Reads every child's properties in one batched
    /// WPD call (QueueGetValuesByObjectList), which is far faster over MTP than a round trip per file — the reason
    /// Explorer is slow here.</summary>
    public List<Item> Children(string objectId)
    {
        var ids = new List<string>();
        Check(_content.EnumObjects(0, objectId, null, out var en), "listing a folder");
        var batch = new string[64];
        while (true)
        {
            uint fetched = 0;
            int hr = en.Next((uint)batch.Length, batch, ref fetched);
            for (int i = 0; i < fetched; i++) ids.Add(batch[i]);
            if (hr != 0 || fetched == 0) break;
        }
        return ids.Count == 0 ? new List<Item>() : BulkDescribe(ids);
    }

    private IPortableDevicePropertiesBulk? _bulk;

    private List<Item> BulkDescribe(List<string> ids)
    {
        // retry the cast whenever it's null (don't cache a transient failure: a per-item fallback on a big folder is ~50 ms each)
        _bulk ??= _props as IPortableDevicePropertiesBulk;
        if (_bulk == null) return ids.Select(DescribeOne).OfType<Item>().ToList();   // device without the bulk API

        var objectIds = (IPortableDevicePropVariantCollection)new PortableDevicePropVariantCollection();
        foreach (var id in ids)
        {
            var pv = new PropVariant { Vt = 31 /* VT_LPWSTR */, Pointer = Marshal.StringToCoTaskMemUni(id) };
            objectIds.Add(in pv);
            Marshal.FreeCoTaskMem(pv.Pointer);
        }
        var cb = new BulkCollector();
        Check(_bulk.QueueGetValuesByObjectList(objectIds, PropertyKeys(), cb, out var ctx), "asking for a folder's details");
        Check(_bulk.Start(in ctx), "asking for a folder's details");
        // a locked iPhone lists its storage but not its photo folders: it keeps calling back with nothing in them, so
        // only new items count as an answer. Give up after 5 s without one, cancelled so the device is free again.
        // No cap in all: an iPhone's first listing of a big folder (3,877 photos) gave ~20 items/s for minutes, and a 30 s
        // cap cut it off on every try (2026-12-15).
        while (!cb.Done.Wait(1_000))
        {
            if (Environment.TickCount64 - Interlocked.Read(ref cb.LastProgress) > 5_000)
            {
                try { _bulk.Cancel(in ctx); } catch { }
                throw new TimeoutException($"the device stopped answering ({cb.Items.Count:N0} of {ids.Count:N0} read; is it locked?)");
            }
        }
        return cb.Items;
    }

    /// <summary>One object's details (name, kind, size, date, parent) — used for a folder's own title when browsing.</summary>
    public Item? Info(string objectId) => DescribeOne(objectId);

    private Item? DescribeOne(string id)
    {
        if (_props.GetValues(id, PropertyKeys(), out var v) is not (0 or 1)) return null;   // S_FALSE = some props absent, rest valid
        return ItemFromValues(v, id);
    }

    private static IPortableDeviceKeyCollection PropertyKeys()
    {
        var keys = (IPortableDeviceKeyCollection)new PortableDeviceKeyCollection();
        keys.Add(Keys.ObjectId); keys.Add(Keys.ContentType); keys.Add(Keys.Name); keys.Add(Keys.OriginalFileName);
        keys.Add(Keys.Size); keys.Add(Keys.DateModified); keys.Add(Keys.DateCreated); keys.Add(Keys.ParentId);
        return keys;
    }

    internal static Item ItemFromValues(IPortableDeviceValues v, string? knownId = null)
    {
        string id = knownId ?? (v.GetStringValue(Keys.ObjectId, out var oid) == 0 ? oid : "");
        bool folder = v.GetGuidValue(Keys.ContentType, out var ct) == 0 && (ct == Guids.Folder || ct == Guids.FunctionalObject);
        string name = v.GetStringValue(Keys.OriginalFileName, out var fn) == 0 && fn.Length > 0 ? fn
                    : v.GetStringValue(Keys.Name, out var nm) == 0 ? nm : id;
        long size = v.GetUnsignedLargeIntegerValue(Keys.Size, out var sz) == 0 ? (long)sz : 0;
        DateTime mod = ReadDate(v, Keys.DateModified) ?? ReadDate(v, Keys.DateCreated) ?? default;
        string parent = v.GetStringValue(Keys.ParentId, out var pid) == 0 ? pid : "";
        return new Item(id, name, folder, size, mod, parent);
    }

    // WPD date properties come back as VT_DATE (an OLE date double) on an iPhone, not a string — read the raw PROPVARIANT.
    private static DateTime? ReadDate(IPortableDeviceValues v, PropertyKey key)
    {
        if (v.GetValue(key, out var pv) != 0) return null;
        try
        {
            switch (pv.Vt)
            {
                case 7:  return DateTime.SpecifyKind(DateTime.FromOADate(BitConverter.Int64BitsToDouble(pv.Pointer.ToInt64())), DateTimeKind.Local).ToUniversalTime();  // VT_DATE
                case 31: return DateTime.TryParse(Marshal.PtrToStringUni(pv.Pointer), out var d) ? d.ToUniversalTime() : null;  // VT_LPWSTR
                case 0 or 10: return null;   // VT_EMPTY / VT_ERROR: the object has no date (folders), not worth a warning
                default: FileHub.Platform.Log.Warn($"WPD date property came back as VT {pv.Vt}"); return null;
            }
        }
        finally { try { PropVariantClear(ref pv); } catch { } }
    }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant pvar);

    public static bool IsMedia(string fileName) => MediaExtensions.Contains(Path.GetExtension(fileName).ToLowerInvariant());

    /// <summary>A photo or video on the device, with the folder it sits in below the storage root (e.g. "202611_a").</summary>
    public sealed record MediaFile(string Id, string Name, long Size, DateTime ModifiedUtc, string RelFolder);

    /// <summary>Every photo/video on the device, walking its folders. <paramref name="progress"/> gets the running count.</summary>
    public List<MediaFile> AllMedia(Action<int>? progress = null, Func<bool>? cancelled = null)
    {
        var media = new List<MediaFile>();
        var stack = new Stack<(string Id, string Rel, int Depth)>();
        stack.Push((RootObjectId, "", 0));
        while (stack.Count > 0)
        {
            if (cancelled?.Invoke() == true) break;
            var (id, rel, depth) = stack.Pop();
            // recurse into anything that isn't a media file (folders, storage and album objects don't always report a
            // content type), and collect the media files — robust against WPD content-type quirks
            foreach (var child in Children(id))
                if (!child.IsFolder && IsMedia(child.Name)) { media.Add(new MediaFile(child.Id, child.Name, child.Size, child.ModifiedUtc, rel)); progress?.Invoke(media.Count); }
                else if (child.IsFolder || !IsMedia(child.Name))
                    stack.Push((child.Id, depth == 0 ? "" : rel.Length == 0 ? child.Name : rel + "\\" + child.Name, depth + 1));   // depth 0=device, 1=storage (dropped from the path)
        }
        return media;
    }

    /// <summary>Copies an object's bytes to a stream. <paramref name="progress"/> gets each chunk's size.</summary>
    public void CopyTo(string objectId, Stream dest, Action<int>? progress = null)
    {
        Check(_content.Transfer(out var res), "starting a copy");
        uint optimal = 0;
        int hr = res.GetStream(objectId, Keys.ResourceDefault, 0 /* STGM_READ */, ref optimal, out var stream);
        if (hr < 0) { Marshal.ReleaseComObject(res); Check(hr, "opening the file"); }
        try
        {
            int bufSize = Math.Max((int)optimal, 1 << 20);
            var buf = new byte[bufSize];
            var read = Marshal.AllocCoTaskMem(4);
            try
            {
                while (true)
                {
                    stream.Read(buf, bufSize, read);
                    int got = Marshal.ReadInt32(read);
                    if (got <= 0) break;
                    dest.Write(buf, 0, got);
                    progress?.Invoke(got);
                }
            }
            finally { Marshal.FreeCoTaskMem(read); }
        }
        finally { Marshal.ReleaseComObject(stream); Marshal.ReleaseComObject(res); }
    }

    /// <summary>Receives the batched property results on WPD's worker thread and builds the items.</summary>
    private sealed class BulkCollector : IPortableDevicePropertiesBulkCallback
    {
        public readonly List<Item> Items = new();
        public readonly System.Threading.ManualResetEventSlim Done = new(false);
        public long LastProgress = Environment.TickCount64;   // when the device last answered (BulkDescribe gives up after 10 s of silence)
        public int OnStart(in Guid context) => 0;
        public int OnProgress(in Guid context, IPortableDeviceValuesCollection results)
        {
            // one odd object mustn't end the whole listing (an exception here would stop the device's callbacks, OnEnd included)
            if (results.GetCount(out uint n) == 0 && n > 0) Interlocked.Exchange(ref LastProgress, Environment.TickCount64);   // empty batches aren't progress
            if (n > 0)
                for (uint i = 0; i < n; i++)
                    try { if (results.GetAt(i, out var v) == 0) Items.Add(ItemFromValues(v)); }
                    catch (Exception e) { FileHub.Platform.Log.Warn("WPD item skipped: " + e.Message); }
            return 0;
        }
        public int OnEnd(in Guid context, int status) { Done.Set(); return 0; }
    }

    public void Dispose()
    {
        try { _device.Close(); } catch { }
        try { Marshal.ReleaseComObject(_props); } catch { }
        try { Marshal.ReleaseComObject(_content); } catch { }
        try { Marshal.ReleaseComObject(_device); } catch { }
    }

    // ---- property keys / content-type GUIDs (WPD) ----
    private static class Guids
    {
        public static readonly Guid Folder = new("27E2E392-A111-48E0-AB0C-E17705A05F85");
        public static readonly Guid FunctionalObject = new("99ED0160-17FF-4C44-9D98-1D7A6F941921");
    }
    private static class Keys
    {
        private static readonly Guid V1 = new("EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C");
        private static readonly Guid Client = new("204D9F0C-2292-4080-9F42-5F7C3775E6EE");
        private static readonly Guid Resource = new("E81E79BE-34F0-41BF-B53F-F1A06AE87842");
        public static readonly PropertyKey ObjectId = new(V1, 2);
        public static readonly PropertyKey ParentId = new(V1, 3);
        public static readonly PropertyKey Name = new(V1, 4);
        public static readonly PropertyKey ContentType = new(V1, 7);
        public static readonly PropertyKey Size = new(V1, 11);
        public static readonly PropertyKey OriginalFileName = new(V1, 12);
        public static readonly PropertyKey DateCreated = new(V1, 18);
        public static readonly PropertyKey DateModified = new(V1, 19);
        private static readonly Guid AppleThumb = new("C7C407BA-98FA-46B5-9960-23FEC124CFDE");
        public static readonly PropertyKey ResourceDefault = new(Resource, 0);
        public static readonly PropertyKey ResourceThumbnail = new(Resource, 2);
        public static readonly PropertyKey ResourceAppleThumb = new(AppleThumb, 0);   // an iPhone's reduced-image resource (its "thumbnail")
        public static readonly PropertyKey ClientName = new(Client, 2);
        public static readonly PropertyKey ClientMajor = new(Client, 3);
        public static readonly PropertyKey ClientMinor = new(Client, 4);
        public static readonly PropertyKey ClientRevision = new(Client, 5);
    }
}

[StructLayout(LayoutKind.Sequential)]
internal readonly struct PropertyKey(Guid fmtid, uint pid) { public readonly Guid Fmtid = fmtid; public readonly uint Pid = pid; }

[ComImport, Guid("0AF10CEC-2ECD-4B92-9581-34F6AE0637F3")] internal class PortableDeviceManager { }
[ComImport, Guid("F7C0039A-4762-488A-B4B3-760EF9A1BA9B")] internal class PortableDeviceFTM { }
[ComImport, Guid("0C15D503-D017-47CE-9016-7B3F978721CC")] internal class PortableDeviceValues { }
[ComImport, Guid("DE2D022D-2480-43BE-97F0-D1FA2CF98F4F")] internal class PortableDeviceKeyCollection { }
[ComImport, Guid("08A99E2F-6D6D-4B80-AF5A-BAF2BCBE4CB9")] internal class PortableDevicePropVariantCollection { }

[StructLayout(LayoutKind.Sequential)]
internal struct PropVariant { public ushort Vt; public ushort R1, R2, R3; public IntPtr Pointer; public IntPtr Pad; }

[ComImport, Guid("482B05C0-4056-44ED-9E0F-5E23B009DA93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDevicePropertiesBulk
{
    [PreserveSig] int QueueGetValuesByObjectList(IPortableDevicePropVariantCollection objectIDs, IPortableDeviceKeyCollection keys, IPortableDevicePropertiesBulkCallback callback, out Guid context);
    [PreserveSig] int QueueGetValuesByObjectFormat(in Guid format, [MarshalAs(UnmanagedType.LPWStr)] string parentId, uint depth, IPortableDeviceKeyCollection keys, IPortableDevicePropertiesBulkCallback callback, out Guid context);
    [PreserveSig] int QueueSetValuesByObjectList(IPortableDeviceValuesCollection values, IPortableDevicePropertiesBulkCallback callback, out Guid context);
    [PreserveSig] int Start(in Guid context);
    [PreserveSig] int Cancel(in Guid context);
}

[ComImport, Guid("9DEACB80-11E8-40E3-A9F3-F557986A7845"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDevicePropertiesBulkCallback
{
    [PreserveSig] int OnStart(in Guid context);
    [PreserveSig] int OnProgress(in Guid context, IPortableDeviceValuesCollection results);
    [PreserveSig] int OnEnd(in Guid context, int status);
}

[ComImport, Guid("89B2E422-4F1B-4316-BCEF-A44AFEA83EB3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDevicePropVariantCollection
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int GetAt(uint index, out PropVariant value);
    [PreserveSig] int Add(in PropVariant value);
    [PreserveSig] int GetType(out ushort vt);
    [PreserveSig] int ChangeType(ushort vt);
    [PreserveSig] int Clear();
    [PreserveSig] int RemoveAt(uint index);
}

[ComImport, Guid("6E3F2D79-4E07-48C4-8208-D8C2E5AF4A99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDeviceValuesCollection
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int GetAt(uint index, out IPortableDeviceValues values);
    [PreserveSig] int Add(IPortableDeviceValues values);
    [PreserveSig] int Clear();
    [PreserveSig] int RemoveAt(uint index);
}

[ComImport, Guid("A1567595-4C2F-4574-A6FA-ECEF917B9A40"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDeviceManager
{
    [PreserveSig] int GetDevices([In, Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[]? ids, ref uint count);
    [PreserveSig] int RefreshDeviceList();
    [PreserveSig] int GetDeviceFriendlyName([MarshalAs(UnmanagedType.LPWStr)] string id, [In, Out, MarshalAs(UnmanagedType.LPArray)] char[]? name, ref uint count);
    [PreserveSig] int GetDeviceDescription([MarshalAs(UnmanagedType.LPWStr)] string id, [In, Out, MarshalAs(UnmanagedType.LPArray)] char[]? desc, ref uint count);
    [PreserveSig] int GetDeviceManufacturer([MarshalAs(UnmanagedType.LPWStr)] string id, [In, Out, MarshalAs(UnmanagedType.LPArray)] char[]? mfr, ref uint count);
    // (remaining methods unused)
}

[ComImport, Guid("625E2DF8-6392-4CF0-9AD1-3CFA5F17775C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDevice
{
    [PreserveSig] int Open([MarshalAs(UnmanagedType.LPWStr)] string pnpId, IPortableDeviceValues clientInfo);
    [PreserveSig] int SendCommand(uint flags, IPortableDeviceValues parameters, out IPortableDeviceValues results);
    [PreserveSig] int Content(out IPortableDeviceContent content);
    [PreserveSig] int Capabilities(out IntPtr capabilities);
    [PreserveSig] int Cancel();
    [PreserveSig] int Close();
    // (Advise/Unadvise/GetPnPDeviceID unused)
}

[ComImport, Guid("6A96ED84-7C73-4480-9938-BF5AF477D426"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDeviceContent
{
    [PreserveSig] int EnumObjects(uint flags, [MarshalAs(UnmanagedType.LPWStr)] string parentId, IPortableDeviceValues? filter, out IEnumPortableDeviceObjectIDs en);
    [PreserveSig] int Properties(out IPortableDeviceProperties props);
    [PreserveSig] int Transfer(out IPortableDeviceResources resources);
    // (Delete/Create.../Move/Copy/Cancel unused)
}

[ComImport, Guid("10ECE955-CF41-4728-BFA0-41EEDF1BBF19"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IEnumPortableDeviceObjectIDs
{
    [PreserveSig] int Next(uint count, [In, Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] ids, ref uint fetched);
    [PreserveSig] int Skip(uint count);
    [PreserveSig] int Reset();
    // (Clone/Cancel unused)
}

[ComImport, Guid("7F6D695C-03DF-4439-A809-59266BEEE3A6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDeviceProperties
{
    [PreserveSig] int GetSupportedProperties([MarshalAs(UnmanagedType.LPWStr)] string objectId, out IPortableDeviceKeyCollection keys);
    [PreserveSig] int GetPropertyAttributes([MarshalAs(UnmanagedType.LPWStr)] string objectId, in PropertyKey key, out IPortableDeviceValues attributes);
    [PreserveSig] int GetValues([MarshalAs(UnmanagedType.LPWStr)] string objectId, IPortableDeviceKeyCollection keys, out IPortableDeviceValues values);
    // (SetValues/Delete/Cancel unused)
}

[ComImport, Guid("FD8878AC-D841-4D17-891C-E6829CDB6934"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDeviceResources
{
    [PreserveSig] int GetSupportedResources([MarshalAs(UnmanagedType.LPWStr)] string objectId, out IPortableDeviceKeyCollection keys);
    [PreserveSig] int GetResourceAttributes([MarshalAs(UnmanagedType.LPWStr)] string objectId, in PropertyKey key, out IPortableDeviceValues attributes);
    [PreserveSig] int GetStream([MarshalAs(UnmanagedType.LPWStr)] string objectId, in PropertyKey key, uint stgmAccess, ref uint optimalBufferSize, [MarshalAs(UnmanagedType.Interface)] out ComTypes.IStream stream);
    // (Delete/Cancel/CreateResource unused)
}

[ComImport, Guid("DADA2357-E0AD-492E-98DB-DD61C53BA353"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDeviceKeyCollection
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int GetAt(uint index, out PropertyKey key);
    [PreserveSig] int Add(in PropertyKey key);
    [PreserveSig] int Clear();
    [PreserveSig] int RemoveAt(uint index);
}

[ComImport, Guid("6848F6F2-3155-4F86-B6F5-263EEEAB3143"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPortableDeviceValues
{
    [PreserveSig] int GetCount(ref uint count);
    [PreserveSig] int GetAt(uint index, out PropertyKey key, IntPtr value);
    [PreserveSig] int SetValue(in PropertyKey key, IntPtr value);
    [PreserveSig] int GetValue(in PropertyKey key, out PropVariant value);
    [PreserveSig] int SetStringValue(in PropertyKey key, [MarshalAs(UnmanagedType.LPWStr)] string value);
    [PreserveSig] int GetStringValue(in PropertyKey key, [MarshalAs(UnmanagedType.LPWStr)] out string value);
    [PreserveSig] int SetUnsignedIntegerValue(in PropertyKey key, uint value);
    [PreserveSig] int GetUnsignedIntegerValue(in PropertyKey key, out uint value);
    [PreserveSig] int SetSignedIntegerValue(in PropertyKey key, int value);
    [PreserveSig] int GetSignedIntegerValue(in PropertyKey key, out int value);
    [PreserveSig] int SetUnsignedLargeIntegerValue(in PropertyKey key, ulong value);
    [PreserveSig] int GetUnsignedLargeIntegerValue(in PropertyKey key, out ulong value);
    [PreserveSig] int SetSignedLargeIntegerValue(in PropertyKey key, long value);
    [PreserveSig] int GetSignedLargeIntegerValue(in PropertyKey key, out long value);
    [PreserveSig] int SetFloatValue(in PropertyKey key, float value);
    [PreserveSig] int GetFloatValue(in PropertyKey key, out float value);
    [PreserveSig] int SetErrorValue(in PropertyKey key, int value);
    [PreserveSig] int GetErrorValue(in PropertyKey key, out int value);
    [PreserveSig] int SetKeyValue(in PropertyKey key, in PropertyKey value);
    [PreserveSig] int GetKeyValue(in PropertyKey key, out PropertyKey value);
    [PreserveSig] int SetBoolValue(in PropertyKey key, int value);
    [PreserveSig] int GetBoolValue(in PropertyKey key, out int value);
    [PreserveSig] int SetIUnknownValue(in PropertyKey key, [MarshalAs(UnmanagedType.IUnknown)] object value);
    [PreserveSig] int GetIUnknownValue(in PropertyKey key, [MarshalAs(UnmanagedType.IUnknown)] out object value);
    [PreserveSig] int SetGuidValue(in PropertyKey key, in Guid value);
    [PreserveSig] int GetGuidValue(in PropertyKey key, out Guid value);
    // (buffer/collection/propvariant setters and the rest unused)
}
