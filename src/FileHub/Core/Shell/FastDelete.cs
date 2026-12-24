using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>
/// Deleting for good (Shift+Delete, and items in the Recycle Bin): files several at once, then the folders deepest first.
/// Links and junctions go as links and are never entered. What Windows won't let go of is handed to its own engine at the
/// end, which says why or asks for administrator rights. Asks nothing itself: the caller has.
/// </summary>
public static class FastDelete
{
    /// <summary>True when everything is gone. Cancelled: false, and what was left stays.</summary>
    /// <param name="count">false: the caller counts the job's items itself (emptying the Recycle Bin)</param>
    public static bool Run(IntPtr hwnd, IReadOnlyList<string> paths, FileJob? job, bool silent, bool count = true)
    {
        if (paths.Any(Guard())) { Log.Warn("Fast delete refused: a drive, one of Windows' own folders or not a disk path"); return false; }
        List<string> files = new(), links = new(), dirs = new();
        var token = job?.Token ?? CancellationToken.None;
        try
        {
            foreach (var p in paths)
            {
                job?.Step();
                string root = Long(p);
                List<string> f = new(), l = new(), d = new();
                try
                {
                    var a = File.GetAttributes(root);
                    if (!a.HasFlag(FileAttributes.Directory)) f.Add(root);
                    else if (a.HasFlag(FileAttributes.ReparsePoint)) l.Add(root);
                    else
                    {
                        d.Add(root);
                        foreach (var (path, attr, _) in Tree(root, job))
                            (!attr.HasFlag(FileAttributes.Directory) ? f : attr.HasFlag(FileAttributes.ReparsePoint) ? l : d).Add(path);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }   // can't be listed: Windows' engine gets it whole, below
                files.AddRange(f); links.AddRange(l); dirs.AddRange(d);
            }
            if (job != null && count) job.TotalItems = files.Count + links.Count + dirs.Count;
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = FileJob.FilesAtOnce(paths), CancellationToken = token }, f =>
            {
                job?.Step();
                if (job != null) job.Current = f;
                Remove(f, dir: false);
                if (count) job?.Add(0, 1);
            });
            // a folder is listed before what's in it, so backwards is deepest first; one that isn't empty won't go
            foreach (var d in links.Concat(Enumerable.Reverse(dirs))) { job?.Step(); Remove(d, dir: true); if (count) job?.Add(0, 1); }
        }
        catch (OperationCanceledException) { return false; }

        var left = paths.Where(Exists).ToList();
        // SHFileOperation reads "x." as "x", which can be another file: such a name stays rather than risk that
        if (left.Where(Plain).ToList() is { Count: > 0 } forWindows)
        {
            Log.Info($"Deleting for good: {forWindows.Count} left to Windows' engine");
            var op = new Native.SHFILEOPSTRUCT
            {
                hwnd = hwnd, wFunc = Native.FO_DELETE, pFrom = string.Join("\0", forWindows) + "\0\0",
                fFlags = (ushort)(Native.FOF_NOCONFIRMATION | (silent ? Native.FOF_SILENT | Native.FOF_NOERRORUI : 0)),
            };
            int r = Native.SHFileOperationW(ref op);
            left = left.Where(Exists).ToList();
            if (left.Count > 0) Log.Warn($"Not deleted ({r}): {left.Count} items, the first {left[0]}");
        }
        return left.Count == 0;
    }

    /// <summary>Everything under a folder, each folder before what's in it. Links are listed but not entered. Throws where it can't look.</summary>
    internal static IEnumerable<(string Path, FileAttributes Attributes, long Length)> Tree(string dir, FileJob? job = null)
    {
        int n = 0;
        foreach (var e in new FileSystemEnumerable<(string, FileAttributes, long)>(dir,
            (ref FileSystemEntry e) => (e.ToFullPath(), e.Attributes, e.IsDirectory ? 0 : e.Length),
            new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false })
            { ShouldRecursePredicate = (ref FileSystemEntry e) => !e.Attributes.HasFlag(FileAttributes.ReparsePoint) })
        {
            if ((++n & 255) == 0) job?.Step();
            yield return e;
        }
    }

    private static bool Remove(string path, bool dir)
    {
        bool Go() => dir ? RemoveDirectoryW(path) : DeleteFileW(path);
        if (Go()) return true;
        if (Marshal.GetLastWin32Error() != 5) return false;
        try
        {
            var a = File.GetAttributes(path);
            if (!a.HasFlag(FileAttributes.ReadOnly)) return false;
            File.SetAttributes(path, a & ~FileAttributes.ReadOnly);
            if (Go()) return true;
            File.SetAttributes(path, a);   // it stays, so it stays as it was
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return false;
    }

    // ------------------------------------------------------------------ paths

    /// <summary>The path as Windows' file calls take it at any length and to the letter ("x." isn't "x").</summary>
    internal static string Long(string p) => p.EndsWith(':') ? Long(p + "\\") : p.StartsWith(@"\\?\") ? p : p.StartsWith(@"\\") ? @"\\?\UNC\" + p[2..] : @"\\?\" + p;

    /// <summary>Without a \\?\ in front, a slash at the end, or detours.</summary>
    internal static string Normal(string p)
    {
        if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) p = @"\\" + p[8..];
        else if (p.StartsWith(@"\\?\")) p = p[4..];
        if (p.Contains('/') || p.Split('\\').Any(x => x is "." or "..")) p = Path.GetFullPath(p);
        return p.Length > 3 ? p.TrimEnd('\\') : p;
    }

    internal static bool Exists(string p) => Path.Exists(Long(p));

    /// <summary>A name Windows' shell takes as it is, not one it shortens to another file's.</summary>
    internal static bool Plain(string p) { try { return Path.GetFullPath(p) == p; } catch { return false; } }

    /// <summary>Each path once, without the ones inside another of them.</summary>
    internal static List<string> Outermost(IEnumerable<string> paths)
    {
        var all = paths.Select(Normal).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var set = all.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return all.Where(p =>
        {
            for (int i = p.LastIndexOf('\\'); i > 0; i = p.LastIndexOf('\\', i - 1)) if (set.Contains(p[..i])) return false;
            return true;
        }).ToList();
    }

    /// <summary>Tells which paths are for Windows' own engine and its own warnings: a drive, one of Windows' folders, or no disk path at all.</summary>
    internal static Func<string, bool> Guard()
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var keep = new[]
        {
            Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonProgramFiles,
            Environment.SpecialFolder.CommonProgramFilesX86, Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.CommonDocuments,
            Environment.SpecialFolder.Favorites, Environment.SpecialFolder.SendTo, Environment.SpecialFolder.Startup, Environment.SpecialFolder.CommonStartup,
        }.Select(Environment.GetFolderPath).Concat(KnownFolders.UserFolders().Select(f => f.Path)).Append(KnownFolders.Profile).Append(KnownFolders.StartMenu).Append(KnownFolders.CommonStartMenu)
         .OfType<string>().Where(f => f.Length > 0).ToList();
        return p => IsGuarded(p, windows, keep);
    }

    /// <summary>True for a drive or share itself, the Windows folder and all in it, and each of <paramref name="keep"/> and what holds it.</summary>
    internal static bool IsGuarded(string path, string windows, IEnumerable<string> keep)
    {
        if (!Path.IsPathFullyQualified(path)) return true;
        string p = Normal(path).TrimEnd('\\') + "\\";
        if (p.Length <= (Path.GetPathRoot(p)?.TrimEnd('\\').Length ?? int.MaxValue) + 1) return true;
        if (p.StartsWith(windows.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        return keep.Append(windows).Any(k => (k.TrimEnd('\\') + "\\").StartsWith(p, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>--filedelete: what happened to each path goes to filedelete.txt in the data folder. Exit code 0: all gone.</summary>
    internal static int Test(string how, string[] paths)
    {
        string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\') + "\\";
        bool Ours(string p) => Path.GetFullPath(p).StartsWith(temp, StringComparison.OrdinalIgnoreCase) && p.Length > temp.Length;
        // purge: "Empty Recycle Bin"'s deleting on a pretend bin folder, never a real one
        if (how == "purge") return Ours(paths[0]) ? RecycleBin.TestPurge(paths) : 2;
        if (how is not ("bin" or "permanent") || !paths.All(Ours)) return 2;
        paths = paths.SelectMany(p => p.EndsWith("\\*") ? Directory.GetFileSystemEntries(p[..^2]) : new[] { p }).ToArray();   // "folder\*": all that's right in it
        FileHub.Core.Settings.AppSettings.Load();
        var lines = new List<string>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (how == "permanent") lines.Add("all gone: " + FileJob.Run("Deleting", paths, job => Run(IntPtr.Zero, paths, job, silent: true)));
        else
        {
            var (done, left) = FileJob.Run("Deleting", paths, job => RecycleBin.Send(paths, job));
            lines.AddRange(done.Select(d => $"binned\t{d.From}\t{d.BinPath}"));
            lines.AddRange(left.Select(l => $"left\t{l.Path}\t{l.Why ?? "it wouldn't go"}"));
        }
        lines.Insert(0, $"{how}: {clock.Elapsed.TotalMilliseconds:0} ms");
        lines.AddRange(paths.Where(Exists).Select(p => "still there\t" + p));
        File.WriteAllLines(Path.Combine(Paths.DataDir, "filedelete.txt"), lines);
        return paths.Any(Exists) ? 1 : 0;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool DeleteFileW(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool RemoveDirectoryW(string path);
}
