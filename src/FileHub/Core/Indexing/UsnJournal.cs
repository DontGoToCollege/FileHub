using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using FileHub.Platform;

namespace FileHub.Core.Indexing;

/// <summary>
/// Catches the index up on what changed while FileHub wasn't running, from each NTFS drive's change journal, instead of
/// waiting for the next full rebuild. Each snapshot save records where every journal was (usn.json); the next start
/// reads the journal from there and replays each changed path through the same code as live changes. Opening a volume
/// needs admin rights; anything that doesn't line up (a new journal, records already overwritten) falls back to the rebuild.
/// </summary>
public static class UsnJournal
{
    public sealed record Mark(ulong JournalId, long NextUsn);

    private static string MarksFile => Path.Combine(Paths.DataDir, "usn.json");
    private const int MaxPaths = 300_000;   // more than this since the last save: a rebuild is quicker

    /// <summary>The journal position of each NTFS root now (roots that can't be read are left out).</summary>
    public static Dictionary<string, Mark> Read(IEnumerable<string> roots)
    {
        var marks = new Dictionary<string, Mark>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            try
            {
                if (!IsNtfs(root)) continue;
                using var vol = OpenVolume(root);
                var j = Query(vol);
                marks[root] = new Mark(j.UsnJournalID, j.NextUsn);
            }
            catch (Exception e) { Log.Info($"Change journal of {root} not readable: {e.Message}"); }
        }
        return marks;
    }

    public static void Save(Dictionary<string, Mark> marks)
    {
        try { File.WriteAllText(MarksFile + ".tmp", JsonSerializer.Serialize(marks)); File.Move(MarksFile + ".tmp", MarksFile, true); }
        catch (Exception e) { Log.Warn("usn.json not saved: " + e.Message); }
    }

    public static Dictionary<string, Mark> Load()
    {
        try { if (File.Exists(MarksFile)) return new(JsonSerializer.Deserialize<Dictionary<string, Mark>>(File.ReadAllText(MarksFile)) ?? new(), StringComparer.OrdinalIgnoreCase); }
        catch (Exception e) { Log.Warn("usn.json unreadable: " + e.Message); }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The paths created, deleted, renamed or written on <paramref name="root"/> since <paramref name="since"/>, oldest
    /// first, each once; null when the journal can't account for that whole time.
    /// </summary>
    public static (List<string> Paths, List<(string From, string To)> Moves)? ChangedSince(string root, Mark since, CancellationToken ct)
    {
        using var vol = OpenVolume(root);
        var j = Query(vol);
        if (j.UsnJournalID != since.JournalId) { Log.Info($"Change journal of {root} was recreated: rebuilding instead"); return null; }
        if (since.NextUsn < j.LowestValidUsn) { Log.Info($"Change journal of {root} no longer reaches back to the last save: rebuilding instead"); return null; }

        var seen = new HashSet<(ulong, string)>();
        var order = new List<(ulong Parent, string Name)>();
        var renamedFrom = new Dictionary<ulong, (ulong Parent, string Name)>();   // file id → its name before a rename
        var renames = new List<((ulong Parent, string Name) From, (ulong Parent, string Name) To)>();
        var input = new READ_USN_JOURNAL_DATA_V0
        {
            StartUsn = since.NextUsn, UsnJournalID = j.UsnJournalID,
            ReasonMask = 0x00000001 | 0x00000002 | 0x00000004 | 0x00000100 | 0x00000200 | 0x00001000 | 0x00002000 | 0x00008000,   // data, create, delete, rename, attributes/times
        };
        var buf = new byte[1 << 16];
        while (input.StartUsn < j.NextUsn)
        {
            ct.ThrowIfCancellationRequested();
            if (!DeviceIoControl(vol, FSCTL_READ_USN_JOURNAL, ref input, Marshal.SizeOf<READ_USN_JOURNAL_DATA_V0>(), buf, buf.Length, out int got, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (got <= 8) break;
            long next = BitConverter.ToInt64(buf, 0);
            for (int off = 8; off < got;)
            {
                int len = BitConverter.ToInt32(buf, off);
                if (len <= 0) break;
                if (BitConverter.ToUInt16(buf, off + 4) == 2)   // USN_RECORD_V2
                {
                    ulong parent = BitConverter.ToUInt64(buf, off + 16);
                    int nameLen = BitConverter.ToUInt16(buf, off + 56), nameOff = BitConverter.ToUInt16(buf, off + 58);
                    string name = System.Text.Encoding.Unicode.GetString(buf, off + nameOff, nameLen);
                    if (seen.Add((parent, name))) order.Add((parent, name));
                    ulong frn = BitConverter.ToUInt64(buf, off + 8);
                    uint reason = BitConverter.ToUInt32(buf, off + 40);
                    if ((reason & 0x1000) != 0) renamedFrom.TryAdd(frn, (parent, name));   // RENAME_OLD_NAME: the first old name counts
                    else if ((reason & 0x2000) != 0 && renamedFrom.Remove(frn, out var was)) renames.Add((was, (parent, name)));
                    if (order.Count > MaxPaths) { Log.Info($"Over {MaxPaths:N0} changes on {root} since the last save: rebuilding instead"); return null; }
                }
                off += len;
            }
            if (next <= input.StartUsn) break;
            input.StartUsn = next;
        }

        // a folder's current path from its file id; gone folders resolve to null (their own records cover them)
        var folders = new Dictionary<ulong, string?>();
        string? FolderPath(ulong frn)
        {
            if (folders.TryGetValue(frn, out var p)) return p;
            var desc = new FILE_ID_DESCRIPTOR { dwSize = Marshal.SizeOf<FILE_ID_DESCRIPTOR>(), Type = 0, FileId = (long)frn };
            using var h = OpenFileById(vol, ref desc, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FILE_FLAG_BACKUP_SEMANTICS);
            if (!h.IsInvalid)
            {
                var sb = new System.Text.StringBuilder(1024);
                uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
                if (n > 0 && n < sb.Capacity) p = sb.ToString().StartsWith(@"\\?\") ? sb.ToString()[4..] : sb.ToString();
            }
            return folders[frn] = p;
        }
        var paths = new List<string>(order.Count);
        foreach (var (parent, name) in order)
            if (FolderPath(parent) is { } dir) paths.Add(Path.Combine(dir, name));
        var moves = new List<(string, string)>();
        foreach (var (from, to) in renames)
            if (FolderPath(from.Parent) is { } a && FolderPath(to.Parent) is { } b) moves.Add((Path.Combine(a, from.Name), Path.Combine(b, to.Name)));
        return (paths, moves);
    }

    private static bool IsNtfs(string root)
    {
        try { var d = new DriveInfo(root); return d.IsReady && d.DriveFormat == "NTFS" && root.Length <= 3; } catch { return false; }
    }

    private static SafeFileHandle OpenVolume(string root)
    {
        var h = CreateFileW(@"\\.\" + root.TrimEnd('\\'), 0x80000000 /* GENERIC_READ */, FileShare.ReadWrite, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
        if (h.IsInvalid) { int e = Marshal.GetLastWin32Error(); h.Dispose(); throw e == 5 ? new UnauthorizedAccessException("reading a drive's change journal needs admin rights") : new Win32Exception(e); }
        return h;
    }

    private static USN_JOURNAL_DATA_V0 Query(SafeFileHandle vol)
    {
        if (!DeviceIoControl(vol, FSCTL_QUERY_USN_JOURNAL, IntPtr.Zero, 0, out USN_JOURNAL_DATA_V0 j, Marshal.SizeOf<USN_JOURNAL_DATA_V0>(), out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return j;
    }

    private const uint FSCTL_QUERY_USN_JOURNAL = 0x000900F4, FSCTL_READ_USN_JOURNAL = 0x000900BB, FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct USN_JOURNAL_DATA_V0 { public ulong UsnJournalID; public long FirstUsn, NextUsn, LowestValidUsn, MaxUsn; public ulong MaximumSize, AllocationDelta; }

    [StructLayout(LayoutKind.Sequential)]
    private struct READ_USN_JOURNAL_DATA_V0 { public long StartUsn; public uint ReasonMask, ReturnOnlyOnClose; public ulong Timeout, BytesToWaitFor, UsnJournalID; }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_ID_DESCRIPTOR { public int dwSize; public int Type; public long FileId; public long Padding; }   // union with the 16-byte extended id

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, int inSize, out USN_JOURNAL_DATA_V0 outBuf, int outSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref READ_USN_JOURNAL_DATA_V0 inBuf, int inSize, byte[] outBuf, int outSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle OpenFileById(SafeFileHandle volume, ref FILE_ID_DESCRIPTOR id, uint access, FileShare share, IntPtr security, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, System.Text.StringBuilder path, uint len, uint flags);
}
