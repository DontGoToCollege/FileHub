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
    /// Sends items to the Recycle Bin without asking anything. Done: each item with its $R path. Left: what the bin couldn't
    /// take (off, too small, full, in use, cancelled); it is untouched, never deleted for good.
    /// </summary>
    public static (List<(string From, string BinPath)> Done, List<string> Left) Send(IReadOnlyList<string> paths, FileJob? job = null)
    {
        var (done, left) = SendWhy(paths, job);
        return (done, left.Select(l => l.Path).ToList());
    }

    /// <summary><see cref="Send"/> with why the bin can't take each item left; null: it could, but the item wouldn't go (in use, no
    /// rights, cancelled).</summary>
    internal static (List<(string From, string BinPath)> Done, List<(string Path, string? Why)> Left) SendWhy(IReadOnlyList<string> paths, FileJob? job, bool count = false)
    {
        var done = new List<(string, string)>(); var left = new List<(string, string?)>(); var forWindows = new List<string>();
        var bins = new Dictionary<string, DriveBin>(StringComparer.OrdinalIgnoreCase);
        var guarded = FastDelete.Guard();
        int i = 0, waits = 10;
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
                    if (Rename(p, System.IO.Path.Combine(root, "$Recycle.Bin", Sid), size, ref waits, paths.Count <= 10) is { } to) { done.Add((paths[i], to)); bin.Held += size; }
                    else left.Add((paths[i], null));
                }
                catch (Exception e) when (e is not OperationCanceledException)   // whatever it is, what's done so far must reach the caller
                { Log.Warn($"Not sent to the Recycle Bin: {paths[i]}: {e.Message}"); left.Add((paths[i], null)); }
                finally { if (count) job?.Add(0, 1); }
            }
            if (forWindows.Count > 0)
            {
                job?.Step();
                var (d, l) = ByWindows(forWindows);
                done.AddRange(d); left.AddRange(l);
            }
        }
        catch (OperationCanceledException) { left.AddRange(forWindows.Concat(paths.Skip(i)).Select(p => (p, (string?)null))); }
        if (done.Count > 0) Changed(done.Select(d => d.Item1));
        return (done, left);
    }

    /// <summary>What to do with an item: rename it into the bin, leave it to Windows' engine (neither), or not at all, and why.
    /// Windows' engine deletes what it finds too big for the bin, and may count a little differently: it gets a tenth less room.</summary>
    internal static (bool Fast, string? Why) Judge(DriveBin bin, long size, bool online)
        => !bin.Has ? (false, "its drive has no Recycle Bin")
         : !bin.On ? (false, $"the Recycle Bin of drive {bin.Drive} is turned off")
         : online ? (false, "it's online only, not on this PC")
         : size > bin.Max - (bin.Own ? 0 : bin.Max / 10) ? (false, $"it's bigger than the Recycle Bin of drive {bin.Drive} may hold")
         : size > bin.Max - (bin.Own ? 0 : bin.Max / 10) - bin.Held ? (false, $"the Recycle Bin of drive {bin.Drive} has no room left for it")   // Windows would drop the oldest items for good
         : (bin.Own, null);

    /// <summary>Whether a bin folder is one to rename into: on NTFS, there already, no link, and made by Windows for this user.</summary>
    internal static bool OwnBin(bool ntfs, FileAttributes? top, FileAttributes? folder, string? owner, string me)
        => ntfs && me.Length > 0 && top is { } t && folder is { } f && t.HasFlag(FileAttributes.Directory) && f.HasFlag(FileAttributes.Directory)
           && !t.HasFlag(FileAttributes.ReparsePoint) && !f.HasFlag(FileAttributes.ReparsePoint)
           && (owner == me || owner is "S-1-5-18" or "S-1-5-32-544");   // SYSTEM, Administrators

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
        FileAttributes? At(string p) { try { return File.GetAttributes(p); } catch { return null; } }
        string? owner = null;
        try { owner = new DirectoryInfo(mine).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier))?.Value; } catch { }
        bool own = set != null && OwnBin(drive.DriveFormat == "NTFS", At(top), At(mine), owner, Sid);
        return new DriveBin(none.Drive, true, on, max, own) { Held = Folders(new[] { root }).Sum(Held) };
    }

    private static int? Policy(string name)
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            using (var k = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer"))
                if (k?.GetValue(name) is int v) return v;
        return null;
    }

    /// <summary>What a bin folder holds, by its records. Explorer's Restore leaves the record behind: one without its item doesn't count.</summary>
    internal static long Held(string folder)
    {
        long sum = 0;
        var head = new byte[16];
        var names = Directory.EnumerateFileSystemEntries(folder).Select(p => System.IO.Path.GetFileName(p)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var i in names.Where(n => n.StartsWith("$I", StringComparison.OrdinalIgnoreCase) && names.Contains("$R" + n[2..])))
            try { using var f = File.OpenRead(System.IO.Path.Combine(folder, i)); if (f.ReadAtLeast(head, 16, false) == 16) sum += Math.Max(0, BitConverter.ToInt64(head, 8)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // restored or emptied meanwhile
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
        string ext = System.IO.Path.GetExtension(path);
        return RandomNumberGenerator.GetString("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789", 6) + (ext.Length > 200 ? "" : ext);   // a name takes 255 at most
    }

    /// <summary>One item into the bin: its record first, then the rename, which never writes over anything and never copies.
    /// Returns its $R path, or null when it wouldn't go; then its record is gone again.</summary>
    internal static string? Rename(string path, string bin, long size, ref int waits, bool flush = false)
    {
        for (int tries = 0; tries < 50; tries++)
        {
            string name = BinName(path), info = System.IO.Path.Combine(bin, "$I" + name), data = System.IO.Path.Combine(bin, "$R" + name);
            if (FastDelete.Exists(info) || FastDelete.Exists(data)) continue;
            var record = Record(size, DateTime.UtcNow, path);
            // flushed, it's on the disk before the item moves: after a power cut the bin still knows where that came from. Too slow for
            // very many (4 ms each, far more on a busy disk): those are written as Windows does; the items themselves are safe either way
            using (var f = new FileStream(info, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 0, flush ? FileOptions.WriteThrough : FileOptions.None))
                try { f.Write(record); }
                catch { f.Dispose(); File.Delete(info); throw; }
            int error;
            while (true)
            {
                if (MoveFileExW(FastDelete.Long(path), FastDelete.Long(data), 0)) return data;
                error = Marshal.GetLastWin32Error();
                // in use for a moment (a thumbnail, a virus scan): half a second in all, not for each item
                if (error is not (5 or 32) || waits-- <= 0) break;
                Thread.Sleep(50);
            }
            File.Delete(info);
            if (error is 80 or 183) continue;   // that name was taken meanwhile
            Log.Info($"Recycle Bin: {path} wouldn't go (error {error})");
            return null;
        }
        return null;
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
