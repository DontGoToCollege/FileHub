using System.IO;
using System.Security.AccessControl;
using System.Text;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>One edit of a .zip: exactly one of these. Paths in the zip have "/" between folders and none at the end.</summary>
internal sealed class ZipChange
{
    public IReadOnlyList<string>? Delete { get; init; }
    public (string Path, string NewName)? Rename { get; init; }
    /// <summary>A new folder in this one ("" = the zip's top); it gets the first free "New folder".</summary>
    public string? NewFolderIn { get; init; }
    public (string Into, IReadOnlyList<string> Files, bool Move)? Add { get; init; }
}

/// <summary>
/// Changes a .zip without ever writing to it: a whole new one is written beside it (what stays is carried across byte for
/// byte), checked in full and put on the disk; then the old one goes to the Recycle Bin and the new one takes its name, by the
/// same steps as any replaced file (FastCopy). Whatever goes wrong, the old zip is there, or in the bin under its own name.
/// </summary>
internal static class ZipEdit
{
    /// <param name="New">the zip as it is now</param>
    /// <param name="Bin">the old zip's place in the Recycle Bin; null when the bin couldn't take it and it went for good</param>
    /// <param name="Made">the path in the zip of what was renamed, made or added first</param>
    /// <param name="Moved">originals of a move, with their places in the bin</param>
    /// <param name="Stayed">"path: why" for each original of a move that didn't go</param>
    /// <param name="Left">"path: why" for each file that isn't in the zip</param>
    public sealed record Result(bool Changed, Found New, string? Bin, string? Made, List<(string From, string Bin)> Moved, List<string> Stayed, List<string> Left, List<string> Notes);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Busy = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Does it. Throws, with the zip as it was, when it can't be done, is cancelled or fails.</summary>
    /// <param name="seen">the zip as it was when the user's listing was made; null doesn't look</param>
    /// <param name="keep">whether to go on without the files that couldn't be read; asked on the window's thread</param>
    /// <param name="o">the clash and replace-for-good questions, the bin, the record's folder, and stages for tests: planned, zip recorded, carried,
    /// added (each file), written, checked, then FastCopy's recorded to replaced, before originals, originals gone</param>
    public static Result Run(FileJob job, string zip, Found? seen, ZipChange change, Func<List<string>, bool> keep, FastCopyOptions o)
    {
        if (!Busy.TryAdd(zip, true)) throw new IOException("FileHub is still working on it. Try again when that's done");
        try { return Work(job, zip, seen, change, keep, o); } finally { Busy.TryRemove(zip, out _); }
    }

    private static Result Work(FileJob job, string zip, Found? seen, ZipChange change, Func<List<string>, bool> keep, FastCopyOptions o)
    {
        void Stage(string s) => o.Stage?.Invoke(s, zip);
        if (!zip.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) throw new IOException("only .zip files can be changed");
        var was = FastCopy.Stat(zip) ?? throw new IOException("it isn't there any more");
        if (seen is { } s && !s.Same(was)) throw new IOException("another program changed it since it was listed. The list is up to date now: look again, then try once more");
        if (ZipSources.IsLink(zip, was)) throw new IOException("it's a link to a file somewhere else");
        if ((was.Attributes & FileAttributes.ReadOnly) != 0) throw new IOException("it's marked read-only");
        // giving it the name it has: Windows refuses exactly when someone has it open in a way that would stop the swap at the end
        if (FastCopy.Patiently(() => FastCopy.Rename(zip, zip)) is var busy and not 0) throw new IOException(FastCopy.Say(busy));

        var notes = new List<string>();
        var plan = new Plan(job, zip, change);
        string part = ZipWriter.PartBeside(zip);
        using var old = File.OpenHandle(FastCopy.Long(zip), FileMode.Open, FileAccess.Read, FileShare.Read);   // nobody can change it while it's read
        if (RandomAccess.GetLength(old) != was.Size || File.GetLastWriteTimeUtc(old) != was.Written) throw new IOException("another program just changed it");
        plan.Make(old, o.Clashes == null ? null : c => o.Clashes(c));
        if (!plan.Changes) return new(false, was, null, null, new(), new(), new(), notes);
        long carried = plan.Kept.Sum(k => k.Entry.End - k.Entry.At), added = plan.Files.Sum(f => f.Is.Size);
        if (o.FreeSpace(Path.GetDirectoryName(zip)!) is { } free && free < carried)
            throw new IOException($"a new zip is written beside it, and that needs {Search.SizeRange.Format(carried)}; only {Search.SizeRange.Format(free)} is free");
        job.TotalBytes = 2 * (carried + added); job.TotalItems = plan.Files.Count;
        Stage("planned");

        var record = FileRecord.Start(o.RecordDir, Path.GetFileNameWithoutExtension(part)[..8], false, new[] { (zip, zip, (string?)part, false) });
        ZipWriter? w = null;
        FastResult r;
        try
        {
            Stage("zip recorded");
            w = new ZipWriter(job, part, proven: true);
            w.Carry(old, plan.Kept);
            Stage("carried");
            foreach (var (name, f) in plan.Folders) w.AddFolder(name, f);
            w.AddFiles(plan.Files, _ => Stage("added"));
            if (plan.Files.Count > 0 && !plan.Files.Any(f => f.Done)) throw new IOException("none of the files could be read. " + plan.Files[0].Error);
            if (plan.Files.FirstOrDefault(f => f.Replaces && !f.Done) is { } lost) throw new IOException($"{lost.Leaf} couldn't be read, and it was to replace the one in the zip. {lost.Error}");
            if (plan.Left.Count > 0 && !job.Ask(() => keep(plan.Left))) throw new OperationCanceledException();
            w.Finish(plan.Index.Comment);
            Stage("written");
            w.Check(old);
            foreach (var d in w.Damaged) notes.Add($"\"{d}\" was damaged in the zip already. It was kept as it is.");
            Dress(zip, was, part);
            Stage("checked");
            old.Dispose();

            r = FastCopy.Run(job, true, new[] { (part, zip) }, new FastCopyOptions
            {
                Clashes = c =>
                {
                    if (c is not [{ CanReplace: true } one] || one.OldSize != was.Size || one.OldWritten != was.Written) return false;   // no longer the zip this was made from
                    one.Answer = ClashAnswer.Replace;
                    return true;
                },
                ReplaceForGood = o.ReplaceForGood, Bin = o.Bin, RecordDir = o.RecordDir,
                Stage = (stage, path) => { if (stage == "recorded") record.End(); o.Stage?.Invoke(stage, path); },   // from here on it's FastCopy's record that tells
            });
            if (r.Renamed.Count == 0)
            {
                if (r.Cancelled) job.Token.ThrowIfCancellationRequested();
                throw new IOException(r.NotDone.Select(n => n.Why).FirstOrDefault() ?? r.Stopped ?? "another program changed it meanwhile");
            }
        }
        finally
        {
            w?.Dispose();
            if (FastCopy.SafeStat(part) != null) CropFiles.Drop(FastCopy.Long(part));
            if (job.Token.IsCancellationRequested && App.WindowsClosing) record.Dispose(); else record.End();
        }
        notes.AddRange(r.Notes);
        var now = FastCopy.Stat(zip) ?? throw new IOException("the new zip isn't there any more");
        ZipFolder.Changed(zip, now);

        var moved = new List<(string, string)>(); var stayed = new List<string>();
        if (change.Add is { Move: true })
        {
            if (FastCopy.Patiently(() => DiskFlush.Out(zip, full: true)) is var e and not 0) stayed.Add("The originals stayed: the zip couldn't be written out to the disk. " + FastCopy.Say(e));
            else LetGo(job, plan.Sources!, o, moved, stayed);
        }
        else if (plan.Sources is { Links: var links }) notes.AddRange(links.Select(l => $"{l} is a link to somewhere else, so it was left out."));
        return new(true, now, r.Replaced.Select(x => x.Bin).FirstOrDefault(), plan.Made, moved, stayed, plan.Left, notes);
    }

    /// <summary>The new zip gets what belongs to the old file and isn't in it: marks, creation date, its own rights, extra streams ("came from the internet").</summary>
    private static void Dress(string zip, Found was, string part)
    {
        string from = FastCopy.Long(zip), to = FastCopy.Long(part);
        foreach (var (name, _) in FastCopy.Streams(zip))
        {
            using var s = new FileStream(from + name, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var d = new FileStream(to + name, FileMode.Create, FileAccess.Write);
            s.CopyTo(d);
        }
        var rights = new FileInfo(from).GetAccessControl(AccessControlSections.Access);
        if (rights.AreAccessRulesProtected || rights.GetAccessRules(true, false, typeof(System.Security.Principal.SecurityIdentifier)).Count > 0)
        {
            var same = new FileSecurity();
            same.SetSecurityDescriptorBinaryForm(rights.GetSecurityDescriptorBinaryForm(), AccessControlSections.Access);
            new FileInfo(to).SetAccessControl(same);
        }
        File.SetCreationTimeUtc(to, was.Created);
        var marks = was.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive | FileAttributes.NotContentIndexed);
        File.SetAttributes(to, marks != 0 ? marks : FileAttributes.Normal);
        if (FastCopy.Patiently(() => DiskFlush.Out(part, full: true)) is var e and not 0) throw new IOException("the new zip couldn't be written out to the disk: " + FastCopy.Say(e));
    }

    // ------------------------------------------------------------------ the originals of a move

    /// <summary>The new zip is in place and proven: originals that are in it whole, and still are what was read, go to the bin. The others stay.</summary>
    private static void LetGo(FileJob job, ZipSources sources, FastCopyOptions o, List<(string, string)> moved, List<string> stayed)
    {
        o.Stage?.Invoke("before originals", "");
        var inside = sources.All.Where(s => s.Parent != null).ToLookup(s => s.Parent!);
        var go = new List<string>();
        foreach (var top in sources.All.Where(s => s.Parent == null))
        {
            string? why;
            try { why = job.Token.IsCancellationRequested ? "cancelled" : Doubt(top, inside); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { why = ex.Message; }
            if (why == null) go.Add(top.From); else if (!top.Skip) stayed.Add($"{top.From}: it stayed, {why}");
        }
        stayed.AddRange(sources.Links.Where(l => !sources.All.Any(s => FastCopy.Inside(l, s.From))).Select(l => $"{l}: it stayed, it's a link"));
        if (go.Count == 0) return;
        try
        {
            var (done, left) = o.Bin(go);
            moved.AddRange(done);
            stayed.AddRange(left.Select(l => $"{l.Path}: it stayed, {l.Why ?? "it's in use or protected"}"));
        }
        catch (Exception ex) { Log.Error("Recycle Bin", ex); stayed.Add("Sending the originals to the Recycle Bin failed: " + ex.Message); }
        o.Stage?.Invoke("originals gone", "");
    }

    /// <summary>Why an original may not go, or null: everything in it is in the zip, and nothing changed or came since.</summary>
    private static string? Doubt(ZipSource s, ILookup<ZipSource, ZipSource> inside)
    {
        if (s.Skipped || s.HasLink) return s.HasLink ? "because a link in it wasn't followed" : "because not everything in it went into the zip";
        if (s.Error != null || !s.Is.IsDir && !s.Done) return "because not everything in it could be read";
        if (FastCopy.Stat(s.From) is not { } now || now.IsDir != s.Is.IsDir || !s.Is.IsDir && !now.Same(s.Is)) return $"because {Path.GetFileName(s.From)} changed meanwhile";
        if (FastCopy.Streams(s.From).FirstOrDefault(x => !x.Name.StartsWith(":Zone.Identifier:", StringComparison.OrdinalIgnoreCase)).Name is { } extra)   // the "came from the internet" mark may go
            return $"because a zip can't hold the extra data that belongs to {Path.GetFileName(s.From)} ({extra.Split(':')[1]})";
        if (!s.Is.IsDir) return null;
        var known = inside[s].ToDictionary(c => Path.GetFileName(c.From), StringComparer.Ordinal);
        foreach (var (name, _) in FastCopy.List(s.From))
        {
            if (!known.TryGetValue(name, out var child)) return $"because {name} appeared in it meanwhile";
            if (Doubt(child, inside) is { } why) return why;
        }
        return null;
    }

    // ------------------------------------------------------------------ undo

    /// <summary>The old zip comes back out of the bin and the edited one goes in; originals of a move come back first. Null, or why not (then the zip stays as it is).</summary>
    public static string? Undo(FileJob job, string zip, Found was, Result r, FastCopyOptions o)
    {
        if (FastCopy.Stat(zip) is not { } now || !now.Same(r.New)) return "The zip was changed or moved since, so it stays as it is. The one from before is in the Recycle Bin.";
        if (r.Bin == null || FastCopy.Stat(r.Bin) is not { } old || !old.Same(was)) return "The zip from before isn't in the Recycle Bin any more.";
        foreach (var (from, bin) in r.Moved)
        {
            job.Step();
            if (FastCopy.Stat(from) is { } there) { if (FastCopy.SafeStat(bin) != null) return $"Something else is at {from} now, so the original in the Recycle Bin can't go back there. The zip stays as it is."; else continue; }
            Directory.CreateDirectory(FastCopy.Long(Path.GetDirectoryName(from)!));
            if (FastCopy.PutBack(bin, from) is var e and not 0) return $"{from} couldn't be taken back out of the Recycle Bin, so the zip stays as it is. {FastCopy.Say(e)}";
        }
        var (done, left) = o.Bin(new[] { zip });
        if (done.Count != 1) return "The edited zip couldn't go to the Recycle Bin, so it stays: " + (left.Select(l => l.Why).FirstOrDefault() ?? "it's in use or protected") + ".";
        if (FastCopy.PutBack(r.Bin, zip) is var back and not 0)
            return FastCopy.PutBack(done[0].BinPath, zip) == 0 ? "The zip from before couldn't be put back, so the edited one stays. " + FastCopy.Say(back)
                : $"Both zips are in the Recycle Bin now, and neither could be put back. {FastCopy.Say(back)} Restore the one you want from there.";
        ZipFolder.Changed(zip, was);
        return null;
    }

    // ------------------------------------------------------------------ what the new zip holds

    private sealed class Plan(FileJob job, string zip, ZipChange change)
    {
        public ZipIndex Index = new();
        public List<(ZipIndex.Entry Entry, byte[]? Renamed, bool Unicode)> Kept = new();
        public List<(string Name, Found Is)> Folders { get; } = new();
        public List<ZipSource> Files { get; private set; } = new();
        public ZipSources? Sources;
        public string? Made;
        public bool Changes = true;
        public List<string> Left => Sources?.NotDone ?? new();
        private readonly Dictionary<string, Found> _names = new(StringComparer.OrdinalIgnoreCase);

        private Found? There(string name) => _names.TryGetValue(name, out var f) ? f : null;
        private static Found NewFolder => new(FileAttributes.Directory, 0, DateTime.UtcNow, DateTime.UtcNow);

        public void Make(Microsoft.Win32.SafeHandles.SafeFileHandle old, Func<List<FileClash>, bool>? clashes)
        {
            Index = ZipIndex.Read(old);
            Index.Locate(old);
            foreach (var e in Index.Entries)
            {
                _names.TryAdd(e.Path, e.Is);
                for (int i = e.Path.LastIndexOf('/'); i > 0 && _names.TryAdd(e.Path[..i], e.Is with { Attributes = FileAttributes.Directory, Size = 0 }); i = e.Path.LastIndexOf('/', i - 1)) { }
            }
            Kept = Index.Entries.Select(e => (e, (byte[]?)null, false)).ToList();
            if (change.Delete is { } gone) { foreach (var p in gone) Drop(p); }
            else if (change.Rename is var (path, name)) Rename(path, name);
            else if (change.NewFolderIn is { } parent)
            {
                CheckFolder(parent);
                string leaf = "New folder";
                if (There(Join(parent, leaf)) != null) leaf = FastCopy.FreeName(leaf, true, n => There(Join(parent, n)) != null);
                Folders.Add((Made = Join(parent, leaf), NewFolder));
            }
            else if (change.Add is var (into, files, _)) Add(into, files, clashes);
        }

        private static string Join(string folder, string name) => folder.Length > 0 ? folder + "/" + name : name;
        private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
        private void CheckFolder(string folder) { CheckName(folder); if (folder.Length > 0 && There(folder) is not { IsDir: true }) throw new IOException($"{folder} isn't in it any more"); }

        /// <summary>A name in an old code page is listed with a mark for what can't be read, and two names can look the same: then nobody knows which one is meant.</summary>
        private static void CheckName(string path) { if (path.Contains('\uFFFD')) throw new IOException("the names in it are in an old code page, so FileHub can't tell them apart"); }

        /// <summary>The entries a listed item stands for: a folder with everything in it (its capitals don't matter, as in the listing), or one file. Refuses when it could be more than one thing.</summary>
        // shortcut: looks through the whole list each time; make a tree of it if deleting thousands picked one by one from a huge zip gets slow
        private HashSet<ZipIndex.Entry> Find(string path)
        {
            CheckName(path);
            var files = Index.Entries.Where(e => !e.IsFolder && Same(e.Path, path)).ToHashSet();
            var folder = Index.Entries.Where(e => e.IsFolder && Same(e.Path, path) || e.Name.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)).ToHashSet();
            if (files.Count + folder.Count == 0) throw new IOException($"{path} isn't in it any more");
            if (files.Count == 0) return folder;
            if (files.Count > 1) files.RemoveWhere(e => e.Path != path);   // "a" and "A" are two files
            return files.Count == 1 && folder.Count == 0 ? files : throw new IOException($"it has more than one thing named {path}");
        }

        /// <summary>Takes entries out. The folder they were in stays, also when it was only part of their names.</summary>
        private void Drop(string path)
        {
            var gone = Find(path);
            Kept.RemoveAll(k => gone.Contains(k.Entry));
            string folder = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
            if (folder.Length > 0 && !Kept.Any(k => k.Entry.Name.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase)) && !Folders.Any(f => Same(f.Name, folder))) Folders.Add((folder, NewFolder));
        }

        private void Rename(string path, string name)
        {
            if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Trim(' ', '.').Length == 0) throw new IOException("that name can't be used");
            var which = Find(path);
            string to = Join(path.Contains('/') ? path[..path.LastIndexOf('/')] : "", name);
            if (There(to) != null && !Same(to, path)) throw new IOException($"\"{name}\" is there already");
            Made = to;
            int depth = path.Count(c => c == '/');
            byte[] leaf;
            try { leaf = new UTF8Encoding(false, true).GetBytes(name); } catch (EncoderFallbackException) { throw new IOException("that name can't be used"); }
            Kept = Kept.Select(k => which.Contains(k.Entry) ? (k.Entry, (byte[]?)NewName(k.Entry, depth, leaf), leaf.Any(b => b > 127)) : k).ToList();
        }

        /// <summary>An entry's name with one part of it replaced; the other parts keep their bytes, whatever code page they're in.</summary>
        private static byte[] NewName(ZipIndex.Entry e, int depth, byte[] leaf)
        {
            var old = e.NameBytes;
            int start = 0, end;
            for (int d = 0; ; d++, start = end + 1)
            {
                end = Array.FindIndex(old, start, b => b is (byte)'/' or (byte)'\\');
                if (end < 0) end = old.Length;
                if (d == depth) break;
            }
            // the new part makes all of it UTF-8, its comment too: then the rest has to be that already
            if (leaf.Any(b => b > 127) && (e.Flags & 0x800) == 0 && !(System.Text.Unicode.Utf8.IsValid(old) && System.Text.Unicode.Utf8.IsValid(e.Central.AsSpan(46 + old.Length + ZipIndex.U16(e.Central, 30)))))
                throw new IOException("the names in it are in an old code page, and the new name can't be written in that");
            var made = old[..start].Concat(leaf).Concat(old[end..]).ToArray();
            return made.Length <= ushort.MaxValue ? made : throw new IOException("that name is too long");
        }

        private void Add(string into, IReadOnlyList<string> files, Func<List<FileClash>, bool>? clashes)
        {
            CheckFolder(into);
            if (files.Any(f => FastCopy.Inside(zip, f))) throw new IOException("it can't go into itself");
            Sources = new ZipSources(job, into, There);
            foreach (var f in files.Distinct(StringComparer.OrdinalIgnoreCase)) Sources.Add(f);
            if (Sources.All.Count == 0) throw new IOException("links aren't followed, and there was nothing else to put in it");
            if (!Sources.Ask(zip, clashes)) throw new OperationCanceledException();
            var wanted = Sources.Wanted.ToList();
            Files = wanted.Where(s => !s.Is.IsDir).ToList();
            foreach (var f in Files) if (There(f.Name) is { IsDir: false }) { var gone = Find(f.Name); Kept.RemoveAll(k => gone.Contains(k.Entry)); }   // the user said replace
            Folders.AddRange(wanted.Where(s => s.Is.IsDir && !s.Merge).Select(s => (s.Name, s.Is)));
            Changes = Files.Count + Folders.Count > 0;
            Made = wanted.FirstOrDefault(s => s.Parent == null)?.Name;
        }
    }
}
