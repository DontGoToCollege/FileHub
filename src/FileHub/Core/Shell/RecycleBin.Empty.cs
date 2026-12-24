using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using FileHub.Core.Settings;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>
/// Emptying the Recycle Bin, asked first. This user's own bin folder on a local NTFS drive is emptied by FileHub: only the $R and
/// $I entries seen when it was asked, each item's data before its record. Every other bin (network, removable, FAT, odd owner,
/// the setting off) is left to Windows' engine; a bin folder that is a link is left alone.
/// </summary>
public static partial class RecycleBin
{
    /// <summary>One bin folder as it was when looked at: the items (data, and record when it has one), records left without an item, and the items' bytes.</summary>
    internal sealed record BinContents(string Folder, List<(string Data, string? Record)> Items, List<string> Lone, long Bytes);

    private sealed record Survey(List<BinContents> Own, List<(string Root, long Items, long Bytes)> Others, List<string> Linked);

    private static bool _emptying;

    public static void Empty(IntPtr hwnd)
    {
        if (!AppSettings.Current.Explorer.FastFileWork) { Native.SHEmptyRecycleBinW(hwnd, null, 0); return; }
        if (_emptying) return;   // its question is open, or it's at work
        _emptying = true;
        try { EmptyHere(hwnd); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error("Empty Recycle Bin", ex);
            FastFileWork.Report("Empty Recycle Bin", new() { "Something went wrong: " + ex.Message, "What wasn't deleted is still in the Recycle Bin." });
        }
        finally { _emptying = false; }
    }

    private static void EmptyHere(IntPtr hwnd)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var drives = DriveInfo.GetDrives();
        var found = FileJob.Run("Reading the Recycle Bin", drives.Select(d => d.Name), job => Look(drives, job));
        long read = clock.ElapsedMilliseconds;
        long count = found.Own.Sum(b => (long)b.Items.Count(i => i.Record != null)) + found.Others.Sum(o => o.Items);
        long bytes = found.Own.Sum(b => b.Bytes) + found.Others.Sum(o => o.Bytes);
        var linked = found.Linked.Select(r => $"The Recycle Bin on {r} is a link to somewhere else, so it was left alone.").ToList();
        if (count == 0)
        {
            if (linked.Count == 0) Native.SHEmptyRecycleBinW(hwnd, null, 0);   // nothing seen: Windows' own call, which asks if it finds something
            else FastFileWork.Report("Empty Recycle Bin", linked);
            return;
        }
        if (!FileOperations.Ask(hwnd, "Empty Recycle Bin",
                $"Permanently delete {(count == 1 ? "1 item" : $"{count:N0} items")} ({Search.SizeRange.Format(bytes)}) from the Recycle Bin?\n\nThis can't be undone.", "Empty Recycle Bin")) return;

        var stuck = new List<string>();
        clock.Restart();
        try
        {
            FileJob.Run("Emptying the Recycle Bin", found.Own.Select(b => b.Folder).Concat(found.Others.Select(o => o.Root)), job =>
            {
                job.TotalItems = found.Own.Sum(b => b.Items.Count);
                var left = Purge(hwnd, found.Own, job, silent: true);
                if (!job.Token.IsCancellationRequested)
                    stuck = left.Select(d => ForDataPath(d)?.OriginalPath ?? d).ToList();
                foreach (var other in found.Others)
                {
                    job.Step();
                    job.Current = other.Root;
                    Native.SHEmptyRecycleBinW(hwnd, other.Root, App.TestMode ? 7u : 1u);   // no question: it was just asked (test mode: no windows or sound either)
                }
                return true;
            });
        }
        finally { Changed(found.Own.Select(b => b.Folder + "\\x")); }
        Log.Info($"Recycle Bin emptied: {count} items, read in {read} ms, deleted in {clock.ElapsedMilliseconds} ms, {stuck.Count} left");
        if(stuck.Count > 0) stuck.Insert(0, "Not deleted (in use or protected), so still in the Recycle Bin:");
        if (stuck.Count > 0 || linked.Count > 0) FastFileWork.Report("Empty Recycle Bin", stuck.Concat(linked).ToList());
    }

    private static bool IsLink(FileAttributes? a) => a is { } x && x.HasFlag(FileAttributes.ReparsePoint);

    private static Survey Look(IEnumerable<DriveInfo> drives, FileJob job)
    {
        var found = new Survey(new(), new(), new());
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var volume = new StringBuilder(64);
        foreach (var drive in drives)
        {
            job.Step();
            string root = drive.Name;
            job.Current = root;
            try
            {
                if (!drive.IsReady || drive.DriveType == DriveType.CDRom) continue;
                if (drive.DriveType == DriveType.Fixed)
                {
                    // a folder posing as a drive has no volume; one drive under two letters is emptied once
                    if (!GetVolumeNameForVolumeMountPointW(root, volume, volume.Capacity) || !seen.Add(volume.ToString())) continue;
                    string top = root + "$Recycle.Bin", mine = System.IO.Path.Combine(top, Sid);
                    FileAttributes? t = Attributes(top), f = Attributes(mine);
                    if (IsLink(t) || IsLink(f)) { found.Linked.Add(root); continue; }
                    if (OwnBin(drive.DriveFormat == "NTFS", t, f, Owner(mine), Sid))
                        try { found.Own.Add(Contents(mine)); continue; }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Recycle Bin of {root}: {ex.Message}"); }   // Windows' engine, below
                }
                var info = new QueryInfo { Size = Marshal.SizeOf<QueryInfo>() };
                if (SHQueryRecycleBinW(root, ref info) == 0 && info.Items > 0) found.Others.Add((root, info.Items, info.Bytes));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Recycle Bin of {root} not read: {ex.Message}"); }
        }
        return found;
    }

    private static string RecordOf(string folder, string data) => System.IO.Path.Combine(folder, "$I" + data[2..]);

    internal static BinContents Contents(string folder)
    {
        var names = Directory.EnumerateFileSystemEntries(folder, "*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false })
            .Select(p => System.IO.Path.GetFileName(p)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var items = names.Where(n => n.StartsWith("$R", StringComparison.OrdinalIgnoreCase))
            .Select(n => (System.IO.Path.Combine(folder, n), names.Contains("$I" + n[2..]) ? RecordOf(folder, n) : null)).ToList();
        // a record without an item is what Explorer's Restore leaves; a fresh one may be a delete on its way in
        var old = DateTime.UtcNow.AddMinutes(-1);
        var lone = names.Where(n => n.StartsWith("$I", StringComparison.OrdinalIgnoreCase) && !names.Contains("$R" + n[2..]))
            .Select(n => System.IO.Path.Combine(folder, n)).Where(p => File.GetLastWriteTimeUtc(p) < old).ToList();
        return new(folder, items, lone, Held(folder));
    }

    /// <summary>
    /// Deletes what was looked at, and nothing else. An item's record goes only once its data is all gone, so a cut-off run leaves
    /// nothing hidden. Links go as links and are never entered. Returns the data that wouldn't go; cancelling stops it early.
    /// </summary>
    internal static List<string> Purge(IntPtr hwnd, IReadOnlyList<BinContents> bins, FileJob? job, bool silent, Action<string>? stage = null)
    {
        var left = new List<string>();
        static void Drop(string record)
        {
            try { File.Delete(record); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"Recycle Bin record: {e.Message}"); }
        }
        try
        {
            foreach (var bin in bins)
            {
                // looked at again, as the question may have been open for a while: nothing is reached through a link
                if (IsLink(Attributes(bin.Folder)) || IsLink(Attributes(System.IO.Path.GetDirectoryName(bin.Folder)!))) continue;
                foreach (var some in bin.Items.Chunk(200))
                {
                    job?.Step();
                    stage?.Invoke("batch");
                    FastDelete.Run(hwnd, some.Select(i => i.Data).ToList(), job, silent, count: false);
                    stage?.Invoke("data gone");
                    foreach (var (data, record) in some)
                        if (FastDelete.Exists(data)) left.Add(data);
                        else if (record != null) { Drop(record); stage?.Invoke("record"); }
                    job?.Add(0, some.Length);
                }
                foreach (var record in bin.Lone)
                    if (!FastDelete.Exists(System.IO.Path.Combine(bin.Folder, "$R" + System.IO.Path.GetFileName(record)[2..]))) Drop(record);
            }
        }
        catch (OperationCanceledException) { }
        return left;
    }

    /// <summary>--test --filedelete purge: the above on a pretend bin folder in the temp folder, to be killed or cancelled at a stage.</summary>
    internal static int TestPurge(string[] args)
    {
        var p = args.Length > 2 ? args[2].Split(':') : new[] { "" };
        string how = args.Length > 1 ? args[1] : "", at = p[0];
        int nth = p.Length > 1 ? int.Parse(p[1]) : 1;
        AppSettings.Load();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var left = FileJob.Run("Emptying", new[] { args[0] }, job =>
        {
            void End() { if (how == "stop") System.Diagnostics.Process.GetCurrentProcess().Kill(); else job.Cancel(); }
            using var timer = at == "ms" ? new Timer(_ => End(), null, nth, Timeout.Infinite) : null;
            return Purge(IntPtr.Zero, new[] { Contents(args[0]) }, job, silent: true, s => { if (s == at && --nth == 0) End(); });
        });
        File.WriteAllLines(System.IO.Path.Combine(Paths.DataDir, "filedelete.txt"), left.Select(l => "left\t" + l).Prepend($"purge: {clock.Elapsed.TotalMilliseconds:0} ms"));
        return left.Count > 0 ? 1 : 0;
    }

    [StructLayout(LayoutKind.Sequential)] private struct QueryInfo { public int Size; public long Bytes, Items; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBinW(string root, ref QueryInfo info);
}
