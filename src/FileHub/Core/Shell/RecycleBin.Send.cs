using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using FileHub.Core.Settings;
using FileHub.Platform;
using Microsoft.Win32;

namespace FileHub.Core.Shell;

/// <summary>
/// Sending items to the Recycle Bin: a $I record, then one rename into the drive's bin folder, however big the item is.
/// Where that isn't certain to be what Windows would do, Windows' own engine does it, and nothing here ever deletes for good.
/// </summary>
public static partial class RecycleBin
{
    /// <summary>A drive's bin: whether it has one, whether it's on, how much it may hold and holds, and whether its folder is
    /// surely the one Windows made for this user (then items can be renamed right into it).</summary>
    internal sealed record DriveBin(string Drive, bool Has, bool On, long Max, bool Own) { public long Held; }

    /// <summary>
    /// Sends items to the Recycle Bin without asking anything. Done: each item with its $R path. Left: what didn't go; it is
    /// untouched, never deleted for good. Why says why the bin can't take it (off, too small, full); null: it could, but the item
    /// wouldn't go (in use, no rights, cancelled), and that is never a reason to delete it for good.
    /// </summary>
    internal static (List<(string From, string BinPath)> Done, List<(string Path, string? Why)> Left) Send(IReadOnlyList<string> paths, FileJob? job = null, bool count = false)
    {
        var done = new List<(string, string)>(); var left = new List<(string, string?)>(); var forWindows = new List<string>();
        var bins = new Dictionary<string, DriveBin>(StringComparer.OrdinalIgnoreCase);
        var ready = new List<(string Path, string Plain, string Bin, long Size)>();   // judged fit for the plain rename
        var guarded = FastDelete.Guard();
        int i = 0, waits = 10;
        void Judged() { if (count) job?.Add(0, 1); }
        try
        {
            for (; i < paths.Count; i++)
            {
                job?.Step();
                if (job != null) job.Current = paths[i];
                try
                {
                    string p = FastDelete.Normal(paths[i]), root = System.IO.Path.GetPathRoot(p) ?? "";
                    if (!bins.TryGetValue(root, out var bin)) { bin = ReadBin(root); bins[root] = bin = bin with { Own = bin.Own && AppSettings.Current.Explorer.FastFileWork }; }
                    string? why = guarded(p) ? "it's a drive or one of Windows' own folders"
                        : (p + "\\").StartsWith(root + @"$Recycle.Bin\", StringComparison.OrdinalIgnoreCase) ? "it's in the Recycle Bin already" : null;
                    if (why != null) { left.Add((paths[i], why)); continue; }
                    if (!bin.Has) { left.Add((paths[i], Judge(bin, 0, false).Why)); continue; }   // before its size: a share can be slow to walk
                    var (size, room, online) = Measure(p, job);
                    (bool fast, why) = Judge(bin, room, online);
                    if (why != null) { left.Add((paths[i], why)); continue; }
                    if (!fast) { forWindows.Add(paths[i]); bin.Held += room; continue; }
                    ready.Add((paths[i], p, System.IO.Path.Combine(root, "$Recycle.Bin", Sid), size)); bin.Held += size;
                }
                catch (Exception e) when (e is not OperationCanceledException)   // whatever it is, what's done so far must reach the caller
                { Log.Warn($"Not sent to the Recycle Bin: {paths[i]}: {e.Message}"); left.Add((paths[i], null)); }
                finally { Judged(); }
            }
            foreach (var some in ready.GroupBy(r => r.Bin).SelectMany(g => g.Chunk(1000)))
            {
                job?.Step();
                Into(some[0].Bin, some.Select(r => (r.Plain, r.Size)).ToList(), ref waits, (k, to) => { if (to != null) done.Add((some[k].Path, to)); else left.Add((some[k].Path, null)); }, job);
            }
            if (forWindows.Count > 0)
            {
                job?.Step();
                var (d, l) = ByWindows(forWindows);
                done.AddRange(d); left.AddRange(l);
            }
        }
        catch (OperationCanceledException)
        {
            var told = done.Select(d => d.Item1).Concat(left.Select(l => l.Item1)).ToHashSet(StringComparer.Ordinal);
            left.AddRange(paths.Where(p => !told.Contains(p)).Select(p => (p, (string?)null)));
        }
        if (done.Count > 0) Changed(done.Select(d => d.Item1));
        return (done, left);
    }

    internal const string OnlineOnly = "it's online only, not on this PC";

    /// <summary>What to do with an item: rename it into the bin, leave it to Windows' engine (neither), or not at all, and why.
    /// Windows' engine deletes what it finds too big for the bin, and may count a little differently: it gets a tenth less room.</summary>
    internal static (bool Fast, string? Why) Judge(DriveBin bin, long size, bool online)
        => !bin.Has ? (false, "its drive has no Recycle Bin")
         : !bin.On ? (false, $"the Recycle Bin of drive {bin.Drive} is turned off")
         : online ? (false, OnlineOnly)
         : size > bin.Max - (bin.Own ? 0 : bin.Max / 10) ? (false, $"it's bigger than the Recycle Bin of drive {bin.Drive} may hold")
         : size > bin.Max - (bin.Own ? 0 : bin.Max / 10) - bin.Held ? (false, $"the Recycle Bin of drive {bin.Drive} has no room left for it")   // Windows would drop the oldest items for good
         : (bin.Own, null);

    /// <summary>Whether a bin folder is one to rename into: on NTFS, there already, no link, and made by Windows for this user.</summary>
    internal static bool OwnBin(bool ntfs, FileAttributes? top, FileAttributes? folder, string? owner, string me)
        => ntfs && me.Length > 0 && top is { } t && folder is { } f && t.HasFlag(FileAttributes.Directory) && f.HasFlag(FileAttributes.Directory)
           && !t.HasFlag(FileAttributes.ReparsePoint) && !f.HasFlag(FileAttributes.ReparsePoint)
           && (owner == me || owner is "S-1-5-18" or "S-1-5-32-544");   // SYSTEM, Administrators

    private static FileAttributes? Attributes(string p) { try { return File.GetAttributes(p); } catch { return null; } }
    private static string? Owner(string folder) { try { return new DirectoryInfo(folder).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier))?.Value; } catch { return null; } }

    /// <summary>The bin's size where none was ever set: a tenth of the first 40 GB and a twentieth of the rest, as Windows does.</summary>
    internal static long DefaultMax(long drive) => Math.Min(drive, 40L << 30) / 10 + Math.Max(0, drive - (40L << 30)) / 20;

    private static DriveBin ReadBin(string root)
    {
        var none = new DriveBin(root.TrimEnd('\\'), false, false, 0, false);
        if (root.Length != 3 || root[1] != ':') return none;
        var drive = new DriveInfo(root);
        var volume = new StringBuilder(64);
        // sticks and network drives have none, nor has a folder posing as a drive (subst: no volume of its own)
        if (drive.DriveType != DriveType.Fixed || !GetVolumeNameForVolumeMountPointW(root, volume, volume.Capacity)) return none;
        using var set = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + volume.ToString()[10..].TrimEnd('\\'));
        long max = set?.GetValue("MaxCapacity") is int mb ? (long)(uint)mb << 20 : DefaultMax(drive.TotalSize);
        if (Policy("RecycleBinSize") is { } percent) max = Math.Min(max, drive.TotalSize / 100 * Math.Clamp(percent, 0, 100));
        bool on = Policy("NoRecycleFiles") is null or 0 && set?.GetValue("NukeOnDelete") is null or 0;
        string top = root + "$Recycle.Bin", mine = System.IO.Path.Combine(top, Sid);
        bool own = set != null && OwnBin(drive.DriveFormat == "NTFS", Attributes(top), Attributes(mine), Owner(mine), Sid);
        return new DriveBin(none.Drive, true, on, max, own) { Held = Folders(new[] { root }).Sum(Held) };
    }

    private static int? Policy(string name)
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            using (var k = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer"))
                if (k?.GetValue(name) is int v) return v;
        return null;
    }

    /// <summary>Records read before: they never change, and a full bin has thousands to open.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> Sizes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What a bin folder holds, by its records. Explorer's Restore leaves the record behind: one without its item doesn't count.</summary>
    internal static long Held(string folder)
    {
        long sum = 0;
        var head = new byte[16];
        var names = Directory.EnumerateFileSystemEntries(folder).Select(p => System.IO.Path.GetFileName(p)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var i in names.Where(n => n.StartsWith("$I", StringComparison.OrdinalIgnoreCase) && names.Contains("$R" + n[2..])))
        {
            string record = System.IO.Path.Combine(folder, i);
            if (Sizes.TryGetValue(record, out long known)) { sum += known; continue; }
            try { using var f = File.OpenRead(record); if (f.ReadAtLeast(head, 16, false) == 16) sum += Sizes[record] = Math.Max(0, BitConverter.ToInt64(head, 8)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // restored or emptied meanwhile
        }
        foreach (var old in Sizes.Keys) if (System.IO.Path.GetDirectoryName(old) == folder && !names.Contains(System.IO.Path.GetFileName(old))) Sizes.TryRemove(old, out _);
        return sum;
    }

    /// <summary>An item's bytes, the room to count for it (whole clusters), and whether any of it is only online: moving that would download it.</summary>
    internal static (long Size, long Room, bool Online) Measure(string path, FileJob? job = null)
    {
        const FileAttributes offline = (FileAttributes)(0x1000 | 0x40000 | 0x400000);   // OFFLINE, RECALL_ON_OPEN, RECALL_ON_DATA_ACCESS
        long size = 0, room = 0; bool online = false;
        void Add(string p, FileAttributes a, long length)
        {
            size += length; room += (length + 4095) & ~4095L;
            online |= (a & offline) != 0;
            // a folder that is a link counts for nothing; one with another mark (a cloud folder, a mounted drive) isn't looked into, so it isn't known
            if (a.HasFlag(FileAttributes.Directory) && a.HasFlag(FileAttributes.ReparsePoint)) online |= new DirectoryInfo(p).LinkTarget == null;
        }
        string root = FastDelete.Long(path);
        var top = File.GetAttributes(root);
        Add(root, top, top.HasFlag(FileAttributes.Directory) ? 0 : new FileInfo(root).Length);
        if (top.HasFlag(FileAttributes.Directory) && !top.HasFlag(FileAttributes.ReparsePoint))
            foreach (var (p, a, length) in FastDelete.Tree(root, job)) Add(p, a, length);
        return (size, room, online);
    }

    /// <summary>The $I record: version 2, size, deletion time, the path's length with its null, the path (UTF-16).</summary>
    internal static byte[] Record(long size, DateTime deletedUtc, string path)
    {
        var name = Encoding.Unicode.GetBytes(path + "\0");
        return [.. BitConverter.GetBytes(2L), .. BitConverter.GetBytes(size), .. BitConverter.GetBytes(deletedUtc.ToFileTimeUtc()), .. BitConverter.GetBytes(name.Length / 2), .. name];
    }

    /// <summary>What comes after $R and $I: six of A-Z and 0-9, and the item's extension (a folder's too, as Windows does).</summary>
    internal static string BinName(string path)
    {
        string ext = System.IO.Path.GetExtension(path).TrimEnd(' ', '.');   // Windows drops those at the end of a name: the record would get another one
        return RandomNumberGenerator.GetString("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789", 6) + (ext.Length > 200 ? "" : ext);   // a name takes 255 at most
    }

    /// <summary>
    /// Items into one bin folder. All their records are written first and put on the disk together (<see cref="DiskFlush"/>), so
    /// after a power cut the bin still knows where each item came from; then come the renames, which never write over anything and
    /// never copy. <paramref name="tell"/> gets each item's $R path, or null when it wouldn't go; then its record is gone again.
    /// </summary>
    internal static void Into(string bin, IReadOnlyList<(string Path, long Size)> items, ref int waits, Action<int, string?> tell, FileJob? job = null)
    {
        var records = new string?[items.Count];
        try
        {
            for (int i = 0; i < items.Count; i++)
            {
                job?.Step();
                try { records[i] = WriteRecord(bin, items[i].Path, items[i].Size); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"Not sent to the Recycle Bin: {items[i].Path}: {e.Message}"); }
            }
            // all written, then all put out together: the first one's flush carries most of the others' (1,000: 2,500 ms one by one)
            var unwritten = new int[items.Count];
            Parallel.For(0, items.Count, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i => { if (records[i] is { } r) unwritten[i] = DiskFlush.Out(r, full: false); });
            for (int i = 0; i < items.Count; i++)
                if (unwritten[i] != 0) { Log.Warn($"Not sent to the Recycle Bin: {items[i].Path}: its record couldn't be written out (error {unwritten[i]})"); File.Delete(records[i]!); records[i] = null; }
            int bad = records.LastOrDefault(r => r != null) is { } last ? DiskFlush.Out(last, full: true) : 0;
            if (bad != 0) { Log.Warn($"Recycle Bin records not written out (error {bad}): nothing sent"); for (int i = 0; i < items.Count; i++) tell(i, null); return; }
            for (int i = 0; i < items.Count; i++)
            {
                job?.Step();
                if (job != null) job.Current = items[i].Path;
                string? data = null;
                if (records[i] is { } info)
                {
                    data = System.IO.Path.Combine(bin, "$R" + System.IO.Path.GetFileName(info)[2..]);
                    int error = MoveIn(items[i].Path, data, ref waits);
                    if (error == 0) records[i] = null;   // it belongs to the item now
                    else { Log.Info($"Recycle Bin: {items[i].Path} wouldn't go (error {error})"); data = null; }
                }
                tell(i, data);
            }
        }
        finally { foreach (var info in records) if (info != null) try { File.Delete(info); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    /// <summary>Writes an item's record under a free name (still in Windows' cache); its path.</summary>
    private static string WriteRecord(string bin, string path, long size)
    {
        while (true)
        {
            string name = BinName(path), info = System.IO.Path.Combine(bin, "$I" + name);
            if (FastDelete.Exists(info) || FastDelete.Exists(System.IO.Path.Combine(bin, "$R" + name))) continue;
            using var f = new FileStream(info, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 0);
            try { f.Write(Record(size, DateTime.UtcNow, path)); return info; }
            catch { f.Dispose(); File.Delete(info); throw; }
        }
    }

    private static int MoveIn(string path, string data, ref int waits)
    {
        while (true)
        {
            if (MoveFileExW(FastDelete.Long(path), FastDelete.Long(data), 0)) return 0;
            int error = Marshal.GetLastWin32Error();
            // in use for a moment (a thumbnail, a virus scan): half a second in all, not for each item
            if (error is not (5 or 32) || waits-- <= 0) return error;
            Thread.Sleep(50);
        }
    }

    /// <summary>Tells Windows what changed: open folder windows, and the bin's icon.</summary>
    internal static void Changed(IEnumerable<string> items)
    {
        foreach (var dir in items.Select(p => System.IO.Path.GetDirectoryName(FastDelete.Normal(p))).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
            SHChangeNotify(0x1000 /* SHCNE_UPDATEDIR */, 5 /* SHCNF_PATHW */, dir, IntPtr.Zero);
        try { SHUpdateRecycleBinIcon(); } catch (EntryPointNotFoundException) { }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool MoveFileExW(string from, string to, int flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool GetVolumeNameForVolumeMountPointW(string root, StringBuilder name, int size);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern void SHChangeNotify(int what, int flags, string path, IntPtr none);
    [DllImport("shell32.dll")] private static extern void SHUpdateRecycleBinIcon();
}
