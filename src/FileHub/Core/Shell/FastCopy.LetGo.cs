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

        if (SendToBin(go.Select(n => n.From).ToList()) is not var (done, left))
        {
            foreach (var n in go) n.Top.Error = "It was copied, but sending the original to the Recycle Bin failed.";
            return;
        }
        var byPath = go.ToDictionary(n => n.From, StringComparer.Ordinal);
        foreach (var (from, bin) in done)
            if (byPath.Remove(from, out var n)) { Went(n, bin); _record?.Binned(from, bin); }
        Stage("source binned", go[0].From);

        // no bin there, or no room in it: every byte of these was proven, so they go for good, and the result says so
        foreach (var from in left)
        {
            _job.Step();
            if (byPath.Remove(from, out var n))
                if (DeleteProven(n) is { } why) n.Top.Error = "It was copied, but the original couldn't be removed: " + why;
                else { Went(n, null); _record?.Binned(from, null); _r.ForGood.Add(from); }
        }
        foreach (var n in byPath.Values) n.Top.Error = "It was copied, but the original couldn't be removed.";

        void Went(Node n, string? bin) { _r.Moved.Add((n.From, n.To, bin)); Mark(n); }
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
    private static string? DeleteProven(Node n)
    {
        if (n.Gone) return null;
        if (!n.IsDir) return DeleteFile(n.From, n.Is);   // (its copy, name and all, is on the disk itself: Settle)
        foreach (var c in n.Children) if (DeleteProven(c) is { } why) return why;
        return RemoveFolder(n.From) ? null : "something is still in " + n.From;
    }
}
