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
    public static bool IsAsleep(string? path)
    {
        if (path is not { Length: >= 2 } || path[1] != ':') return false;
        int d = char.ToUpperInvariant(path[0]) - 'A';
        if (d is < 0 or >= 26) return false;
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
            foreach (var r in roots) { try { Directory.Exists(r); _ = Directory.EnumerateFileSystemEntries(r).FirstOrDefault(); } catch { } }
            foreach (var r in roots) Volatile.Write(ref CheckedAt[char.ToUpperInvariant(r[0]) - 'A'], 0);   // ask again next time
            Log.Info($"Woke {sleeping} in {sw.ElapsedMilliseconds} ms");
            ui.BeginInvoke(then);
        });
        return sleeping;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetDevicePowerState(SafeFileHandle h, out bool on);
}
