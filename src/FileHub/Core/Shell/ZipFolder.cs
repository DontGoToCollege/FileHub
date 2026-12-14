using System.IO;
using System.IO.Compression;

namespace FileHub.Core.Shell;

/// <summary>
/// Browsing inside .zip files like folders: a path such as C:\a\photos.zip\2024\x.jpg names an entry in photos.zip.
/// Listing reads the zip's directory only; opening, copying or dragging an entry extracts it to a temporary folder first.
/// shortcut: .zip only (System.IO.Compression); 7z/rar would need 7-Zip's library.
/// </summary>
public static class ZipFolder
{
    /// <summary>For a path that doesn't exist on disk: the .zip file it is inside and the entry path within it ("" = the zip's top).</summary>
    public static bool TrySplit(string path, out string zip, out string inner)
    {
        zip = inner = "";
        for (string? p = path.TrimEnd('\\'); p != null && p.Length > 3; p = Path.GetDirectoryName(p))
            if (p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && File.Exists(p))
            {
                zip = p;
                inner = path.TrimEnd('\\')[p.Length..].Trim('\\').Replace('\\', '/');
                return true;
            }
        return false;
    }

    /// <summary>True for a path inside a zip (never for a real file or folder).</summary>
    public static bool IsInside(string path) => !path.StartsWith("::") && !Directory.Exists(path) && !File.Exists(path) && TrySplit(path, out _, out _);

    public readonly record struct Item(string Name, string FullPath, bool IsDirectory, long Size, DateTime ModifiedUtc);

    /// <summary>The folders and files directly inside <paramref name="inner"/>; folders that exist only as part of entry names count too.</summary>
    public static List<Item> List(string zip, string inner)
    {
        string prefix = inner.Length > 0 ? inner.TrimEnd('/') + "/" : "";
        var dirs = new Dictionary<string, (long Size, DateTime Modified)>(StringComparer.OrdinalIgnoreCase);
        var files = new List<Item>();
        bool any = prefix.Length == 0;
        using var archive = ZipFile.OpenRead(zip);
        foreach (var e in archive.Entries)
        {
            string name = e.FullName.Replace('\\', '/');
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            any = true;
            string rest = name[prefix.Length..];
            if (rest.Length == 0) continue;
            int slash = rest.IndexOf('/');
            DateTime when = e.LastWriteTime.UtcDateTime;
            if (slash >= 0)
            {
                string d = rest[..slash];
                dirs.TryGetValue(d, out var t);
                dirs[d] = (t.Size + e.Length, when > t.Modified ? when : t.Modified);
            }
            else files.Add(new Item(rest, Path.Combine(zip, (prefix + rest).Replace('/', '\\')), false, e.Length, when));
        }
        if (!any) throw new DirectoryNotFoundException($"{inner.Replace('/', '\\')} isn't in {Path.GetFileName(zip)}");
        return dirs.Select(d => new Item(d.Key, Path.Combine(zip, (prefix + d.Key).Replace('/', '\\')), true, d.Value.Size, d.Value.Modified)).Concat(files).ToList();
    }

    private static bool _cleaned;

    /// <summary>Once a run: removes extraction folders over a day old (a program may still have today's open).</summary>
    private static void CleanOldTemp()
    {
        if (_cleaned) return;
        _cleaned = true;
        try
        {
            foreach (var d in new DirectoryInfo(Path.Combine(Path.GetTempPath(), "FileHub-zip")).EnumerateDirectories())
                if (d.CreationTimeUtc < DateTime.UtcNow.AddDays(-1)) try { d.Delete(true); } catch { }
        }
        catch { }
    }

    /// <summary>
    /// Extracts entries (files, or folders with everything in them) into a new temporary folder and returns their paths
    /// there, in the same order; null when none of the paths is inside a zip.
    /// </summary>
    public static string[]? Extract(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || !IsInside(paths[0])) return null;
        CleanOldTemp();
        string temp = Path.Combine(Path.GetTempPath(), "FileHub-zip", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        var result = new List<string>();
        foreach (var group in paths.GroupBy(p => TrySplit(p, out var z, out _) ? z : ""))
        {
            if (group.Key.Length == 0) continue;
            using var archive = ZipFile.OpenRead(group.Key);
            foreach (var path in group)
            {
                TrySplit(path, out _, out string inner);
                string top = Path.GetFullPath(Path.Combine(temp, Path.GetFileName(path.TrimEnd('\\'))));
                string parentInZip = inner.Contains('/') ? inner[..(inner.LastIndexOf('/') + 1)] : "";
                foreach (var e in archive.Entries)
                {
                    string name = e.FullName.Replace('\\', '/');
                    if (!(name.Equals(inner, StringComparison.OrdinalIgnoreCase) || name.StartsWith(inner + "/", StringComparison.OrdinalIgnoreCase))) continue;
                    string dest = Path.GetFullPath(Path.Combine(temp, name[parentInZip.Length..].Replace('/', '\\')));
                    if (!dest.StartsWith(temp + "\\", StringComparison.OrdinalIgnoreCase)) continue;   // "..\" in an entry name: never write outside the temp folder
                    if (name.EndsWith('/')) { Directory.CreateDirectory(dest); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    e.ExtractToFile(dest, true);
                }
                if (File.Exists(top) || Directory.Exists(top)) result.Add(top);
            }
        }
        return result.ToArray();
    }
}
