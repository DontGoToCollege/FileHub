using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace FileHub.Core.Shell;

/// <summary>What Windows says about a file or folder right now.</summary>
internal readonly record struct Found(FileAttributes Attributes, long Size, DateTime Written, DateTime Created)
{
    public bool IsDir => (Attributes & FileAttributes.Directory) != 0;
    /// <summary>Still the same contents, as far as size and date tell.</summary>
    public bool Same(Found o) => IsDir == o.IsDir && Size == o.Size && Written == o.Written;
}

/// <summary>FastCopy's Windows calls: long paths, CopyFile2, renames that never replace, flushing, and reading back past the cache.</summary>
public sealed partial class FastCopy
{
    /// <summary>A normal full path on a drive or share; anything else (phones, "::" places, relative or odd ones) is Windows' engine's.</summary>
    internal static bool IsPlain(string p) => Regex.IsMatch(p, @"^([A-Za-z]:\\[^\\]|\\\\[^\\?.][^\\]*\\[^\\]+\\[^\\])[^/:*?""<>|]*$") && !Regex.IsMatch(p[2..], @"\\\.{0,2}(\\|$)");

    /// <summary>The \\?\ form: no length limit, and names taken as they are.</summary>
    internal static string Long(string p) => p.EndsWith(':') ? Long(p + "\\") /* "E:" alone is no folder there */ : p.StartsWith(@"\\?\") ? p : p.StartsWith(@"\\") ? @"\\?\UNC\" + p[2..] : @"\\?\" + p;

    internal static bool Inside(string path, string folder) => (path.TrimEnd('\\') + "\\").StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Null when nothing is there; any other trouble (no access, drive gone) throws, so it's never taken for "not there".</summary>
    internal static Found? Stat(string path)
    {
        if (GetFileAttributesExW(Long(path), 0, out var d))
            return new((FileAttributes)d.Attributes, (d.Attributes & 0x10) != 0 ? 0 : (long)d.SizeHigh << 32 | d.SizeLow, Time(d.Written), Time(d.Created));
        int e = Marshal.GetLastWin32Error();
        return e is 2 or 3 ? null : throw new IOException(Say(e), unchecked((int)0x80070000) | e);
    }

    /// <summary>FAT may have no date at all (0), or one Windows itself can't show.</summary>
    private static DateTime Time(long t) { try { return DateTime.FromFileTimeUtc(t); } catch (ArgumentOutOfRangeException) { return DateTime.FromFileTimeUtc(0); } }

    internal static List<(string Name, Found Is)> List(string dir)
        => new DirectoryInfo(Long(dir) + "\\").EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false, MatchType = MatchType.Win32 })
            .Select(i => (i.Name, new Found(i.Attributes, i is FileInfo f ? f.Length : 0, i.LastWriteTimeUtc, i.CreationTimeUtc))).ToList();

    internal static int Rename(string from, string to) => MoveFileExW(Long(from), Long(to), 0) ? 0 : Marshal.GetLastWin32Error();   // 0: never replaces, never copies to another drive
    private static int MakeFolder(string path) => CreateDirectoryW(Long(path), IntPtr.Zero) ? 0 : Marshal.GetLastWin32Error();

    private static bool RemoveFolder(string path)
    {
        if (RemoveDirectoryW(Long(path))) return true;
        if (Marshal.GetLastWin32Error() != Denied || SafeStat(path) is not { } f || (f.Attributes & FileAttributes.ReadOnly) == 0) return false;
        SetFileAttributesW(Long(path), (uint)(f.Attributes & ~FileAttributes.ReadOnly));
        if (RemoveDirectoryW(Long(path))) return true;
        SetFileAttributesW(Long(path), (uint)f.Attributes);
        return false;
    }

    /// <summary>Virus scanners open a file the moment it's written: a refusal on this run's own files gets a few more tries.</summary>
    internal static int Patiently(Func<int> call)
    {
        int e = call();
        for (int wait = 25; e is Denied or InUse && wait <= 400; wait *= 2) { Thread.Sleep(wait); e = call(); }
        return e;
    }

    internal static long? FreeSpaceAt(string dir)
    {
        for (string? at = dir; at != null; at = Path.GetDirectoryName(at))
            if (GetDiskFreeSpaceExW(Long(at).TrimEnd('\\') + "\\", out long free, out _, out _)) return free;
        return null;
    }

    private static (string? Real, uint Serial, bool Batches) RealPlace(string path)
    {
        using var h = CreateFileW(Long(path), 0x80, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        if (h.IsInvalid) return default;
        var buf = new char[32768];
        int n = GetFinalPathNameByHandleW(h, buf, buf.Length, 0);
        string? real = n > 0 && n < buf.Length ? new string(buf, 0, n) : null;
        return (real, GetFileInformationByHandle(h, out var i) ? i.Volume : 0, real != null && DiskFlush.Batches(real));
    }

    /// <summary>One file under two names (a hard link, or the same place reached through a link or another drive letter).</summary>
    private static bool SameFile(string a, string b)
    {
        static (uint, uint, uint)? Id(string p)
        {
            using var h = CreateFileW(Long(p), 0x80, 7, IntPtr.Zero, 3, 0x02200000 /* folders too, a link itself */, IntPtr.Zero);
            return !h.IsInvalid && GetFileInformationByHandle(h, out var i) && (i.IndexHigh | i.IndexLow) != 0 ? (i.Volume, i.IndexHigh, i.IndexLow) : null;
        }
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        if (Id(a) is { } x && Id(b) is { } y) return x == y;
        // a drive that numbers no files (some network boxes): everything alike counts as the same one, so it's never replaced by itself
        return Stat(a) is { } s && Stat(b) is { } t && s.IsDir == t.IsDir && s.Size == t.Size && s.Written == t.Written && s.Created == t.Created;
    }

    // ------------------------------------------------------------------ CopyFile2

    /// <summary>Copies one file, never over another; feeds the job its bytes and stops or waits with it. 0 or the Windows error.</summary>
    private int CopyFile(string from, string to, Action<long> count)
    {
        long sent = 0;
        ProgressRoutine routine = (message, _) =>
        {
            try
            {
                if (Marshal.ReadInt32(message) == 2 /* chunk finished */) { long total = Marshal.ReadInt64(message, 72 /* uliTotalBytesTransferred */); count(total - sent); sent = total; }
                _job.Step();
                return 0;
            }
            catch { return 1; }   // cancel: nothing may be thrown through Windows' own code. CopyFile2 takes the half copy away
        };
        var p = new CopyParameters { Size = Marshal.SizeOf<CopyParameters>(), Flags = 1 /* COPY_FILE_FAIL_IF_EXISTS */, Progress = Marshal.GetFunctionPointerForDelegate(routine) };
        int hr = CopyFile2(Long(from), Long(to), ref p);
        GC.KeepAlive(routine);
        return hr >= 0 ? 0 : (hr & 0x1FFF0000) == 0x00070000 ? hr & 0xFFFF : hr;
    }

    // ------------------------------------------------------------------ proving a copy

    /// <summary>Writes a new copy out to the drive, so it's read back from there; <paramref name="full"/>: out of the drive's cache too.
    /// Without it nothing is durable yet: Settle does that for all files before any original goes. <paramref name="dates"/>: a moved file keeps its creation date too.</summary>
    private static void Harden(string path, Found was, bool dates, bool full)
    {
        var a = Stat(path)?.Attributes ?? throw new IOException("The copy disappeared again.");
        bool readOnly = (a & FileAttributes.ReadOnly) != 0;   // can't be opened for writing, which flushing needs
        if (readOnly && !SetFileAttributesW(Long(path), (uint)(a & ~FileAttributes.ReadOnly))) throw new Win32Exception();
        try
        {
            int e = Patiently(() =>
            {
                using var h = CreateFileW(Long(path), 0x40000000 /* GENERIC_WRITE */, 1, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (h.IsInvalid) return Marshal.GetLastWin32Error();
                if (dates) { long c = was.Created.ToFileTimeUtc(), m = was.Written.ToFileTimeUtc(); if (!SetFileTime(h, ref c, IntPtr.Zero, ref m)) return Marshal.GetLastWin32Error(); }
                return DiskFlush.Out(h, full);
            });
            if (e != 0) throw new Win32Exception(e);
        }
        finally { if (readOnly) SetFileAttributesW(Long(path), (uint)a); }
    }

    /// <summary>Null when every byte of the copy on the disk is the original's, extra streams included, else what's wrong.</summary>
    private string? Compare(string from, Found was, string copy, Buffers b, Action<long> count)
    {
        try
        {
            using var src = Open(from, FileOptions.SequentialScan);   // shared for reading only: nobody can change it while it's compared
            if (RandomAccess.GetLength(src) != was.Size || File.GetLastWriteTimeUtc(src) != was.Written) return "It changed while it was being copied.";
            using (var dst = Open(copy, (FileOptions)0x20000000 /* FILE_FLAG_NO_BUFFERING: from the disk, not the cache */))
                if (!SameBytes(src, dst, b, count)) return "The copy didn't match the original, so it wasn't used.";
            var there = Streams(copy).ToDictionary(s => s.Name, s => s.Size, StringComparer.OrdinalIgnoreCase);
            foreach (var (name, size) in Streams(from))
            {
                if (!there.TryGetValue(name, out long got))
                {
                    if (name.StartsWith(":Zone.Identifier:", StringComparison.OrdinalIgnoreCase)) continue;   // only the "came from the internet" mark
                    return "The target drive can't hold the extra data that belongs to it (" + name.Split(':')[1] + ").";
                }
                using var s1 = Open(from + name, FileOptions.None);
                using var s2 = Open(copy + name, (FileOptions)0x20000000);
                if (got != size || !SameBytes(s1, s2, b, null)) return "The copy didn't match the original, so it wasn't used.";
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "It couldn't be checked: " + ex.Message; }
    }

    private static SafeFileHandle Open(string path, FileOptions options)
    {
        for (int wait = 25; ; wait *= 2)
            try { return File.OpenHandle(Long(path), FileMode.Open, FileAccess.Read, FileShare.Read, options); }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) == InUse && wait <= 400) { Thread.Sleep(wait); }
    }

    private bool SameBytes(SafeFileHandle a, SafeFileHandle b, Buffers buf, Action<long>? count)
    {
        long length = RandomAccess.GetLength(a);
        if (RandomAccess.GetLength(b) != length) return false;
        for (long at = 0; at < length;)
        {
            _job.Step();
            int n = RandomAccess.Read(b, buf.Two, at);
            if (n == 0 || at + n < length && n % 4096 != 0 || at + n > length) return false;
            for (int got = 0; got < n;)
            {
                int k = RandomAccess.Read(a, buf.One[got..n], at + got);
                if (k == 0) return false;
                got += k;
            }
            if (!buf.One[..n].SequenceEqual(buf.Two[..n])) return false;
            at += n;
            count?.Invoke(n);
        }
        return true;
    }

    /// <summary>A file's or folder's extra data streams (":name:$DATA"), without its contents. None on drives that have no streams.</summary>
    internal static List<(string Name, long Size)> Streams(string path)
    {
        var list = new List<(string, long)>();
        IntPtr h = FindFirstStreamW(Long(path), 0, out var d, 0);
        if (h == new IntPtr(-1)) return Marshal.GetLastWin32Error() is 38 or 50 or 87 or 1 ? list : throw new IOException("Its data streams couldn't be read.");
        try { do if (d.Name != "::$DATA") list.Add((d.Name, d.Size)); while (FindNextStreamW(h, out d)); }
        finally { FindClose(h); }
        return list;
    }

    /// <summary>Deletes a file for good, but only while nobody else has it open and it still is what <paramref name="was"/> says; null when it went.</summary>
    private static string? DeleteFile(string path, Found was)
    {
        bool readOnly = (was.Attributes & FileAttributes.ReadOnly) != 0;
        if (readOnly) SetFileAttributesW(Long(path), (uint)(was.Attributes & ~FileAttributes.ReadOnly));
        bool changed = false;
        int e = Patiently(() =>
        {
            using var h = CreateFileW(Long(path), 0x00010080 /* DELETE, read attributes */, 0, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
            if (h.IsInvalid) return Marshal.GetLastWin32Error();
            if (!GetFileInformationByHandle(h, out var i)) return Marshal.GetLastWin32Error();
            if (changed = ((long)i.SizeHigh << 32 | i.SizeLow) != was.Size || Time(i.Written) != was.Written) return 0;
            int yes = 1;
            return SetFileInformationByHandle(h, 4 /* FileDispositionInfo */, ref yes, 4) ? 0 : Marshal.GetLastWin32Error();
        });
        if (e == 0 && !changed) return null;
        if (readOnly) SetFileAttributesW(Long(path), (uint)was.Attributes);
        return changed ? "it changed after it was copied." : Say(e);
    }

    /// <summary>Two 1 MB buffers on a page boundary, which reading past the cache needs.</summary>
    private sealed unsafe class Buffers : IDisposable
    {
        private const int Size = 1 << 20;
        private readonly byte* _at = (byte*)NativeMemory.AlignedAlloc(Size * 2, 4096);
        public Span<byte> One => new(_at, Size);
        public Span<byte> Two => new(_at + Size, Size);
        public void Dispose() => NativeMemory.AlignedFree(_at);
    }

    [StructLayout(LayoutKind.Sequential)] private struct CopyParameters { public int Size, Flags; public IntPtr Cancel, Progress, Context; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)] private struct FileData { public uint Attributes; public long Created, Read, Written; public uint SizeHigh, SizeLow; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)] private struct HandleInfo { public uint Attributes; public long Created, Read, Written; public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct StreamData { public long Size; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)] public string Name; }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ProgressRoutine(IntPtr message, IntPtr context);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int CopyFile2(string from, string to, ref CopyParameters p);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool GetFileAttributesExW(string path, int level, out FileData data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetFileAttributesW(string path, uint attributes);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool MoveFileExW(string from, string to, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CreateDirectoryW(string path, IntPtr security);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool RemoveDirectoryW(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool GetDiskFreeSpaceExW(string dir, out long free, out long total, out long allFree);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetFileTime(SafeFileHandle h, ref long created, IntPtr read, ref long written);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetFileInformationByHandle(SafeFileHandle h, out HandleInfo info);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetFileInformationByHandle(SafeFileHandle h, int kind, ref int value, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern int GetFinalPathNameByHandleW(SafeFileHandle h, char[] path, int length, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr FindFirstStreamW(string path, int level, out StreamData data, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool FindNextStreamW(IntPtr find, out StreamData data);
    [DllImport("kernel32.dll")] private static extern bool FindClose(IntPtr find);
}
