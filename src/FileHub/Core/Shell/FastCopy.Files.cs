using System.ComponentModel;
using System.IO;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>FastCopy's work on files: copying on several threads, flushing and reading a copy back, replacing an old file, folders, and Windows' engine for the rest.</summary>
public sealed partial class FastCopy
{
    private const int Denied = 5, NoDrive = 17, InUse = 32, Locked = 33, DiskFull = 39, NoSpace = 112, FileExists = 80, AlreadyExists = 183, Cancelled = 1223, Aborted = 1235;
    private readonly List<Node> _binRefused = new();
    private readonly List<Node> _folders = new();   // made by this run, parents first
    private volatile string? _full;
    private const string NotChecked = "Windows' own engine copied this one, so its bytes weren't checked.";
    private const long SyncEvery = 4L << 30;
    private long _unsynced;

    internal static string Say(int error) => error switch
    {
        2 or 3 => "It isn't there any more.",
        Denied => "Windows refused access.",
        InUse or Locked => "It's in use by another program.",
        FileExists or AlreadyExists => "Something with that name appeared at the target meanwhile.",
        NoDrive => "Its folder is on another drive than its path says.",
        _ => new Win32Exception(error).Message,
    };

    private static void Fail(Node n, int error) { n.Error = Say(error); n.Refused = error is Denied or InUse or Locked; }

    private void MakeFolders()
    {
        foreach (var dir in Nodes.Where(n => !n.Skipped).Select(n => n.Top.Dir).Distinct(StringComparer.OrdinalIgnoreCase).ToList()) Directory.CreateDirectory(Long(dir));
        foreach (var n in Nodes.Where(n => n.IsDir && !n.Rename && !n.Merge && !n.Skipped).ToList())
        {
            _job.Step();
            if (n.Top.Windows) continue;
            if (n.Parent?.Error is { } above) { n.Error = above; continue; }
            int e = MakeFolder(n.To);
            if (e == 0) { n.Made = true; _folders.Add(n); }
            else if (e == Denied && n.Parent == null) n.Top.Windows = true;   // needs an administrator: Windows asks for one
            else if (e != AlreadyExists || Stat(n.To) is not { IsDir: true }) n.Error ??= Say(e);
        }
        Stage("folders", "");
    }

    private void CopyFiles()
    {
        var list = Order(Nodes.Where(n => !n.IsDir && !n.Rename && !n.Skipped));
        if (list.Count == 0) return;
        OrderSeen?.AddRange(list.Select(n => n.From));
        int next = -1;
        void Work()
        {
            using var buffers = new Buffers();
            for (int i; _full == null && !_job.Token.IsCancellationRequested && (i = Interlocked.Increment(ref next)) < list.Count;)
            {
                var n = list[i];
                try { CopyOne(n, buffers); }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { n.Error = ex is Win32Exception w ? Say(w.NativeErrorCode) : ex.Message; if (ex is not (IOException or UnauthorizedAccessException or Win32Exception)) Log.Error("Copying " + n.From, ex); }
            }
        }
        int threads = Math.Min(list.Count, FileJob.FilesAtOnce(_tops.Where(t => !t.Windows).SelectMany(t => new[] { t.From, t.Dir })));
        var others = Enumerable.Range(1, threads - 1).Select(i => new Thread(Work) { IsBackground = true, Name = "Copy " + i }).ToList();
        others.ForEach(t => t.Start());
        Work();
        others.ForEach(t => t.Join());
        _job.Step();
        if (_full != null)
        {
            _r.Stopped = _full;
            foreach (var n in list.Where(n => !n.Done && !n.Ready && n.Error == null)) n.Error = "Not started: the target drive is full.";
        }
    }

    private void CopyOne(Node n, Buffers buffers)
    {
        _job.Step();
        _job.Current = n.From;
        long counted = 0;
        void Count(long bytes) { bytes = Math.Min(bytes, n.Work - counted); counted += bytes; _job.Add(bytes); }   // extra streams aren't in the total
        try
        {
            if (n.Parent?.Error is { } above) { n.Error = above; return; }
            if (Stat(n.From) is not { } was) { Fail(n, 2); return; }
            if (was.IsDir || (was.Attributes & Odd) != 0) { n.Error = "It became something else meanwhile."; return; }
            n.Is = was;   // from here on, the original has to stay exactly this
            string to = n.Part ?? n.To;
            int e = CopyFile(n.From, to, Count);
            if (e == Aborted || e == Cancelled) { _job.Step(); Fail(n, e); return; }
            if (e is DiskFull or NoSpace) { _full = "The target drive is full. What wasn't finished is still where it was."; n.Error = "The target drive is full."; return; }
            if (e != 0) { Fail(n, e); return; }
            Stage("copied", n.From);
            if (n.Part == null) { CheckPlain(n, was); n.Done = true; }
            else
            {
                Harden(n.Part, was, _move, full: !n.Top.Batches);
                Stage("flushed", n.From);
                if (Compare(n.From, was, n.Part, buffers, Count) is { } wrong) { n.Error = wrong; return; }
                Stage("verified", n.From);
                if (n.Replace) { n.Ready = true; return; }
                if ((e = Patiently(() => Rename(n.Part, n.To))) != 0) { Fail(n, e); n.Refused = false; return; }
                n.Done = true;
                Stage("placed", n.From);
            }
            _record?.Done(n.Index);
            // a very big job doesn't leave all of it to the end: what's been written so far goes out of the drive's cache now and then
            if (n.Top.Batches && n.Part != null && Interlocked.Add(ref _unsynced, n.Is.Size) > SyncEvery)
            {
                Interlocked.Exchange(ref _unsynced, 0);
                if (DiskFlush.Out(n.Done ? n.To : n.Part, full: true) is var x and not 0) Log.Warn($"Flushing {n.To}: {Say(x)}");   // (Settle does it again, and there it counts)
            }
        }
        finally { _job.Add(Math.Max(0, n.Work - counted), 1); }
    }

    /// <summary>A plain copy never touches its original, so size and date are enough.</summary>
    private static void CheckPlain(Node n, Found was)
    {
        var copy = Stat(n.To) ?? throw new IOException("The copy disappeared again.");
        if (Stat(n.From) is not { } now || !now.Same(was)) n.Note = "It changed while it was being copied: the copy may be older.";
        else if (copy.Size != was.Size) throw new IOException("The copy isn't the same size, don't rely on it: " + n.To);
        else if (Math.Abs((copy.Written - was.Written).TotalSeconds) > 2) n.Note = "The copy didn't keep its date.";   // FAT counts in 2 seconds
    }

    // ------------------------------------------------------------------ same drive: renames, one after another

    private void RenameItems()
    {
        foreach (var n in Nodes.Where(n => n.Rename && !n.Skipped && !n.Replace).ToList())
        {
            _job.Step();
            _job.Current = n.From;
            int e = Rename(n.From, n.To);
            if (e == 0) n.Done = true; else Fail(n, e);
            n.Refused |= e is 50 or >= 358 and <= 404;   // a cloud folder won't let it go as it is: Windows fetches it first
            _job.Add(0, 1);
        }
    }

    /// <summary>Source folders a same-drive merge left empty. RemoveDirectory never takes one that still holds something.</summary>
    private void RemoveEmptied()
    {
        foreach (var n in Nodes.Where(n => n.Top.Rename && n.Merge && !n.Skipped).Reverse().ToList())
            if (n.Error == null && RemoveFolder(n.From)) _r.RemovedFolders.Add(n.From);
        _r.RemovedFolders.Reverse();   // parents first, for undo
    }

    /// <summary>
    /// Makes new files durable where they are now: contents, dates and names. Everything of ours is on the target's disk itself
    /// before any original or old file goes anywhere. Each is written out after its last change, then one full flush per drive.
    /// A file it can't do that for gets an error, which keeps its original.
    /// </summary>
    private void Settle(List<Node> nodes)
    {
        foreach (var drive in nodes.GroupBy(n => (Place(n.Top.Dir).Serial, n.Top.Batches)))
        {
            var list = drive.ToList();
            Parallel.ForEach(list, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, FileJob.FilesAtOnce(new[] { list[0].Top.Dir })) }, n =>
            {
                if (Patiently(() => DiskFlush.Out(Now(n), full: !drive.Key.Batches)) is var e and not 0 && (drive.Key.Batches || !n.IsDir))   // FAT and shares have no flush for a folder
                    n.Error ??= "It couldn't be written out to the disk: " + Say(e);
            });
            if (!drive.Key.Batches || list.FindLast(n => n.Error == null) is not { } last) continue;
            if (Patiently(() => DiskFlush.Out(Now(last), full: true)) is var f and not 0) foreach (var n in list) n.Error ??= "It couldn't be written out to the disk: " + Say(f);
        }
        Stage("synced", "");

        static string Now(Node n) => n.Done || n.IsDir ? n.To : n.Part!;
    }

    // ------------------------------------------------------------------ replacing

    /// <summary>All new files are ready beside the old ones (or, on the same drive, are the originals) and on the disk. Then a
    /// hundred at a time: the old ones step aside, the new ones take their names, and where that fails the old one comes back.</summary>
    private void ReplaceOld()
    {
        var all = Nodes.Where(n => n.Replace && !n.Skipped && (n.Ready || n.Rename)).ToList();
        if (all.Count == 0) return;
        _job.Step();
        Settle(all.Where(n => n.Ready).ToList());
        foreach (var some in all.Where(n => n.Error == null).Chunk(100)) ReplaceSome(some, forGood: false);
        if (_binRefused.Count == 0) return;
        bool yes = _o.ReplaceForGood?.Invoke(_binRefused.Select(n => n.To).ToList()) == true;
        if (yes) foreach (var some in _binRefused.Chunk(100)) ReplaceSome(some, forGood: true);
        else foreach (var n in _binRefused) n.Error = "Not replaced: the Recycle Bin can't take the old file.";
    }

    private void ReplaceSome(IReadOnlyList<Node> some, bool forGood)
    {
        _job.Step();
        var go = new List<Node>();
        foreach (var n in some)
        {
            if (SafeStat(n.To) is not { } old || !old.Same(n.Old!.Value)) n.Error = "Not replaced: the file there changed meanwhile.";
            else if (SafeStat(n.From) is not { } now || !now.Same(n.Is)) n.Error = "Not replaced: the new file changed meanwhile.";
            else { n.Old = old; go.Add(n); _record?.Replacing(n.Index); }
        }
        if (go.Count == 0) return;
        if (_record?.Flush() == false) { go.ForEach(n => n.Error = "Not replaced: FileHub couldn't write its record of the job."); return; }
        foreach (var n in go) Stage("before old binned", n.To);
        _job.Step();

        var aside = new Dictionary<Node, string>();
        if (forGood)
            foreach (var n in go)
            {
                string held = n.To + "." + _id + ".fhold";
                if (Patiently(() => Rename(n.To, held)) is var e and not 0) n.Error = "Not replaced. The old file: " + Say(e); else aside[n] = held;
            }
        else if (SendToBin(go.Select(n => n.To).ToList()) is not var (done, left)) go.ForEach(n => n.Error = "Not replaced: sending the old file to the Recycle Bin failed." + (SafeStat(n.To) == null ? " Look for it there." : ""));
        else
        {
            var went = done.ToDictionary(d => d.From, d => d.BinPath, StringComparer.Ordinal);
            var cannot = left.Where(l => l.Why != null).Select(l => l.Path).ToHashSet(StringComparer.Ordinal);
            foreach (var n in go)
                if (went.TryGetValue(n.To, out var bin)) aside[n] = bin;
                else if (SafeStat(n.To) != null) { if (cannot.Contains(n.To)) _binRefused.Add(n); else n.Error = "Not replaced: the old file is in use or protected."; }
                else n.Error = "The old file is gone, and FileHub can't tell where to.";
        }
        foreach (var (n, where) in aside) _record?.OldAside(n.Index, where);
        _record?.Flush();

        foreach (var (n, where) in aside)
        {
            Stage("old binned", n.To);
            _job.Current = n.To;
            int e = _job.Token.IsCancellationRequested ? Cancelled : Patiently(() => Rename(n.Part ?? n.From, n.To));
            if (e == 0) { n.Done = true; _record?.Done(n.Index); Stage("replaced", n.To); continue; }
            int back = forGood ? Patiently(() => Rename(where, n.To)) : PutBack(where, n.To);
            n.Error = back == 0 ? "Not replaced, the old file is back. " + Say(e) : $"Not replaced, and the old file couldn't be put back: it's {(forGood ? "now called " + where : "in the Recycle Bin")}. {Say(back)}";
        }
        var replaced = aside.Where(a => a.Key.Done).ToList();
        if (forGood) Settle(replaced.Select(a => a.Key).ToList());   // the new names are on the disk before the old files are gone for good
        foreach (var (n, where) in replaced)
        {
            string? why = !forGood ? null : n.Error != null ? "the new one couldn't be written out to the disk." : DeleteFile(where, n.Old!.Value);
            if (why != null) { _r.Notes.Add($"The old {n.To} is still there as {where}: {why}"); continue; }
            if (forGood) _r.ForGood.Add(n.To + " (the replaced file)");
            _r.Replaced.Add((n.To, forGood ? null : where));
        }
        _job.Step();
    }

    /// <summary>Null when it broke off, and nobody can say what it did: then nothing is deleted on its word.</summary>
    private (List<(string From, string BinPath)> Done, List<(string Path, string? Why)> Left)? SendToBin(IReadOnlyList<string> paths)
    {
        try { return _o.Bin(paths); }
        catch (Exception ex) { Log.Error("Recycle Bin", ex); return null; }
    }

    /// <summary>Takes one item back out of the bin to exactly where it was, never over something else; 0 or the Windows error.</summary>
    internal static int PutBack(string binPath, string original)
    {
        var item = RecycleBin.ForDataPath(binPath);
        int e = Patiently(() => Rename(binPath, original));
        if (e == 0 && item != null) try { File.Delete(item.InfoPath); } catch (Exception ex) { Log.Warn("Recycle Bin record: " + ex.Message); }
        return e;
    }

    // ------------------------------------------------------------------ after the files

    /// <summary>
    /// What this engine leaves alone goes to Windows' own: items with cloud-only files in them, moves (and copies onto something)
    /// of items with links, and single files it was
    /// refused (in use, needs an administrator). A MOVE done there has no safety net of ours: Windows copies and deletes without
    /// reading back. So only these few go, each by itself, and a file that would replace another never does.
    /// </summary>
    private void HandToWindows()
    {
        // Windows writes over what's there without the bin, so what would replace something isn't given to it
        foreach (var t in _tops.Where(t => t.Windows && Clashes(t.From, t.To)))
            t.Error = "It has links or cloud-only files in it, which only Windows' engine copies, and that would replace files there without the Recycle Bin. Rename one of them first.";
        var whole = _tops.Where(t => t.Windows && t.Error == null).ToList();
        foreach (var byDir in whole.GroupBy(t => (t.Dir.ToUpperInvariant(), Same: string.Equals(t.Name, Path.GetFileName(t.From), StringComparison.OrdinalIgnoreCase))))
        {
            _job.Step();
            var list = byDir.Select(t => (t.From, t.To)).ToList();
            var before = byDir.Where(t => SafeStat(t.To) != null).ToHashSet();
            bool ok = _o.Windows?.Invoke(_move, byDir.Key.Same, list) == true;
            foreach (var t in byDir)
            {
                bool there = SafeStat(t.To) != null, left = SafeStat(t.From) == null;
                if (_move ? left && there : ok && there)
                {
                    if (_move) _r.MergedByWindows.Add((t.From, t.To));
                    if (before.Contains(t)) _r.Notes.Add($"{t.To}: Windows merged this one, so FileHub's Undo leaves it.");
                    else (_move ? _r.Renamed : _r.Made).Add((t.From, t.To));
                    if (!_move && _o.CheckCopies) _r.Notes.Add($"{t.To}: {NotChecked}");
                }
                else t.Error = _o.Windows == null ? "It has links or cloud-only files in it, which are left to Windows." : "Windows didn't finish it.";
            }
        }
        var files = Nodes.Where(n => n.Refused && !n.Replace && !n.Skipped && n.Parent?.Error == null).ToList();
        if (files.Count == 0 || _o.Windows == null) return;
        _job.Step();
        _o.Windows(_move, false, files.Select(n => (n.From, n.To)).ToList());
        foreach (var n in files)
        {
            var there = SafeStat(n.To);
            var left = SafeStat(n.From);
            if (there == null || (_move ? left != null : left is not { } s || !n.IsDir && s.Size != there.Value.Size)) continue;
            n.Done = true; n.Error = null; n.Gone = _move;
            if (!_move && _o.CheckCopies) n.Note = NotChecked;
            if (_move && !n.Rename) _r.Renamed.Add((n.From, n.To));
        }
    }

    /// <summary>Whether putting an item there would meet a file of the same name (folders just merge). In doubt: yes.</summary>
    private static bool Clashes(string from, string to)
    {
        try
        {
            if (Stat(to) is not { } there || SameFile(from, to)) return false;
            if (Stat(from) is not { } it) return false;
            if (!it.IsDir || !there.IsDir || ((it.Attributes | there.Attributes) & FileAttributes.ReparsePoint) != 0) return true;
            return List(from).Any(c => Clashes(from + "\\" + c.Name, to + "\\" + c.Name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    internal static Found? SafeStat(string path) { try { return Stat(path); } catch (IOException) { return null; } }

    /// <summary>Folders get their dates and attributes last: every file put in one changes them.</summary>
    private void FinishFolders()
    {
        for (int i = _folders.Count - 1; i >= 0; i--)
        {
            var n = _folders[i];
            try
            {
                if (_move) Directory.SetCreationTimeUtc(Long(n.To), n.Is.Created);
                Directory.SetLastWriteTimeUtc(Long(n.To), n.Is.Written);
                var a = n.Is.Attributes & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.NotContentIndexed);
                if (a != 0) File.SetAttributes(Long(n.To), a | FileAttributes.Directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Folder dates of {n.To}: {ex.Message}"); }
        }
        _folders.Clear();
    }

    /// <summary>Takes away this run's own temporary files that never got their name. Each has this run's random mark in it.</summary>
    private void DropParts()
    {
        foreach (var t in _tops) foreach (var n in t.All)
            if (n.Part is { } part && !n.Done && SafeStat(part) is { } p && DeleteFile(part, p) is { } why) _r.Notes.Add($"A temporary file is left: {part} ({why})");
    }
}
