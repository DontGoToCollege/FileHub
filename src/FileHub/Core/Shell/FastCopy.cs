using System.IO;
using FileHub.Platform;

namespace FileHub.Core.Shell;

public enum ClashAnswer { Skip, Replace, KeepBoth }

/// <summary>Something already has the name an item is about to take. CanReplace: both are files (a folder is never replaced).</summary>
public sealed class FileClash
{
    public required string From { get; init; }
    public required string To { get; init; }
    public long Size { get; init; }
    public long OldSize { get; init; }
    public DateTime Written { get; init; }
    public DateTime OldWritten { get; init; }
    public bool IsFolder { get; init; }
    public bool OldIsFolder { get; init; }
    public bool CanReplace { get; init; }
    public ClashAnswer Answer { get; set; }
}

/// <summary>What a copy or move did: enough to report it and to take it back exactly.</summary>
public sealed class FastResult
{
    /// <summary>Files and folders made at the target, each with where it was copied from.</summary>
    public List<(string From, string To)> Made { get; } = new();
    public List<(string From, string To)> MadeFolders { get; } = new();
    /// <summary>Items that went as they are: by a plain rename (same drive), or moved by Windows' engine to a name that was free.</summary>
    public List<(string From, string To)> Renamed { get; } = new();
    /// <summary>Items Windows' engine moved into a folder that was there already.</summary>
    public List<(string From, string To)> MergedByWindows { get; } = new();
    /// <summary>Originals let go after their copies were proven; Bin is their $R path, null when deleted for good.</summary>
    public List<(string From, string To, string? Bin)> Moved { get; } = new();
    /// <summary>Files that took an old one's place; Bin is the old one's $R path, null when it was deleted for good.</summary>
    public List<(string To, string? Bin)> Replaced { get; } = new();
    /// <summary>Emptied source folders taken away after a same-drive merge.</summary>
    public List<string> RemovedFolders { get; } = new();
    public List<(string Path, string Why)> NotDone { get; } = new();
    /// <summary>Proven originals (and replaced files) the Recycle Bin couldn't take: gone for good.</summary>
    public List<string> ForGood { get; } = new();
    public List<string> Notes { get; } = new();
    public int Skipped { get; set; }
    public bool Cancelled { get; set; }
    /// <summary>Why the whole job stopped or never started (no room), else null.</summary>
    public string? Stopped { get; set; }

    public bool Ok => !Cancelled && Stopped == null && NotDone.Count == 0;
    public bool Changed => Made.Count + MadeFolders.Count + Renamed.Count + Moved.Count > 0;
}

/// <summary>What a run asks and uses; the defaults are the real ones, the self-checks put their own in.</summary>
public sealed class FastCopyOptions
{
    /// <summary>Fills in each clash's answer; false cancels the job before anything is touched. Null: skip them all.</summary>
    public Func<List<FileClash>, bool>? Clashes { get; init; }
    /// <summary>These old files can't go to the bin: replace them for good? Null: no.</summary>
    public Func<List<string>, bool>? ReplaceForGood { get; init; }
    /// <summary>Windows' engine for what this one leaves alone (move, whole items or single files, from and to); null: it's listed as not done.</summary>
    public Func<bool, bool, List<(string From, string To)>, bool>? Windows { get; init; }
    /// <summary>Left's Why is null for what the bin could take but wouldn't go: that is never deleted for good.</summary>
    public Func<IReadOnlyList<string>, (List<(string From, string BinPath)> Done, List<(string Path, string? Why)> Left)> Bin { get; init; } = p => RecycleBin.Send(p);
    public Func<string, long?> FreeSpace { get; init; } = FastCopy.FreeSpaceAt;
    public string RecordDir { get; init; } = FileRecord.Dir;
    /// <summary>Called at each named stage with the file it's at: --filework's stop and the self-checks.</summary>
    public Action<string, string>? Stage { get; init; }
    /// <summary>Treats a move as one to another drive, for checks on a PC with one drive.</summary>
    public bool AsOtherDrive { get; init; }
    /// <summary>A plain copy is read back from the disk and compared too, as a move to another drive always is.</summary>
    public bool CheckCopies { get; init; }
}

/// <summary>
/// FileHub's own copy and move. Nothing is removed until its replacement is proven good, and even then it goes to the
/// Recycle Bin: a move to another drive copies, flushes, reads the copy back from the disk and compares every byte before
/// the original goes; a replaced file goes to the bin only once the new one is ready beside it. Any error or doubt leaves
/// the original where it is and lists it. One instance is one run (docs\plans\speed.md, "Safety net").
/// </summary>
public sealed partial class FastCopy
{
    private readonly FileJob _job;
    private readonly bool _move;
    private readonly FastCopyOptions _o;
    private readonly string _id = Guid.NewGuid().ToString("N")[..8];
    private readonly List<Top> _tops = new();
    private readonly FastResult _r = new();
    private FileRecord? _record;
    /// <summary>--selftest looks at the order files start in.</summary>
    internal static List<string>? OrderSeen;

    private FastCopy(FileJob job, bool move, FastCopyOptions options) { _job = job; _move = move; _o = options; }

    /// <summary>Copies or moves each item to the exact path given for it. Never throws for a file's trouble: the result lists it.</summary>
    public static FastResult Run(FileJob job, bool move, IReadOnlyList<(string From, string To)> items, FastCopyOptions options)
        => new FastCopy(job, move, options).Go(items);

    private IEnumerable<Node> Nodes => _tops.Where(t => !t.Windows && t.Error == null).SelectMany(t => t.All);

    private FastResult Go(IReadOnlyList<(string From, string To)> items)
    {
        bool ended = false;
        try
        {
            Plan(items);
            Stage("planned", "");
            if (AskClashes() && HasRoom())
            {
                Start();
                MakeFolders();
                CopyFiles();
                RenameItems();
                ReplaceOld();
                HandToWindows();
                FinishFolders();
                if (_move) { RemoveEmptied(); LetGo(); }
            }
            ended = true;
        }
        catch (OperationCanceledException) { _r.Cancelled = ended = true; FinishFolders(); }
        finally
        {
            DropParts();
            // Windows is shutting down, or this run broke off: the record stays, so the next start can say what happened
            if (ended && !(_r.Cancelled && App.WindowsClosing)) _record?.End(); else _record?.Dispose();
        }
        Collect();
        return _r;
    }

    private void Stage(string stage, string path) => _o.Stage?.Invoke(stage, path);

    /// <summary>The record goes to the disk before the first byte does. Plain renames need none: each file is always at one of its two places.</summary>
    private void Start()
    {
        var work = Nodes.Where(n => !n.Skipped && !n.IsDir && (!n.Rename || n.Replace)).ToList();
        for (int i = 0; i < work.Count; i++)
        {
            work[i].Index = i;
            if (!work[i].Rename && (_move || work[i].Replace || _o.CheckCopies)) work[i].Part = PartName(work[i]);
        }
        var renames = Nodes.Count(n => n.Rename && !n.Skipped);
        _job.TotalItems = Nodes.Count(n => !n.IsDir && !n.Rename && !n.Skipped) + renames;
        _job.TotalBytes = Nodes.Where(n => !n.IsDir && !n.Rename && !n.Skipped).Sum(n => n.Work);
        if (work.Count == 0) return;
        try { _record = FileRecord.Start(_o.RecordDir, _id, _move, work.Select(n => (n.From, n.To, n.Part, n.Replace))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // a plain copy can't harm anything; a move or a replace doesn't start without its record
            Log.Warn("File work record couldn't be written: " + ex.Message);
            if (work.Any(n => _move || n.Replace)) { _r.Stopped = "FileHub couldn't write its record of the job (" + ex.Message.TrimEnd('.') + "), so nothing was started."; throw new OperationCanceledException(); }
        }
        Stage("recorded", "");
    }

    /// <summary>Everything the run did and didn't do, for the report, undo and tags.</summary>
    private void Collect()
    {
        foreach (var t in _tops)
        {
            if (t.Error != null) _r.NotDone.Add((t.From, t.Error));
            if (t.Windows) continue;
            foreach (var n in t.All)
            {
                if (n.Skip) _r.Skipped++;
                if (n.Error != null) _r.NotDone.Add((n.From, n.Error));
                if (n.Note != null) _r.Notes.Add($"{n.From}: {n.Note}");
                if (n.Rename) { if (n.Done) _r.Renamed.Add((n.From, n.To)); }
                else if (n.IsDir) { if (n.Made) _r.MadeFolders.Add((n.From, n.To)); }
                else if (n.Done) _r.Made.Add((n.From, n.To));
            }
        }
        if (_move && _r.Made.Count > 0)
        {
            int both = Nodes.Count(n => n.Done && !n.IsDir && !n.Rename && !n.Gone);
            if (both > 0) _r.Notes.Add(both == 1 ? "One file was copied to its new place, but its original stayed too." : $"{both} files were copied to their new place, but their originals stayed too.");
        }
    }
}
