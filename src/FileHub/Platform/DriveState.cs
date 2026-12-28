using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FileHub.Platform;

/// <summary>
/// Whether a drive's disk is spun down, asked without waking it (a volume handle with no access, then
/// GetDevicePowerState). FileHub browses a sleeping drive from its index and wakes it only for a real action, so
/// looking around never waits for a disk to spin up.
/// </summary>
public static class DriveState
{
    private static readonly long[] CheckedAt = new long[26];
    private static readonly bool[] Asleep = new bool[26];

    /// <summary>True when <paramref name="path"/> is on a drive whose disk is asleep now (checked at most once a second per drive).</summary>
    /// <summary>--test-asleep X (test mode): drive X counts as asleep, so sleeping-drive views can be tested while it's awake.</summary>
    public static char TestAsleep { get; set; }

    public static bool IsAsleep(string? path)
    {
        if (path is not { Length: >= 2 } || path[1] != ':') return false;
        int d = char.ToUpperInvariant(path[0]) - 'A';
        if (d is < 0 or >= 26) return false;
        if (TestAsleep == (char)('A' + d)) return true;
        long now = Environment.TickCount64;
        if (now - Volatile.Read(ref CheckedAt[d]) < 1000) return Volatile.Read(ref Asleep[d]);
        bool asleep = false;
        using (var h = CreateFileW(@"\\.\" + (char)('A' + d) + ":", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            if (!h.IsInvalid && GetDevicePowerState(h, out bool on)) asleep = !on;
        Volatile.Write(ref Asleep[d], asleep);
        Volatile.Write(ref CheckedAt[d], now);
        return asleep;
    }

    /// <summary>The drive letters among <paramref name="paths"/> that are asleep, like "E:, F:" (empty when none).</summary>
    public static string AsleepDrives(IEnumerable<string> paths)
        => string.Join(", ", paths.Where(IsAsleep).Select(p => char.ToUpperInvariant(p[0]) + ":").Distinct());

    /// <summary>Wakes the drives of <paramref name="paths"/> off the window's thread (one small read each), then runs <paramref name="then"/>
    /// back on it. Runs it at once when none is asleep. Returns the drives it had to wake ("" when none).</summary>
    public static string WhenAwake(IReadOnlyCollection<string> paths, System.Windows.Threading.Dispatcher ui, Action then)
    {
        string sleeping = AsleepDrives(paths);
        if (sleeping.Length == 0) { then(); return ""; }
        var roots = paths.Where(IsAsleep).Select(p => p[..2] + "\\").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Task.Run(() =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Parallel.ForEach(roots, r => Wake(r[0]));   // together: the wait is the slowest disk's, not the sum
            foreach (var r in roots) Volatile.Write(ref CheckedAt[char.ToUpperInvariant(r[0]) - 'A'], 0);   // ask again next time
            Log.Info($"Woke {sleeping} in {sw.ElapsedMilliseconds} ms");
            ui.BeginInvoke(then);
        });
        return sleeping;
    }

    /// <summary>Spins a drive up: reads its first sector past Windows' cache (a folder listing comes from memory and never
    /// reaches a sleeping disk: 0.3.173 looped on that). Without the rights to open the volume, lists the root as before.</summary>
    private static unsafe void Wake(char letter)
    {
        try
        {
            using var h = CreateFileW(@"\\.\" + letter + ":", 0x80000000 /* GENERIC_READ */, 3, IntPtr.Zero, 3, 0x20000000 /* FILE_FLAG_NO_BUFFERING */, IntPtr.Zero);
            if (!h.IsInvalid)
            {
                void* buf = NativeMemory.AlignedAlloc(4096, 4096);   // unbuffered reads need a sector-aligned buffer
                try { RandomAccess.Read(h, new Span<byte>(buf, 4096), 0); return; }
                finally { NativeMemory.AlignedFree(buf); }
            }
        }
        catch (Exception e) { Log.Warn($"Waking {letter}: {e.Message}"); }
        try { string r = letter + ":\\"; Directory.Exists(r); _ = Directory.EnumerateFileSystemEntries(r).FirstOrDefault(); } catch { }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetDevicePowerState(SafeFileHandle h, out bool on);
}
