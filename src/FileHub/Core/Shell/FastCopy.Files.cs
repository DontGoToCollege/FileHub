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

    private static string Say(int error) => error switch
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
                Harden(n.Part, was, _move);
                Stage("flushed", n.From);
                if (Compare(n.From, was, n.Part, buffers, Count) is { } wrong) { n.Error = wrong; return; }
                Stage("verified", n.From);
                if (n.Replace) { n.Ready = true; return; }
                if ((e = Patiently(() => Rename(n.Part, n.To))) != 0) { Fail(n, e); n.Refused = false; return; }
                n.Done = true;
                Stage("placed", n.From);
            }
            _record?.Done(n.Index);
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

    // ------------------------------------------------------------------ replacing

    private void ReplaceOld()
    {
        foreach (var n in Nodes.Where(n => n.Replace && !n.Skipped && (n.Ready || n.Rename)).ToList()) ReplaceOne(n, forGood: false);
        if (_binRefused.Count == 0) return;
        bool yes = _o.ReplaceForGood?.Invoke(_binRefused.Select(n => n.To).ToList()) == true;
        foreach (var n in _binRefused)
            if (yes) ReplaceOne(n, forGood: true); else n.Error = "Not replaced: the Recycle Bin can't take the old file.";
    }

    /// <summary>The new file is ready beside the old one (or, on the same drive, is the original): the old one steps aside, the
    /// new one takes its name, and if that fails the old one comes back.</summary>
    private void ReplaceOne(Node n, bool forGood)
    {
        _job.Step();
        _job.Current = n.To;
        string fresh = n.Part ?? n.From;
        if (Stat(n.To) is not { } old || !old.Same(n.Old!.Value)) { n.Error = "Not replaced: the file there changed meanwhile."; return; }
        if (Stat(n.From) is not { } now || !now.Same(n.Is)) { n.Error = "Not replaced: the new file changed meanwhile."; return; }
        _record?.Replacing(n.Index);
        Stage("before old binned", n.To);
        string aside;
        if (forGood)
        {
            aside = n.To + "." + _id + ".fhold";
            if (Patiently(() => Rename(n.To, aside)) is var moved and not 0) { n.Error = "Not replaced. The old file: " + Say(moved); return; }
        }
        else
        {
            if (SendToBin(new[] { n.To }) is not var (done, _)) { n.Error = "Not replaced: sending the old file to the Recycle Bin failed."; return; }
            if (done.Count == 0)
            {
                if (Stat(n.To) != null) _binRefused.Add(n); else n.Error = "The old file is gone, and FileHub can't tell where to.";
                return;
            }
            aside = done[0].BinPath;
        }
        _record?.OldAside(n.Index, aside);
        Stage("old binned", n.To);
        int e = _job.Token.IsCancellationRequested ? Cancelled : Patiently(() => Rename(fresh, n.To));
        if (e != 0)
        {
            int back = forGood ? Patiently(() => Rename(aside, n.To)) : PutBack(aside, n.To);
            n.Error = back == 0 ? "Not replaced, the old file is back. " + Say(e) : $"Not replaced, and the old file couldn't be put back: it's {(forGood ? "now called " + aside : "in the Recycle Bin")}. {Say(back)}";
            _job.Step();
            return;
        }
        n.Done = true;
        _record?.Done(n.Index);
        Stage("replaced", n.To);
        if (forGood && DeleteFile(aside, old) is { } why) { _r.Notes.Add($"The old {n.To} is still there as {aside}: {why}"); return; }
        if (forGood) _r.ForGood.Add(n.To + " (the replaced file)");
        _r.Replaced.Add((n.To, forGood ? null : aside));
    }

    /// <summary>Null when it broke off, and nobody can say what it did: then nothing is deleted on its word.</summary>
    private (List<(string From, string BinPath)> Done, List<string> Left)? SendToBin(IReadOnlyList<string> paths)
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
    /// What this engine leaves alone goes to Windows' own: items with links or cloud-only files in them, and single files it was
    /// refused (in use, needs an administrator). A MOVE done there has no safety net of ours: Windows copies and deletes without
    /// reading back. So only these few go, each by itself, and a file that would replace another never does.
    /// </summary>
    private void HandToWindows()
    {
        var whole = _tops.Where(t => t.Windows).ToList();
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
            if (_move && !n.Rename) _r.Renamed.Add((n.From, n.To));
        }
    }

    private static Found? SafeStat(string path) { try { return Stat(path); } catch (IOException) { return null; } }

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
