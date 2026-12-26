using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>
/// Unpacks a .zip straight into a folder, several files at once ("Extract to"). Nothing lands outside that folder and nothing
/// there is ever replaced: each file is written as *.fhpart, checked, then renamed into place.
/// </summary>
public static partial class Unzip
{
    /// <summary>A file still being written. One left by a crash shows in the folder, but the content index doesn't chase it.</summary>
    public const string PartExt = ".fhpart";

    public enum Clash { KeepBoth, Skip, Cancel }

    /// <param name="Made">what an undo takes back: the folder when it was made here, else each new thing in it</param>
    /// <param name="Problems">"name: why" for each entry that wasn't extracted</param>
    public sealed record Result(string Folder, int Files, List<string> Made, List<string> Problems);

    private sealed record Item(int Index, string Name, string To, long Size);

    /// <summary>
    /// Extracts what's in the zip's <paramref name="folder"/> ("" = its top; only the <paramref name="names"/> directly in it,
    /// null = all) into <paramref name="dest"/>. <paramref name="clash"/> is asked, on the window's thread, what to do about
    /// that many files already there. <paramref name="ask"/> is asked there for the zip's password (see ZipPassword.With); without it protected files are left out and named. Cancelled or out of room: throws, and only what was made here is removed again.
    /// </summary>
    public static Result Run(string zip, string folder, IReadOnlySet<string>? names, string dest, Func<int, Clash> clash, Func<bool, string?>? ask = null)
    {
        dest = Path.GetFullPath(dest).TrimEnd('\\');
        return FileJob.Run("Extracting " + Path.GetFileName(zip), new[] { zip, dest }, job => Work(job, zip, folder, names, dest, clash, ask));
    }

    private static Result Work(FileJob job, string zip, string folder, IReadOnlySet<string>? names, string dest, Func<int, Clash> clash, Func<bool, string?>? ask)
    {
        using var archive = ZipFile.OpenRead(zip);   // open to the end: nobody can change the zip meanwhile
        var problems = new List<string>();
        var (files, dirs) = Plan(job, archive, folder, names, dest, clash, problems);
        if (files.Count + dirs.Count == 0) return new(dest, 0, new(), problems);

        double need = files.Sum(f => (double)f.Size);
        if (GetDiskFreeSpaceExW(Directory.Exists(dest) ? dest : Path.GetDirectoryName(dest)!, out ulong free, out _, out _) && need > free)
            throw new IOException($"it needs {Search.SizeRange.Format((long)Math.Min(need, long.MaxValue))} and only {Search.SizeRange.Format((long)free)} is free");
        job.TotalBytes = (long)need; job.TotalItems = files.Count;
        var locked = Library.SevenZip.Installed && (ask != null || ZipPassword.Of(zip) != null) ? files.Where(f => archive.Entries[f.Index].IsEncrypted).ToList() : new();
        string? password = locked.Count > 0 ? Password(job, zip, archive, locked, ask) : null;   // before anything is made
        var open = locked.Count > 0 ? files.Except(locked).ToList() : files;

        var madeDirs = new List<string>();
        var madeFiles = new List<(string Path, long Size, DateTime Written)>();
        try
        {
            if (!Directory.Exists(dest)) { Directory.CreateDirectory(dest); madeDirs.Add(dest); }
            var closed = MakeDirs(job, dest, dirs, madeDirs, problems);
            int next = -1; bool stop = false;
            void Worker(ZipArchive own)
            {
                var buffer = new byte[256 * 1024];
                for (int k; !Volatile.Read(ref stop) && (k = Interlocked.Increment(ref next)) < open.Count;)
                {
                    var f = open[k];
                    job.Step();
                    job.Current = f.Name;
                    long told = 0;
                    try
                    {
                        if (closed.TryGetValue(Path.GetDirectoryName(f.To)!, out var why)) throw new IOException(why);
                        var e = own.Entries[f.Index];
                        WriteOne(job, e, f.To, buffer, ref told);
                        lock (madeFiles) madeFiles.Add((f.To, f.Size, e.LastWriteTime.DateTime));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException && !DiskFull(ex)) { lock (problems) problems.Add($"{f.Name}: {CropFiles.Why(ex)}"); }
                    job.Add(f.Size - told, 1);
                }
            }
            int threads = Math.Min(FileJob.FilesAtOnce(new[] { zip, dest }), open.Count);
            // one from each folder in turn: threads making files in one folder wait for each other (2,000 files: 0.65 s, spread 0.3 s)
            if (threads > 1) open = open.GroupBy(f => Path.GetDirectoryName(f.To)).SelectMany(g => g.Select((f, n) => (f, n))).OrderBy(x => x.n).Select(x => x.f).ToList();
            var others = Enumerable.Range(1, Math.Max(0, threads - 1)).Select(_ => Task.Factory.StartNew(() =>
            {
                try { using var own = ZipFile.OpenRead(zip); Worker(own); }
                catch { Volatile.Write(ref stop, true); throw; }
            }, TaskCreationOptions.LongRunning)).ToArray();
            try { Worker(archive); }
            catch { Volatile.Write(ref stop, true); throw; }
            finally { try { Task.WaitAll(others); } catch (AggregateException) { } }   // never tidy up while one still writes
            if (others.FirstOrDefault(t => t.IsFaulted)?.Exception?.InnerException is { } failed) throw failed;
            if (password != null)
            {
                foreach (var f in locked) if (closed.TryGetValue(Path.GetDirectoryName(f.To)!, out var why)) problems.Add($"{f.Name}: {why}");
                Locked(job, zip, archive, locked.Where(f => !closed.ContainsKey(Path.GetDirectoryName(f.To)!)).ToList(), password, (f, when) => madeFiles.Add((f.To, f.Size, when)), problems);
            }
            job.Token.ThrowIfCancellationRequested();   // cancelled in the last file: the others gave up
        }
        catch { TakeBack(madeFiles, madeDirs); throw; }

        if (files.Count > 0 && madeFiles.Count == 0) { TakeBack(madeFiles, madeDirs); madeDirs.Clear(); }   // not one file came out: no empty folders either
        var own = new HashSet<string>(madeDirs, StringComparer.OrdinalIgnoreCase);
        var top = madeDirs.Concat(madeFiles.Select(f => f.Path)).Where(p => !own.Contains(Path.GetDirectoryName(p)!)).ToList();
        return new(dest, madeFiles.Count, top, problems);
    }

    /// <summary>Which entries go where (full paths), and the folders they need (below <paramref name="dest"/>).</summary>
    private static (List<Item> Files, SortedSet<string> Dirs) Plan(FileJob job, ZipArchive archive, string folder, IReadOnlySet<string>? names, string dest,
        Func<int, Clash> clash, List<string> problems)
    {
        string prefix = folder.Length > 0 ? folder.Replace('\\', '/').TrimEnd('/') + "/" : "";
        var wanted = new List<(int Index, string Name, string Rel, long Size)>();
        var dirs = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < archive.Entries.Count; i++)
        {
            var e = archive.Entries[i];
            string name = e.FullName.Replace('\\', '/');
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || name.Length == prefix.Length) continue;
            string rest = name[prefix.Length..];
            if (names != null && !names.Contains(rest.Split('/', 2)[0])) continue;
            bool isDir = rest.EndsWith('/');
            string? why = Refused(rest, out string rel);
            // whatever the name rules missed: Windows must read the path exactly as it was put together
            if (why == null && rel.Length > 0 && Path.GetFullPath(dest + "\\" + rel) != dest + "\\" + rel) why = "its name leads somewhere else";
            if (why == null && e.Length < 0) why = "it's damaged";
            if (why != null) { problems.Add($"{name}: {why}"); continue; }
            if (rel.Length == 0) continue;   // "./"
            for (string? d = isDir ? rel : Path.GetDirectoryName(rel); !string.IsNullOrEmpty(d) && dirs.Add(d); d = Path.GetDirectoryName(d)) { }
            if (!isDir) wanted.Add((i, name, rel, e.Length));
        }

        bool fresh = !Directory.Exists(dest);
        bool There(string rel) => !fresh && Path.Exists(dest + "\\" + rel);
        var clashing = wanted.Where(w => There(w.Rel)).Select(w => w.Index).ToHashSet();
        if (clashing.Count > 0)
        {
            var answer = job.Ask(() => clash(clashing.Count));
            if (answer == Clash.Cancel) throw new OperationCanceledException();
            if (answer == Clash.Skip) wanted.RemoveAll(w => clashing.Contains(w.Index));
        }
        // first come, first named; what's left (same name twice, or already there) takes the next free number
        var taken = new HashSet<string>(dirs, StringComparer.OrdinalIgnoreCase);
        var named = new string?[wanted.Count];
        for (int k = 0; k < wanted.Count; k++) if (!clashing.Contains(wanted[k].Index) && taken.Add(wanted[k].Rel)) named[k] = wanted[k].Rel;
        var numbers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int k = 0; k < wanted.Count; k++)
        {
            if (named[k] != null) continue;
            string rel = wanted[k].Rel, stem = Path.Combine(Path.GetDirectoryName(rel)!, Path.GetFileNameWithoutExtension(rel)), free;
            int n = numbers.GetValueOrDefault(rel, 2);
            do free = $"{stem} ({n++}){Path.GetExtension(rel)}"; while (There(free) || !taken.Add(free));
            numbers[rel] = n;
            named[k] = free;
        }
        return (wanted.Select((w, k) => new Item(w.Index, w.Name, dest + "\\" + named[k], w.Size)).ToList(), dirs);
    }

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(COM|LPT)[1-9¹²³])\s*(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeviceName();

    /// <summary>Why an entry may not be extracted under this name, or null and where it goes below the folder. Characters
    /// Windows can't have in a name become "_"; dots and spaces at a name's end go, as Windows itself drops them.</summary>
    internal static string? Refused(string name, out string rel)
    {
        rel = "";
        var parts = new List<string>();
        foreach (var raw in name.TrimEnd('/').Split('/'))
        {
            if (raw == "." || raw.Length == 0 && parts.Count > 0) continue;
            if (raw is "" or "..") return "its name leads outside the folder";
            if (raw.Contains(':')) return "its name has a \":\" in it";   // a drive, or a hidden stream of another file
            string part = raw.TrimEnd(' ', '.');
            if (part.Length == 0) return "Windows can't have that name";
            if (DeviceName().IsMatch(part)) return "Windows keeps that name for itself";
            parts.Add(string.Concat(part.Select(c => c < ' ' || "<>\"|?*".Contains(c) ? '_' : c)));
        }
        rel = string.Join('\\', parts);
        return null;
    }

    /// <summary>Makes the folders, parents first; gives back those that can't be used, with why.</summary>
    private static Dictionary<string, string> MakeDirs(FileJob job, string dest, SortedSet<string> dirs, List<string> made, List<string> problems)
    {
        var closed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in dirs.Select(d => dest + "\\" + d).OrderBy(p => p.Length))
        {
            job.Step();
            string? why = closed.GetValueOrDefault(Path.GetDirectoryName(path)!);
            try
            {
                if (why != null) { }
                else if (!Directory.Exists(path)) { Directory.CreateDirectory(path); made.Add(path); }
                else if (new DirectoryInfo(path).LinkTarget != null) why = $"\"{Path.GetFileName(path)}\" there is a link to another folder";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && !DiskFull(ex)) { why = File.Exists(path) ? $"\"{Path.GetFileName(path)}\" there is a file, not a folder" : CropFiles.Why(ex); }
            if (why == null) continue;
            closed[path] = why;
            problems.Add($"{path[(dest.Length + 1)..]}: {why}");
        }
        return closed;
    }

    /// <param name="told">bytes the job was told about</param>
    /// <param name="unpacked">a protected entry's bytes, from 7-Zip</param>
    /// <returns>the file still under its temporary name, when only 7-Zip can say whether it's right (nothing in the zip says so itself)</returns>
    private static string? WriteOne(FileJob job, ZipArchiveEntry e, string to, byte[] buffer, ref long told, Stream? unpacked = null)
    {
        if (unpacked == null && e.IsEncrypted) throw new InvalidDataException(Library.SevenZip.Installed ? "it's protected with a password" : ZipPassword.Needs7Zip);
        bool unsure = unpacked != null && e.Crc32 == 0 && e.Length > 0;
        string part = Path.Combine(Path.GetDirectoryName(to)!, Guid.NewGuid().ToString("N")[..16] + PartExt);
        using (var from = unpacked ?? e.Open())   // before the file is made: an unreadable entry leaves nothing to drop
        try
        {
            using (var file = File.OpenHandle(part, FileMode.CreateNew, FileAccess.Write, FileShare.Read, preallocationSize: e.Length > 1 << 20 ? e.Length : 0))
            {
                uint crc = 0;
                for (int n; (n = from.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false)) > 0;)
                {
                    job.Step();
                    if (told + n > e.Length) throw new InvalidDataException("it unpacks to more than the zip says");
                    RandomAccess.Write(file, buffer.AsSpan(0, n), told);
                    crc = CropMetadata.Crc(buffer.AsSpan(0, n), crc);
                    told += n; job.Add(n);
                }
                if (told != e.Length || !unsure && crc != e.Crc32) throw new InvalidDataException("it's damaged");
                File.SetLastWriteTime(file, e.LastWriteTime.DateTime);
            }
            if (unsure) return part;
            Name(part, to);
            return null;
        }
        catch { CropFiles.Drop(part); throw; }
    }

    private static void Name(string part, string to)
    {
        for (int i = 0; ; i++)
            try { File.Move(part, to); break; }   // never replaces
            catch (Exception ex) when (i < 10 && ex is IOException or UnauthorizedAccessException && !Path.Exists(to)) { Thread.Sleep(50); }   // a virus scanner still looking at it
    }

    private static bool DiskFull(Exception e) => (e.HResult & 0xFFFF) is 112 or 39;

    /// <summary>Removes what this run made: each file only while it's still as it was written, each folder only when empty.</summary>
    private static void TakeBack(List<(string Path, long Size, DateTime Written)> files, List<string> dirs)
    {
        int left = 0;
        foreach (var (path, size, written) in files)
            try
            {
                var f = new FileInfo(path);
                if (!f.Exists) continue;
                if (f.Length == size && Math.Abs((f.LastWriteTime - written).TotalSeconds) < 3) f.Delete();   // FAT keeps even seconds
                else left++;
            }
            catch { left++; }
        foreach (var d in Enumerable.Reverse(dirs)) try { Directory.Delete(d); } catch { left++; }
        if (left > 0) Log.Warn($"Unzip: {left} new files or folders were changed or held meanwhile and stay");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceExW(string folder, out ulong free, out ulong total, out ulong totalFree);
}
