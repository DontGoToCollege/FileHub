using System.IO;

namespace FileHub.Core.Shell;

/// <summary>FastCopy's plan, made before anything is touched: folders to make, files, renames, clashes, and what only Windows' engine can do.</summary>
public sealed partial class FastCopy
{
    /// <summary>Links and junctions, and files that are only in the cloud (offline, recall on open, recall on data access).</summary>
    private const FileAttributes Odd = FileAttributes.ReparsePoint | (FileAttributes)(0x1000 | 0x40000 | 0x400000);
    internal const long Big = 8 << 20;

    /// <summary>One of the items asked for.</summary>
    private sealed class Top
    {
        public required string From, Dir, Name;
        public readonly List<Node> All = new();   // parents before their contents
        public bool Rename;
        public bool Fresh;                         // a copy to a name that's free: links inside can be done here
        /// <summary>Its target takes one flush for many files; else each gets its own.</summary>
        public bool Batches;
        /// <summary>Left whole to Windows' engine.</summary>
        public bool Windows;
        public string? Error;
        public string To => Dir + "\\" + Name;
    }

    /// <summary>A file or folder of the plan.</summary>
    private sealed class Node
    {
        public required Top Top;
        public Node? Parent;
        public required string From, Name, To;
        public required Found Is;          // the original as it was planned, then as it was copied
        public Found? Old;                 // what has its name at the target
        public readonly List<Node> Children = new();
        public bool IsDir => Is.IsDir;
        public bool Merge;                 // a folder that's at the target already
        public bool Rename, Skip, Replace;
        public int Index;                  // in the record
        public string? Part;               // the temporary name it's copied to until it's proven
        public bool Ready;                 // proven under its temporary name, waiting to replace the old file
        public bool Done;                  // at its new place (and proven, for a move or replace)
        public bool Made;                  // a folder this run made
        public bool Gone;                  // its original has been let go
        public bool Refused;               // access denied or in use: Windows' engine may ask or elevate
        public string? Error, Note;
        public bool Skipped => Skip || Parent?.Skipped == true;
        /// <summary>Bytes to work through: a proven copy is read back too.</summary>
        public long Work => Part != null ? Is.Size * 2 : Is.Size;
    }

    private readonly HashSet<string> _taken = new(StringComparer.OrdinalIgnoreCase);   // every target path of the plan
    private readonly List<Node> _clashes = new();
    private readonly Dictionary<string, (string? Real, uint Serial, bool Batches)> _places = new(StringComparer.OrdinalIgnoreCase);

    private void Plan(IReadOnlyList<(string From, string To)> items)
    {
        foreach (var (f, t) in items.DistinctBy(i => i.From.TrimEnd('\\'), StringComparer.Ordinal))
        {
            _job.Step();
            string from = f.TrimEnd('\\'), to = t.TrimEnd('\\');
            var top = new Top { From = from, Dir = Path.GetDirectoryName(to) is { } d ? d.TrimEnd('\\') : "", Name = Path.GetFileName(to) };
            _tops.Add(top);
            try
            {
                if (!IsPlain(from) || !IsPlain(to) || top.Dir.Length == 0) { top.Windows = true; continue; }
                if (Stat(from) is not { } info) { top.Error = "It isn't there any more."; continue; }
                if ((info.Attributes & Odd) != 0) { top.Windows = true; continue; }
                var target = Place(top.Dir);
                if (info.IsDir && target.Real != null && Place(from).Real is { } real && Inside(target.Real, real)) { top.Error = "The target folder is inside it."; continue; }
                top.Batches = target.Batches;
                // the same letter can still be two drives (one mounted in a folder), so the drives' own numbers have the last word
                top.Rename = _move && !_o.AsOtherDrive && FileOperations.SameVolume(from, to) && Place(Path.GetDirectoryName(from)!).Serial == target.Serial;
                top.Fresh = !_move && Stat(top.To) == null;
                if (!Visit(top, null, from, top.Name, info, mayExist: true)){ top.Windows = true; _clashes.RemoveAll(n => n.Top == top); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { top.Error = ex.Message; }
        }
    }

    /// <summary>A folder's real path (links, junctions and made-up drive letters followed), its drive's number and whether that drive batches flushes; for one that isn't there yet, its nearest parent's.</summary>
    private (string? Real, uint Serial, bool Batches) Place(string dir)
    {
        if (_places.TryGetValue(dir, out var p)) return p;
        string? at = dir;
        while (at != null && Stat(at.EndsWith(':') ? at + "\\" : at) == null) at = Path.GetDirectoryName(at);
        return _places[dir] = at == null ? default : RealPlace(at.EndsWith(':') ? at + "\\" : at);
    }

    /// <summary>Adds an item and all that's in it; false when something in there is for Windows' engine only.</summary>
    private bool Visit(Top top, Node? parent, string from, string name, Found info, bool mayExist)
    {
        // moves, and copies that may meet something, leave links to Windows' engine; a cloud-only file always
        if (!top.Rename && (info.Attributes & Odd) != 0 && !(top.Fresh && parent != null && Linked(ref from, ref info))) return false;
        var n = new Node { Top = top, Parent = parent, From = from, Name = name, Is = info, To = (parent?.To ?? top.Dir) + "\\" + name };
        top.All.Add(n);
        parent?.Children.Add(n);
        bool claimed = !_taken.Add(n.To);   // two items of this job with one name: both are kept
        n.Old = mayExist || claimed ? Stat(n.To) : null;
        if (n.Old is { } old && !claimed)
        {
            if (SameFile(from, n.To))
            {
                if (_move && string.Equals(from, n.To, StringComparison.OrdinalIgnoreCase)) n.Rename = true;   // only its capitals change
                else if (_move) { n.Skip = true; n.Note = "It's there already."; }
                else Rename(n);
                if (n.Rename || n.Skip) return true;
            }
            else if (info.IsDir && old.IsDir && ((info.Attributes | old.Attributes) & FileAttributes.ReparsePoint) == 0) n.Merge = true;
            else { n.Is = Stat(from) ?? info; _clashes.Add(n); }   // a folder's list can be behind on a file's size and date
        }
        else if (claimed) Rename(n);

        if (top.Rename && !n.Merge) { n.Rename = true; return true; }
        if (!info.IsDir || (info.Attributes & FileAttributes.ReparsePoint) != 0) return true;   // a folder link is never entered
        _job.Step();
        List<(string Name, Found Is)> inside;
        try { inside = List(from); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { n.Error = "Couldn't be read: " + ex.Message; return true; }
        foreach (var (child, what) in inside)
            if (!Visit(top, n, from + "\\" + child, child, what, n.Merge)) return false;
        return true;

        void Rename(Node node) { _taken.Remove(node.To); if (claimed) _taken.Add(node.To); Rebase(node); }
    }

    /// <summary>
    /// A link inside a folder being copied, the way Windows' engine copies one there (tried 2026-12-24): a folder link becomes an
    /// empty folder with the link's attributes and its target's date, a file link the file it points to. False for any other odd
    /// thing (cloud files, mounted drives, network targets) and for a link that leads nowhere: Windows' engine gets the whole item.
    /// </summary>
    private static bool Linked(ref string from, ref Found info)
    {
        if ((info.Attributes & Odd) != FileAttributes.ReparsePoint) return false;
        // a hidden system folder link (the old "My Documents" kind) Windows leaves out altogether: left to it
        if (info.IsDir && (info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == (FileAttributes.Hidden | FileAttributes.System)) return false;
        try
        {
            FileSystemInfo link = info.IsDir ? new DirectoryInfo(Long(from)) : new FileInfo(Long(from));
            if (link.LinkTarget is not { } to || to.Contains("Volume{")) return false;   // null: not a symlink or junction
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        if (RealPlace(from).Real is not { Length: > 6 } real || real[5] != ':') return false;   // \\?\X:\...
        if (SafeStat(real[4..]) is not { } end || end.IsDir != info.IsDir || (end.Attributes & Odd) != 0) return false;
        if (info.IsDir) info = info with { Written = end.Written };
        else (from, info) = (real[4..], end);
        return true;
    }

    /// <summary>Gives an item the first free name like "name (2).ext", and moves what's in it along.</summary>
    private void Rebase(Node n)
    {
        string dir = n.Parent?.To ?? n.Top.Dir;
        n.Name = FreeName(n.Name, n.IsDir, s => _taken.Contains(dir + "\\" + s) || Stat(dir + "\\" + s) != null);
        n.To = dir + "\\" + n.Name;
        n.Old = null;
        _taken.Add(n.To);
        Follow(n);

        void Follow(Node p) { foreach (var c in p.Children) { _taken.Remove(c.To); c.To = p.To + "\\" + c.Name; _taken.Add(c.To); Follow(c); } }
    }

    internal static string FreeName(string name, bool folder, Func<string, bool> taken)
    {
        string ext = folder ? "" : Path.GetExtension(name), stem = name[..(name.Length - ext.Length)];
        for (int k = 2; ; k++) if ($"{stem} ({k}){ext}" is var s && !taken(s)) return s;
    }

    /// <summary>One question for every clash; false (nothing touched) when it's cancelled.</summary>
    private bool AskClashes()
    {
        if (_clashes.Count == 0) return true;
        var asked = _clashes.Select(n => new FileClash
        {
            From = n.From, To = n.To, Size = n.Is.Size, Written = n.Is.Written, IsFolder = n.IsDir, OldSize = n.Old!.Value.Size, OldWritten = n.Old.Value.Written, OldIsFolder = n.Old.Value.IsDir,
            CanReplace = !n.IsDir && !n.Old.Value.IsDir && (n.Old.Value.Attributes & FileAttributes.ReparsePoint) == 0,
        }).ToList();
        if (_o.Clashes != null && !_o.Clashes(asked)) { _r.Cancelled = true; return false; }
        for (int i = 0; i < asked.Count; i++)
        {
            var n = _clashes[i];
            if (asked[i].Answer == ClashAnswer.KeepBoth) Rebase(n);
            else if (asked[i].Answer == ClashAnswer.Replace && asked[i].CanReplace) n.Replace = true;
            else n.Skip = true;
        }
        return true;
    }

    /// <summary>Whether everything fits, asked before the first byte. A drive that won't say is tried.</summary>
    private bool HasRoom()
    {
        foreach (var g in Nodes.Where(n => !n.IsDir && !n.Rename && !n.Skipped).GroupBy(n => n.Top.Dir, StringComparer.OrdinalIgnoreCase)
                               .GroupBy(g => Place(g.Key).Serial))
        {
            long need = g.Sum(d => d.Sum(n => (n.Is.Size + 4095) / 4096 * 4096));
            string dir = g.First().Key;
            if (need == 0 || _o.FreeSpace(dir) is not { } free || need <= free) continue;
            _r.Stopped = $"There isn't enough room on {Path.GetPathRoot(dir)?.TrimEnd('\\')}: this needs {Search.SizeRange.Format(need)} and {Search.SizeRange.Format(free)} is free. Nothing was {(_move ? "moved" : "copied")}.";
            return false;
        }
        return true;
    }

    /// <summary>Big files first; small ones a folder at a time in turn, because threads writing into one folder wait for each other.</summary>
    private static List<Node> Order(IEnumerable<Node> files)
    {
        var all = files.ToList();
        var order = all.Where(n => n.Is.Size > Big).OrderByDescending(n => n.Is.Size).ToList();
        var folders = all.Where(n => n.Is.Size <= Big).GroupBy(n => n.Parent).Select(g => g.ToList()).ToList();
        for (int i = 0; folders.Count > 0; i++)
        {
            folders.RemoveAll(f => f.Count <= i);
            foreach (var f in folders) order.Add(f[i]);
        }
        return order;
    }

    private string PartName(Node n)
    {
        string name = n.Name.Length > 225 ? n.Name[..200] + "~" + n.Index : n.Name;   // a name is at most 255 characters
        return n.To[..^n.Name.Length] + name + "." + _id + ".fhpart";
    }
}
