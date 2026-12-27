using System.IO;
using System.IO.Compression;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>
/// Browsing inside archives like folders: a path such as C:\a\photos.zip\2024\x.jpg names an entry in photos.zip.
/// Listing reads the zip's directory only; opening, copying or dragging an entry extracts it to a temporary folder first.
/// .zip is read by .NET; .7z, .rar, .tar, .iso… by 7-Zip's 7z.exe once it's in the library (Hub → Dependencies).
/// </summary>
public static class ZipFolder
{
    private static readonly string[] SevenZipExts = { ".7z", ".rar", ".tar", ".tgz", ".iso", ".cab", ".wim" };

    /// <summary>An archive FileHub can open as a folder now (.zip always, the rest with 7-Zip in the library).</summary>
    public static bool CanBrowse(string path) => path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
        || Library.SevenZip.Installed && SevenZipExts.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    private static bool MentionsArchive(string path) => path.Contains(".zip", StringComparison.OrdinalIgnoreCase)
        || SevenZipExts.Any(e => path.Contains(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>For a path that doesn't exist on disk: the .zip file it is inside and the entry path within it ("" = the zip's top).</summary>
    public static bool TrySplit(string path, out string zip, out string inner)
    {
        zip = inner = "";
        for (string? p = path.TrimEnd('\\'); p != null && p.Length > 3; p = Path.GetDirectoryName(p))
            if (CanBrowse(p) && File.Exists(p))
            {
                zip = p;
                inner = path.TrimEnd('\\')[p.Length..].Trim('\\').Replace('\\', '/');
                return true;
            }
        return false;
    }

    /// <summary>True for a path inside a zip (never for a real file or folder).</summary>
    public static bool IsInside(string path) => MentionsArchive(path)   // no disk access for every other path (a sleeping drive stays asleep)
        && !path.StartsWith("::") && !Directory.Exists(path) && !File.Exists(path) && TrySplit(path, out _, out _);

    /// <summary>For the top of an archive too, unlike <see cref="IsInside"/>: which one a path is in, and where in it.</summary>
    public static bool IsAt(string path, out string archive, out string inner)
    {
        archive = inner = "";
        if (!MentionsArchive(path) || path.StartsWith("::")) return false;
        if (!DriveState.IsAsleep(path)) return !Directory.Exists(path) && TrySplit(path, out archive, out inner);
        for (string? p = path.TrimEnd('\\'); p is { Length: > 3 }; p = Path.GetDirectoryName(p))   // by its name alone: asking the disk would wake the drive and hold the window up
            if (CanBrowse(p)) { archive = p; inner = path.TrimEnd('\\')[p.Length..].Trim('\\').Replace('\\', '/'); return true; }
        return false;
    }

    // what each zip was when a folder in it was listed, by the path listed: an edit goes by what the user sees
    // shortcut: two tabs on the same folder of a zip share one, so if another program changed it only names are checked in the older tab
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Found> Seen = new(StringComparer.OrdinalIgnoreCase);
    internal static Found? SeenAt(string path) => Seen.TryGetValue(path.TrimEnd('\\'), out var f) ? f : null;
    /// <summary>FileHub changed it itself: its open listings are about to be read again.</summary>
    internal static void Changed(string zip, Found now) { foreach (var p in Seen.Keys) if (FastCopy.Inside(p, zip)) Seen[p] = now; }

    public readonly record struct Item(string Name, string FullPath, bool IsDirectory, long Size, DateTime ModifiedUtc);

    /// <summary>The folders and files directly inside <paramref name="inner"/>; folders that exist only as part of entry names count too.</summary>
    public static List<Item> List(string zip, string inner)
    {
        string prefix = inner.Length > 0 ? inner.TrimEnd('/') + "/" : "";
        if (FastCopy.SafeStat(zip) is { } now) Seen[(zip + "\\" + inner.Replace('/', '\\')).TrimEnd('\\')] = now;   // before it's read: a change right after counts as one
        var dirs = new Dictionary<string, (long Size, DateTime Modified)>(StringComparer.OrdinalIgnoreCase);
        var files = new List<Item>();
        bool any = prefix.Length == 0;
        foreach (var e in Entries(zip))
        {
            string name = e.Name;
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            any = true;
            string rest = name[prefix.Length..];
            if (rest.Length == 0) continue;
            int slash = rest.IndexOf('/');
            DateTime when = e.Modified;
            if (slash >= 0)
            {
                string d = rest[..slash];
                dirs.TryGetValue(d, out var t);
                dirs[d] = (t.Size + e.Size, when > t.Modified ? when : t.Modified);
            }
            else if (e.IsFolder) dirs.TryAdd(rest, (0, when));
            else files.Add(new Item(rest, Path.Combine(zip, (prefix + rest).Replace('/', '\\')), false, e.Size, when));
        }
        if (!any) throw new DirectoryNotFoundException($"{inner.Replace('/', '\\')} isn't in {Path.GetFileName(zip)}");
        return dirs.Select(d => new Item(d.Key, Path.Combine(zip, (prefix + d.Key).Replace('/', '\\')), true, d.Value.Size, d.Value.Modified)).Concat(files).ToList();
    }

    internal readonly record struct Entry(string Name, long Size, DateTime Modified, bool IsFolder, bool Locked = false);

    private static readonly Dictionary<string, (DateTime Stamp, List<Entry> Entries)> Listings = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every entry of the archive, names with '/'; 7-Zip's listing is kept until the archive changes, so moving
    /// between its folders doesn't run 7z.exe again. Throws ZipPasswordException when the names are encrypted and the password isn't known.</summary>
    internal static List<Entry> Entries(string archive, string? password = null)
    {
        if (archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var z = ZipFile.OpenRead(archive);
            return z.Entries.Select(e => new Entry(e.FullName.Replace('\\', '/'), e.Length, e.LastWriteTime.UtcDateTime, e.FullName.EndsWith('/'), e.IsEncrypted)).ToList();
        }
        var stamp = File.GetLastWriteTimeUtc(archive);
        lock (Listings) if (Listings.TryGetValue(archive, out var c) && c.Stamp == stamp) return c.Entries;
        var list = new List<Entry>();
        string? name = null; long size = 0; DateTime mod = default; bool folder = false, locked = false;
        void Flush() { if (name != null) list.Add(new Entry(name.Replace('\\', '/'), size, mod, folder, locked)); name = null; size = 0; mod = default; folder = locked = false; }
        password ??= ZipPassword.Of(archive);
        foreach (var line in SevenZip($"l -slt -ba -sccUTF-8 {ZipPassword.Switch(password)}\"{archive}\"", 60_000, password).Split('\n'))
        {
            string l = line.TrimEnd('\r');
            if (l.StartsWith("Path = ")) { Flush(); name = l[7..]; }
            else if (l.StartsWith("Size = ") && long.TryParse(l[7..], out long n)) size = n;
            else if (l.StartsWith("Modified = ") && DateTime.TryParse(l[11..], out var m)) mod = m.ToUniversalTime();
            else if (l.StartsWith("Folder = ")) folder = l.EndsWith('+');
            else if (l.StartsWith("Attributes = ") && l.Contains('D')) folder = true;
            else if (l == "Encrypted = +") locked = true;
        }
        Flush();
        lock (Listings) Listings[archive] = (stamp, list);
        return list;
    }

    /// <summary>Runs 7z.exe from the library and returns what it printed; throws with its message when it fails (ZipPasswordException: it needs a password, or another one).</summary>
    internal static string SevenZip(string args, int timeoutMs, string? password = null)
    {
        using var p = ZipPassword.Start(args, password);
        var err = p.StandardError.ReadToEndAsync();
        string output = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } throw new TimeoutException("7-Zip took too long"); }
        if (p.ExitCode > 1) throw ZipPassword.Failed(err.Result, p.ExitCode);
        return output;
    }

    private const string TempName = "FileHub-zip";
    private static readonly string Temp = Path.Combine(Path.GetTempPath(), TempName);

    /// <summary>Something taken out of an archive for a moment, maybe one with a password: no indexing pass reads it. (By name: the
    /// temp folder's path can be a short one, C:\Users\LONGNA~1.)</summary>
    internal static bool IsTemp(string path) => path.Contains("\\" + TempName + "\\", StringComparison.OrdinalIgnoreCase);

    private static bool _cleaned;

    /// <summary>Once a run: removes extraction folders over a day old (a program may still have today's open).</summary>
    private static void CleanOldTemp()
    {
        if (_cleaned) return;
        _cleaned = true;
        try
        {
            foreach (var d in new DirectoryInfo(Temp).EnumerateDirectories())
                if (d.CreationTimeUtc < DateTime.UtcNow.AddDays(-1)) try { d.Delete(true); } catch { }
        }
        catch { }
    }

    /// <summary>
    /// Extracts entries (files, or folders with everything in them) into a new temporary folder and returns their paths
    /// there, in the same order; null when none of the paths is inside a zip. <paramref name="ask"/> (the archive, whether the last
    /// answer was wrong) is asked for a password when one is needed.
    /// </summary>
    public static string[]? Extract(IReadOnlyList<string> paths, Func<string, bool, string?>? ask = null)
    {
        if (paths.Count == 0 || !IsInside(paths[0])) return null;
        CleanOldTemp();
        string temp = Path.Combine(Temp, Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try { return ExtractTo(temp, paths, ask); }
        catch { try { Directory.Delete(temp, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } throw; }
    }

    private static string[] ExtractTo(string temp, IReadOnlyList<string> paths, Func<string, bool, string?>? ask)
    {
        var result = new List<string>();
        foreach (var group in paths.GroupBy(p => TrySplit(p, out var z, out _) ? z : ""))
        {
            if (group.Key.Length == 0) continue;
            Func<bool, string?>? askThis = ask == null ? null : wrong => ask(group.Key, wrong);
            if (!group.Key.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                // 7-Zip keeps each entry's path below its own folder: temp\1\sub\x.jpg, handed back as that
                int k = 0;
                foreach (var path in group)
                {
                    TrySplit(path, out _, out string inner);
                    string into = Path.Combine(temp, (++k).ToString());
                    ZipPassword.With(group.Key, askThis, password =>
                    {
                        if (Directory.Exists(into)) Directory.Delete(into, true);   // what a wrong password made
                        return SevenZip($"x -y -sccUTF-8 {ZipPassword.Switch(password)}-o\"{into}\" \"{group.Key}\" -- \"{inner.Replace('/', '\\')}\"", 30 * 60_000, password);
                    });
                    string top = Path.Combine(into, inner.Replace('/', '\\'));
                    if (File.Exists(top) || Directory.Exists(top)) result.Add(top);
                }
                continue;
            }
            using var archive = ZipFile.OpenRead(group.Key);
            var locked = new List<(int Index, string To)>();
            var tops = new List<string>();
            foreach (var path in group)
            {
                TrySplit(path, out _, out string inner);
                string top = Path.GetFullPath(Path.Combine(temp, Path.GetFileName(path.TrimEnd('\\'))));
                string parentInZip = inner.Contains('/') ? inner[..(inner.LastIndexOf('/') + 1)] : "";
                for (int i = 0; i < archive.Entries.Count; i++)
                {
                    var e = archive.Entries[i];
                    string name = e.FullName.Replace('\\', '/');
                    if (!(name.Equals(inner, StringComparison.OrdinalIgnoreCase) || name.StartsWith(inner + "/", StringComparison.OrdinalIgnoreCase))) continue;
                    string dest = Path.GetFullPath(Path.Combine(temp, name[parentInZip.Length..].Replace('/', '\\')));
                    if (!dest.StartsWith(temp + "\\", StringComparison.OrdinalIgnoreCase)) continue;   // "..\" in an entry name: never write outside the temp folder
                    if (name.EndsWith('/')) { Directory.CreateDirectory(dest); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    if (!e.IsEncrypted) e.ExtractToFile(dest, true);
                    else if (!Library.SevenZip.Installed) throw new IOException(ZipPassword.Needs7Zip);
                    else if (locked.FindIndex(l => l.To.Equals(dest, StringComparison.OrdinalIgnoreCase)) is var twice and >= 0) locked[twice] = (i, dest);   // the same name again: the last one counts, as above
                    else locked.Add((i, dest));
                }
                tops.Add(top);
            }
            if (locked.Count > 0) Unzip.Locked(group.Key, locked, askThis);
            result.AddRange(tops.Where(Path.Exists));
        }
        return result.ToArray();
    }
}
