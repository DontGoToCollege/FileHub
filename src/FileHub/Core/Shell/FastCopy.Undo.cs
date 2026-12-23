using System.IO;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>Taking a copy or move back, from the exact list of what it did.</summary>
public sealed partial class FastCopy
{
    /// <summary>
    /// A copy: what was made goes to the bin and replaced files come back. A move: originals come back first (out of the bin, by
    /// rename, or moved back), and only a copy whose original is there again goes to the bin. Returns what went back, and what's left to
    /// delete by asking (the bin couldn't take it).
    /// </summary>
    public static (List<(string From, string To)> Back, List<string> Left, List<(string Path, string Why)> NotDone, bool Any) Undo(FileJob job, FastResult r, bool move, FastCopyOptions o)
    {
        var back = new List<(string, string)>();
        var files = r.Made.ToList();
        var replaced = r.Replaced.ToDictionary(x => x.To, x => x.Bin, StringComparer.OrdinalIgnoreCase);
        var notDone = new List<(string, string)>();
        bool any = false;
        if (move)
        {
            foreach (var dir in r.RemovedFolders) MakeFolder(dir);
            foreach (var (from, to, bin) in r.Moved)
                if (bin != null && SafeStat(from) == null)
                {
                    try { Directory.CreateDirectory(Long(Path.GetDirectoryName(from)!)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                    if (PutBack(bin, from) is var e and not 0) notDone.Add((from, "It couldn't be taken back out of the Recycle Bin: " + Say(e))); else { back.Add((to, from)); any = true; }
                }
            foreach (var (from, _) in r.MadeFolders) if (SafeStat(from) == null) MakeFolder(from);
            // no original in the bin (it went for good, by rename, or with Windows' engine): the item itself goes back the way it came
            var again = r.Renamed.Concat(files).DistinctBy(f => f.To, StringComparer.OrdinalIgnoreCase)
                         .Where(f => SafeStat(f.To) != null && (SafeStat(f.From) == null || string.Equals(f.From, f.To, StringComparison.OrdinalIgnoreCase))).ToList();
            if (again.Count > 0)
            {
                var redo = Run(job, true, again.Select(a => (a.To, a.From)).ToList(), o);
                back.AddRange(redo.Renamed); back.AddRange(redo.Moved.Select(m => (m.From, m.To)));
                any |= redo.Changed;
                notDone.AddRange(redo.NotDone);
            }
            files.RemoveAll(f => SafeStat(f.From) is not { } original || SafeStat(f.To) is not { } copy || original.Size != copy.Size || Math.Abs((original.Written - copy.Written).TotalSeconds) > 2);   // a copy worked on since stays
        }
        // a new file that replaced one for good stays: there's no old one to come back
        files.RemoveAll(f => replaced.TryGetValue(f.To, out var bin) && bin == null);

        var made = files.Select(f => f.To).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folders = r.MadeFolders.Where(f => !move || SafeStat(f.From) != null).Select(f => f.To).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var parts = new List<string>();
        foreach (var p in folders.Concat(made).Where(p => !folders.Contains(Path.GetDirectoryName(p)!)).ToList())
            try { AllMade(p, made, folders, parts); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Undo of {p}: {ex.Message}"); }
        var left = new List<string>();
        if (parts.Count > 0)
        {
            var sent = o.Bin(parts);
            left = sent.Left.Select(l => l.Path).ToList();
            any |= sent.Done.Count > 0;
        }
        if (move) foreach (var f in r.MadeFolders.AsEnumerable().Reverse()) if (SafeStat(f.To) != null) RemoveFolder(f.To);   // only the empty ones go
        foreach (var (to, bin) in r.Replaced)
            if (bin != null && SafeStat(to) == null && PutBack(bin, to) == 0) any = true;
        return (back, left, notDone, any);
    }

    /// <summary>The biggest pieces that hold nothing but what the copy made: a folder someone put something else in is taken apart, and that stays.</summary>
    private static bool AllMade(string path, HashSet<string> files, HashSet<string> folders, List<string> parts)
    {
        if (Stat(path) is not { } f) return true;
        if (!f.IsDir) { if (!files.Contains(path)) return false; parts.Add(path); return true; }
        if (!folders.Contains(path) && !files.Contains(path)) return false;   // (files also has whole folders Windows' engine copied)
        int mark = parts.Count;
        bool all = true;
        if (!files.Contains(path)) foreach (var (name, _) in List(path)) all &= AllMade(path + "\\" + name, files, folders, parts);
        if (all) { parts.RemoveRange(mark, parts.Count - mark); parts.Add(path); }
        return all;
    }
}
