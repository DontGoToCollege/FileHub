using System.IO;

namespace FileHub.Core.Shell;

/// <summary>The last step of a move to another drive: which originals may go, and letting them go. Only what was proven goes, to the Recycle Bin.</summary>
public sealed partial class FastCopy
{
    private void LetGo()
    {
        _job.Step();
        Settle(Nodes.Where(n => !n.Top.Rename && !n.Rename && (n.Made || n.Done && !n.Gone && n.Part != null)).ToList());
        var go = new List<Node>();
        foreach (var t in _tops.Where(t => !t.Windows && t.Error == null && !t.Rename && t.All is [{ Rename: false, Skip: false }, ..]))
        {
            _job.Step();
            if (t.All.FirstOrDefault(n => n.Error != null && n.Parent != null) is { } failed) { t.Error = $"It stayed, because not everything in it could be moved ({Path.GetFileName(failed.From)})."; continue; }
            if (t.All[0].Error != null) continue;
            var parts = new List<Node>();
            string? doubt = null;
            try { Whole(t.All[0], parts, ref doubt); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { doubt = ex.Message; }
            if (doubt != null) t.Error = "It stayed: " + doubt; else go.AddRange(parts);
        }
        if (go.Count == 0) return;
        if (_record?.Flush() == false) { go.ForEach(n => n.Top.Error = "It was copied, but FileHub couldn't write its record of the job, so the original stayed."); return; }
        Stage("before source binned", go[0].From);
        _job.Step();

        // a folder that wouldn't go (something in it is open somewhere) is taken apart: its pieces go to the bin one by one, level by level
        var apart = new List<Node>();
        for (var now = go; now.Count > 0;)
        {
            _job.Step();
            if (SendToBin(now.Select(n => n.From).ToList()) is not var (done, left))
            {
                foreach (var n in now) n.Top.Error = "It was copied, but sending the original to the Recycle Bin failed.";
                return;
            }
            var byPath = now.ToDictionary(n => n.From, StringComparer.Ordinal);
            foreach (var (from, bin) in done) if (byPath.Remove(from, out var n)) Went(n, bin);
            Stage("source binned", go[0].From);
            now = new();
            foreach (var (from, cannot) in left)
            {
                _job.Step();
                if (!byPath.Remove(from, out var n)) continue;
                if (cannot == null)   // the bin could take it, so it's never deleted for good
                {
                    if (n.IsDir) { apart.Add(n); now.AddRange(n.Children.Where(c => !c.Gone)); }
                    else n.Top.Error ??= $"It was copied, but {Path.GetFileName(from)} is in use or protected, so it stayed.";
                    continue;
                }
                // no bin there, or no room in it: every byte of these was proven, so they go for good, and the result says so
                var gone = new List<Node>();
                if (DeleteProven(n, gone) is not { } why) { Went(n, null); _r.ForGood.Add(from); continue; }
                n.Top.Error = "It was copied, but not all of the original could be removed: " + why;
                foreach (var g in gone) { Went(g, null); _r.ForGood.Add(g.From); }
            }
            foreach (var n in byPath.Values) n.Top.Error = "It was copied, but the original couldn't be removed.";
        }
        foreach (var n in apart.AsEnumerable().Reverse())
            if (n.Children.All(c => c.Gone) && RemoveFolder(n.From)) Went(n, null);
            else n.Top.Error ??= $"It was copied, but its folder {Path.GetFileName(n.From)} is in use or has something new in it, so the folder stayed.";

        void Went(Node n, string? bin) { _r.Moved.Add((n.From, n.To, bin)); _record?.Binned(n.From, bin); Mark(n); }
        static void Mark(Node n) { n.Gone = true; n.Children.ForEach(Mark); }
    }

    /// <summary>
    /// Looks at an original as it is right now: true when all of it is proven and unchanged. <paramref name="parts"/> gets the
    /// biggest pieces that are (the item itself, or what the user didn't skip in it); anything unexpected is a doubt, which keeps the lot.
    /// </summary>
    private bool Whole(Node n, List<Node> parts, ref string? doubt)
    {
        if (n.Skipped) return false;
        if (n.Gone) return true;
        if (!n.IsDir)
        {
            if (!n.Done) { doubt ??= Path.GetFileName(n.From) + " wasn't finished."; return false; }
            if (Stat(n.From) is not { } now || !now.Same(n.Is)) { doubt ??= Path.GetFileName(n.From) + " changed after it was copied."; return false; }
            if (Stat(n.To) is not { } copy || copy.Size != n.Is.Size) { doubt ??= $"the copy of {Path.GetFileName(n.From)} isn't there any more."; return false; }
            parts.Add(n);
            return true;
        }
        int mark = parts.Count;
        bool whole = true;
        var known = n.Children.ToDictionary(c => Path.GetFileName(c.From), StringComparer.Ordinal);
        foreach (var (name, _) in List(n.From))
        {
            if (!known.TryGetValue(name, out var child)) { doubt ??= $"{name} appeared in it meanwhile."; return false; }
            whole &= Whole(child, parts, ref doubt);
        }
        if (Streams(n.From).Count > 0) { doubt ??= Path.GetFileName(n.From) + " has hidden data streams on the folder itself."; return false; }
        if (Stat(n.To) is not { IsDir: true }) { doubt ??= $"the copy of {Path.GetFileName(n.From)} isn't there any more."; return false; }
        if (whole) { parts.RemoveRange(mark, parts.Count - mark); parts.Add(n); }
        return whole;
    }

    /// <summary>Deletes a proven original for good, file by file: each is checked once more in the same breath, and a folder goes only when empty.</summary>
    private static string? DeleteProven(Node n, List<Node> gone)
    {
        if (n.Gone) return null;
        if (!n.IsDir) { var why = DeleteFile(n.From, n.Is); if (why == null) gone.Add(n); return why; }   // (its copy, name and all, is on the disk itself: Settle)
        foreach (var c in n.Children) if (DeleteProven(c, gone) is { } stopped) return stopped;
        return RemoveFolder(n.From) ? null : "something is still in " + n.From;
    }
}
