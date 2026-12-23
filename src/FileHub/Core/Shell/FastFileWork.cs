using FileHub.Core.Settings;
using FileHub.Platform;
using FileHub.UI.Tools;

namespace FileHub.Core.Shell;

/// <summary>Between FileOperations and FastCopy: which work it takes, its questions, Windows' engine for the rest, the report, history and tags.</summary>
internal static class FastFileWork
{
    public static bool Takes(IReadOnlyList<string> sources, string target)
        => AppSettings.Current.Explorer.FastFileWork && FastCopy.IsPlain(target.TrimEnd('\\') + "\\x") && sources.All(s => FastCopy.IsPlain(s.TrimEnd('\\')))
           && !FileOperations.TargetInsideSource(sources, target);

    /// <summary>Renames that stay on one drive and take no name that's in use; Windows' engine keeps the others.</summary>
    public static bool TakesRenames(IReadOnlyList<(string From, string To)> renames)
    {
        try
        {
            return AppSettings.Current.Explorer.FastFileWork && renames.All(r => FastCopy.IsPlain(r.From) && FastCopy.IsPlain(r.To) && FileOperations.SameVolume(r.From, r.To)
                       && (string.Equals(r.From, r.To, StringComparison.OrdinalIgnoreCase) || FastCopy.Stat(r.To) == null))
                   && renames.DistinctBy(r => r.To, StringComparer.OrdinalIgnoreCase).Count() == renames.Count;
        }
        catch (System.IO.IOException) { return false; }
    }

    public static List<(string From, string To)> Into(IEnumerable<string> sources, string folder)
        => sources.Select(s => s.TrimEnd('\\')).Select(s => (s, folder.TrimEnd('\\') + s[s.LastIndexOf('\\')..])).ToList();

    /// <summary>A free name beside an item for its copy, the one Windows gives: "a - Copy.txt", "a - Copy (2).txt".</summary>
    public static string Beside(string path)
    {
        bool folder = System.IO.Directory.Exists(FastCopy.Long(path));
        string name = System.IO.Path.GetFileName(path), ext = folder ? "" : System.IO.Path.GetExtension(name), dir = path[..^name.Length], copy = name[..^ext.Length] + " - Copy" + ext;
        bool Taken(string n) => FastDelete.Exists(dir + n);
        return dir + (Taken(copy) ? FastCopy.FreeName(copy, folder, Taken) : copy);
    }

    /// <summary>--other-drive (test mode): moves go as if to another drive.</summary>
    internal static bool TestOtherDrive;

    /// <summary>Runs the job, says what didn't go as asked, and remembers how to take it back (<paramref name="history"/> null: it is itself an undo) and do it again.</summary>
    public static bool Run(IntPtr hwnd, bool move, IReadOnlyList<(string From, string To)> items, string title, string? history, Action<IntPtr>? redo = null)
    {
        FastResult r;
        try { r = FileJob.Run(title, items.SelectMany(i => new[] { i.From, i.To }), job => FastCopy.Run(job, move, items, Options(hwnd, job))); }
        catch (Exception ex)
        {
            Log.Error(title, ex);
            FileReportWindow.Show(title, new[] { "Something went wrong: " + ex.Message, "Originals and replaced files are only ever moved to the Recycle Bin. The next start of FileHub lists what was finished." });
            return false;
        }
        if (move) Tags.Moved(r.Moved.Select(m => (m.From, m.To)).Concat(r.Renamed).Concat(r.MergedByWindows).ToList());
        if (r.Changed && history != null)
            ActionHistory.Add(r.Ok ? history : history + " (not all of it)", h =>
            {
                try
                {
                    var u = FileJob.Run("Undoing", items.SelectMany(i => new[] { i.From, i.To }), job => FastCopy.Undo(job, r, move, Options(h, job)));
                    Tags.Moved(u.Back);
                    Report("Undo", u.NotDone.Select(n => $"{n.Path}: {n.Why}").ToList());
                    return (u.Left.Count > 0 && FileOperations.Delete(h, u.Left)) | u.Any;
                }
                catch (Exception ex) { Log.Error("Undo", ex); FileReportWindow.Show("Undo", new[] { "Undo stopped: " + ex.Message, "Look in the Recycle Bin for what isn't back." }); return false; }
            }, redo);
        Report(title, Lines(r, move));
        return r.Ok;
    }

    public static List<string> Lines(FastResult r, bool move)
    {
        var lines = new List<string>();
        void Add(string head, IEnumerable<string> more) { var list = more.ToList(); if (list.Count == 0) return; if (lines.Count > 0) lines.Add(""); lines.Add(head); lines.AddRange(list); }
        if (r.Stopped != null) lines.Add(r.Stopped);
        Add(move ? "Not moved, or not all of it (what stayed is where it was):" : "Not copied:", r.NotDone.Select(n => $"{n.Path}: {n.Why}"));
        Add("The Recycle Bin couldn't take these, so they were deleted for good after every byte of the new copy was checked:", r.ForGood);
        Add("Good to know:", r.Notes);
        if (r.Cancelled && r.Stopped == null && lines.Count > 0) lines.Insert(0, "Cancelled.");
        return lines;
    }

    internal static void Report(string title, List<string> lines)
    {
        if (lines.Count == 0) return;
        Log.Warn($"{title}: {string.Join(" | ", lines.Take(50))}");
        FileReportWindow.Show(title, lines);
    }

    private static FastCopyOptions Options(IntPtr hwnd, FileJob job) => new()
    {
        Clashes = c => job.Ask(() => FileClashWindow.Ask(hwnd, c)),
        ReplaceForGood = old => job.Ask(() => FileReportWindow.Confirm(hwnd, "The Recycle Bin can't take the old " + (old.Count == 1 ? "file" : $"{old.Count} files"),
            "Replacing would delete for good:", old, "Replace for good", "Keep the old")),
        Windows = (move, sameNames, items) => Windows(hwnd, move, sameNames, items, quiet: false),
        CheckCopies = AppSettings.Current.Explorer.CheckCopies,
        AsOtherDrive = TestOtherDrive,
    };

    /// <summary>Windows' own engine, with its own windows and questions. Quiet: no windows at all, and nothing that's there is touched.</summary>
    public static bool Windows(IntPtr hwnd, bool move, bool sameNames, List<(string From, string To)> items, bool quiet)
    {
        int asked = items.Count;
        items = items.Where(i => FastDelete.Plain(i.From) && FastDelete.Plain(i.To)).ToList();   // to Windows' engine "x." is "x", another file
        if (quiet) items = items.Where(i => !System.IO.Path.Exists(i.To)).ToList();
        if (items.Count == 0) return false;
        var op = new Native.SHFILEOPSTRUCT
        {
            hwnd = hwnd, wFunc = move ? Native.FO_MOVE : Native.FO_COPY, pFrom = string.Join("\0", items.Select(i => i.From)) + "\0\0",
            pTo = (sameNames ? items[0].To[..(items[0].To.LastIndexOf('\\') + (items[0].To.LastIndexOf('\\') == 2 ? 1 : 0))] : string.Join("\0", items.Select(i => i.To))) + "\0\0",
            fFlags = (ushort)(Native.FOF_ALLOWUNDO | Native.FOF_NOCONFIRMMKDIR | (sameNames ? 0 : Native.FOF_MULTIDESTFILES)
                              | (quiet ? Native.FOF_SILENT | Native.FOF_NOERRORUI | Native.FOF_NOCONFIRMATION : App.TestMode ? FileOperations.NoWindows : 0)),
        };
        return Native.SHFileOperationW(ref op) == 0 && !op.fAnyOperationsAborted && items.Count == asked;
    }
}
