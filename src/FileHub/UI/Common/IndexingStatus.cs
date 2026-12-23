using System.IO;
using FileHub.Platform;

namespace FileHub.UI.Common;

/// <summary>
/// The one place indexing status is put together, so every screen that shows it (Explorer's status line, the Hub's
/// side panel, Hub → Index &amp; database) reports the same passes in the same words. The Start menu shows none.
/// A new background pass is added here: its line in <see cref="Passes"/> and its StatusChanged in Subscribe.
/// </summary>
public static class IndexingStatus
{
    /// <summary>Each background pass after the name index: its status text and whether it's working right now.</summary>
    private static IEnumerable<(string text, bool busy)> Passes()
    {
        string content = App.Content.StatusText;
        yield return (content, App.Content.IsRunning || content.StartsWith("Repairing") || content.StartsWith("Upgrading"));
        yield return (App.ThumbPass.StatusText, App.ThumbPass.IsRunning);
        yield return (App.OcrPass.StatusText, App.OcrPass.IsRunning);
        // the phone pass (WpdService.Walk): shown once a phone has been seen
        if (Core.Shell.WpdService.StatusText is { Length: > 0 } phone) yield return (phone, Core.Shell.WpdService.IsIndexing);
    }

    public static string IndexLine => "Index: " + App.Index.StatusText;

    /// <summary>Every pass, one per line, busy or not (the Hub's panels).</summary>
    public static string PassLines => string.Join("\n", Passes().Select(p => p.text));

    /// <summary>The index, then only the passes at work, on one line (Explorer's status line).</summary>
    public static string Compact => IndexLine + string.Concat(Passes().Where(p => p.busy).Select(p => " · " + p.text));

    private static System.Threading.Timer? _progressTimer;
    private static readonly Dictionary<string, (long done, long at)> _lastDone = new();
    private static bool _saidIdle;

    /// <summary>Every minute while a pass works, logs\progress.txt is written over: how many files are left, on which drives,
    /// and about how long that takes. Readable from outside (no window, no database query), and it never grows.</summary>
    public static void StartProgressFile() => _progressTimer ??= new(_ =>
    {
        bool busy = Passes().Any(p => p.busy);
        if (!busy && _saidIdle) return;
        var lines = new List<string> { $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {(busy ? "indexing" : "nothing being indexed")}" };
        if (App.Content.IsRunning) lines.Add(Pace("contents", App.Content.Processed, App.Content.Candidates, App.Content.DriveProgress()));
        if (App.ThumbPass.IsRunning) lines.Add(Pace("thumbnails", App.ThumbPass.Processed, App.ThumbPass.Candidates, App.ThumbPass.DriveProgress()));
        lines.Add(IndexLine);
        lines.Add(PassLines);
        // held by a reader for a moment: the next minute writes it
        try { File.WriteAllLines(Path.Combine(Log.Directory, "progress.txt"), lines); _saidIdle = !busy; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }, null, 60_000, 60_000);

    private static string Pace(string pass, long done, long total, IReadOnlyList<(char drive, int total, int left)> drives)
    {
        long now = Environment.TickCount64;
        double perSecond = _lastDone.TryGetValue(pass, out var last) && done > last.done ? (done - last.done) * 1000.0 / Math.Max(1, now - last.at) : 0;
        _lastDone[pass] = (done, now);
        return ProgressLine(pass, done, total, drives.Select(d => (d.drive, d.left)), perSecond);
    }

    internal static string ProgressLine(string pass, long done, long total, IEnumerable<(char drive, int left)> drives, double perSecond)
    {
        long left = Math.Max(0, total - done);
        string where = string.Join(", ", drives.Where(d => d.left > 0).Select(d => $"{d.drive}: {d.left:N0}"));
        string pace = perSecond <= 0 ? "" : $"; {perSecond:N0} files/s in the last minute, about {Math.Ceiling(left / perSecond / 60):N0} min at that pace";
        return $"{pass}: {left:N0} of {total:N0} files left{(where.Length > 0 ? $" ({where})" : "")}{pace}";
    }

    public static void Subscribe(Action onChange)
    {
        App.Index.StatusChanged += onChange; App.Content.StatusChanged += onChange; App.ThumbPass.StatusChanged += onChange;
        App.OcrPass.StatusChanged += onChange;
        Core.Shell.WpdService.StatusChanged += onChange;
    }

    public static void Unsubscribe(Action onChange)
    {
        App.Index.StatusChanged -= onChange; App.Content.StatusChanged -= onChange; App.ThumbPass.StatusChanged -= onChange;
        App.OcrPass.StatusChanged -= onChange;
        Core.Shell.WpdService.StatusChanged -= onChange;
    }
}
