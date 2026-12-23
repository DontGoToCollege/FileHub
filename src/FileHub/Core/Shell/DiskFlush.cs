using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FileHub.Core.Shell;

/// <summary>
/// Getting many files onto the disk itself with one wait for the drive. A full flush makes the drive empty its own cache, which
/// takes 5 to 40 ms however small the file is. So on a local NTFS drive each file is only written out of Windows' cache, its name
/// and dates too (NtFlushBuffersFileEx, FLUSH_FLAGS_NO_SYNC), and one full flush at the end empties the drive's cache for all of
/// them. Microsoft promises nothing about other files when one is flushed: every file needs its own Out AFTER its last change
/// (a rename counts), then one Drive. Anywhere else (FAT, network, or when Windows says no) each file gets the full flush.
/// </summary>
internal static class DiskFlush
{
    /// <summary>Writes a file (or folder) out of Windows' cache; <paramref name="full"/>: out of the drive's too. 0 or the Windows error.</summary>
    public static int Out(string path, bool full)
    {
        string p = FastDelete.Long(path);
        uint a = GetFileAttributesW(p);
        if (a == uint.MaxValue) return Marshal.GetLastWin32Error();
        bool folder = (a & 0x10) != 0, readOnly = !folder && (a & 1) != 0;
        // flushing needs a handle for writing, which a read-only file doesn't give: the mark is back before the flush, so it's flushed too
        if (readOnly && !SetFileAttributesW(p, a & ~1u)) return Marshal.GetLastWin32Error();
        SafeFileHandle h;
        int e = 0;
        try
        {
            h = CreateFileW(p, 0x40000000 /* GENERIC_WRITE */, folder ? 7u : 1u, IntPtr.Zero, 3, folder ? 0x02000000u : 0, IntPtr.Zero);
            if (h.IsInvalid) e = Marshal.GetLastWin32Error();
        }
        finally { if (readOnly && !SetFileAttributesW(p, a) && e == 0) e = Marshal.GetLastWin32Error(); }
        using (h) return e != 0 ? e : Out(h, full);
    }

    public static int Out(SafeFileHandle h, bool full)
        => !full && NtFlushBuffersFileEx(h, 2 /* FLUSH_FLAGS_NO_SYNC */, IntPtr.Zero, 0, out _) == 0 ? 0 : FlushFileBuffers(h) ? 0 : Marshal.GetLastWin32Error();

    /// <summary>Whether one flush can end a batch on this file's drive: local NTFS. <paramref name="real"/> is its real path, links followed.</summary>
    public static bool Batches(string real)
    {
        if (real.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) || real.StartsWith(@"\\") && !real.StartsWith(@"\\?\")) return false;
        using var h = CreateFileW(FastDelete.Long(real), 0x80, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        var name = new char[32];
        return !h.IsInvalid && GetVolumeInformationByHandleW(h, null, 0, out _, out _, out _, name, name.Length) && new string(name).TrimEnd('\0') == "NTFS";
    }

    [StructLayout(LayoutKind.Sequential)] private struct IoStatus { public IntPtr Status, Information; }
    [DllImport("ntdll.dll")] private static extern int NtFlushBuffersFileEx(SafeFileHandle h, uint flags, IntPtr parameters, uint size, out IoStatus status);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool FlushFileBuffers(SafeFileHandle h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint GetFileAttributesW(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetFileAttributesW(string path, uint attributes);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool GetVolumeInformationByHandleW(SafeFileHandle h, char[]? label, int labelSize, out uint serial, out uint longest, out uint flags, char[] fileSystem, int size);
}
