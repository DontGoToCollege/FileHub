using System.IO;
using System.Security.Principal;
using System.Text;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>One recycled file or folder: its data ($R…), its record ($I…) and where it came from.</summary>
public sealed record BinItem(string DataPath, string InfoPath, string OriginalPath, DateTime DeletedUtc, long Size);

/// <summary>
/// The Recycle Bin read straight from disk: each drive keeps the user's recycled items in \$Recycle.Bin\&lt;SID&gt;, as a
/// "$R…" file or folder (the data) plus a "$I…" record (original path, size, deletion time). Restoring moves the data back
/// and drops the record, which is what Explorer's Restore does; no shell COM, so it's fast and exact about which item.
/// </summary>
public static partial class RecycleBin
{
    /// <summary>FileHub's own place for it (address bar, command line, the Recycle Bin button).</summary>
    public const string Path = "::RecycleBin";
    private static readonly string Sid = WindowsIdentity.GetCurrent().User?.Value ?? "";

    /// <summary>shell:RecycleBinFolder and the Recycle Bin's CLSID, as scripts written for Explorer pass them.</summary>
    public static bool IsBinName(string s)
    {
        s = s.Trim().TrimEnd('\\');
        return s.Equals(Path, StringComparison.OrdinalIgnoreCase) || s.Equals("shell:RecycleBinFolder", StringComparison.OrdinalIgnoreCase)
               || s.EndsWith("::{645FF040-5081-101B-9F08-00AA002F954E}", StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> Folders(IEnumerable<string>? roots = null)
    {
        foreach (var root in roots ?? DriveInfo.GetDrives().Where(d => { try { return d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable; } catch { return false; } }).Select(d => d.RootDirectory.FullName))
        {
            string bin = System.IO.Path.Combine(root, "$Recycle.Bin"), f = System.IO.Path.Combine(bin, Sid);
            if (Directory.Exists(f)) yield return f;
            else if (Directory.Exists(bin)) yield return bin;   // exFAT and FAT: no folder per user, the items are right in it
        }
    }

    /// <summary>Everything in the bin, or only what's on these drives.</summary>
    public static List<BinItem> Items(IEnumerable<string>? roots = null)
    {
        var list = new List<BinItem>();
        foreach (var folder in Folders(roots))
        {
            try { foreach (var i in Directory.EnumerateFiles(folder, "$I*")) if (Parse(i) is { } b) list.Add(b); }
            catch (Exception ex) { Log.Warn("Recycle Bin read failed for " + folder + ": " + ex.Message); }
        }
        return list;
    }

    /// <summary>The item whose data is this $R path, or null.</summary>
    public static BinItem? ForDataPath(string dataPath)
    {
        string name = System.IO.Path.GetFileName(dataPath);
        if (!name.StartsWith("$R", StringComparison.OrdinalIgnoreCase)) return null;
        return Parse(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(dataPath) ?? "", "$I" + name[2..]));
    }

    internal static BinItem? Parse(string infoPath)
    {
        try
        {
            var b = File.ReadAllBytes(infoPath);
            if (b.Length < 28) return null;
            long version = BitConverter.ToInt64(b, 0), size = BitConverter.ToInt64(b, 8);
            var deleted = DateTime.FromFileTimeUtc(BitConverter.ToInt64(b, 16));
            string original;
            if (version >= 2)   // Windows 10 and later: length (characters, with the null) then the path
            {
                int chars = BitConverter.ToInt32(b, 24);
                original = Encoding.Unicode.GetString(b, 28, Math.Min(chars * 2, b.Length - 28)).TrimEnd('\0');
            }
            else original = Encoding.Unicode.GetString(b, 24, Math.Min(520, b.Length - 24)).Split('\0')[0];   // Vista/7: 260 fixed
            string name = System.IO.Path.GetFileName(infoPath);
            string data = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(infoPath) ?? "", "$R" + name[2..]);
            if (!File.Exists(data) && !Directory.Exists(data)) return null;
            return new BinItem(data, infoPath, original, deleted, size);
        }
        catch { return null; }
    }

    /// <summary>Moves items back where they came from (a free name like "x (2)" if that spot is taken now); returns how many.</summary>
    /// <param name="exact">gets the paths of those that are exactly where they were</param>
    public static int Restore(IEnumerable<BinItem> items, HashSet<string>? exact = null)
    {
        var back = new List<string>();
        foreach (var it in items)
        {
            try
            {
                string target = it.OriginalPath;
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                string stem = System.IO.Path.GetFileNameWithoutExtension(target), ext = System.IO.Path.GetExtension(target), dir = System.IO.Path.GetDirectoryName(target)!;
                bool isDir = Directory.Exists(it.DataPath);
                if (isDir) { stem = System.IO.Path.GetFileName(target); ext = ""; }
                for (int k = 2; File.Exists(target) || Directory.Exists(target); k++) target = System.IO.Path.Combine(dir, $"{stem} ({k}){ext}");
                if (isDir) Directory.Move(it.DataPath, target); else File.Move(it.DataPath, target);
                try { File.Delete(it.InfoPath); } catch { }
                back.Add(target);
                if (target == it.OriginalPath) exact?.Add(target);
            }
            catch (Exception ex) { Log.Warn("Restore failed for " + it.OriginalPath + ": " + ex.Message); }
        }
        if (back.Count > 0) Changed(back);
        return back.Count;
    }

    /// <summary>Puts back what a delete recycled: for each path, the newest item from it deleted at or after <paramref name="sinceUtc"/>.</summary>
    public static int RestoreDeleted(IReadOnlyList<string> paths, DateTime sinceUtc, HashSet<string>? exact = null)
    {
        var roots = paths.Select(p => System.IO.Path.GetPathRoot(p) ?? "").Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);
        var since = sinceUtc.AddSeconds(-2);   // $I times are the shell's clock, a moment apart from ours
        var byPath = Items(roots).Where(i => i.DeletedUtc >= since).GroupBy(i => i.OriginalPath, StringComparer.OrdinalIgnoreCase)
                                 .ToDictionary(g => g.Key, g => g.OrderByDescending(i => i.DeletedUtc).First(), StringComparer.OrdinalIgnoreCase);
        return Restore(paths.Select(p => byPath.GetValueOrDefault(p.TrimEnd('\\'))).OfType<BinItem>(), exact);
    }

    /// <summary>Deletes items for good, after asking; their records go with them.</summary>
    public static bool DeleteForever(IntPtr hwnd, IReadOnlyList<BinItem> items)
    {
        if (items.Count == 0) return false;
        if (FileHub.Core.Settings.AppSettings.Current.Explorer.FastFileWork)
        {
            if (!FileOperations.AskForever(hwnd, items.Select(i => i.OriginalPath).ToList())) return false;
            var data = items.Select(i => i.DataPath).ToList();
            FileJob.Run("Deleting", data, job => FastDelete.Run(hwnd, data, job, App.TestMode));
            var gone = items.Where(i => !FastDelete.Exists(i.DataPath)).ToList();
            foreach (var i in gone) try { File.Delete(i.InfoPath); } catch { }
            if (gone.Count > 0) Changed(gone.Select(i => i.InfoPath));
            return gone.Count > 0;
        }
        var op = new Native.SHFILEOPSTRUCT { hwnd = hwnd, wFunc = Native.FO_DELETE, pFrom = string.Join("\0", items.Select(i => i.DataPath)) + "\0\0" };
        if (FileOperations.Run(ref op) != 0 || op.fAnyOperationsAborted) return false;
        foreach (var i in items) if (!File.Exists(i.DataPath) && !Directory.Exists(i.DataPath)) try { File.Delete(i.InfoPath); } catch { }
        return true;
    }

    /// <summary>Empties the bin on every drive (Windows asks first).</summary>
    public static void Empty(IntPtr hwnd) => Native.SHEmptyRecycleBinW(hwnd, null, 0);
}
