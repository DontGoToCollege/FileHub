using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using FileHub.Core.Shell;
using FileHub.Platform;
using FileHub.UI.Common;
using FileHub.UI.Explorer;

namespace FileHub.UI.Tools;

/// <summary>"Convert to" in the right-click menu (pictures, sound, video), and the run behind it.</summary>
internal static class ConvertMenu
{
    /// <summary>The submenu for these files; none for folders, for what isn't on a drive (phones, the bin, inside an archive) or can't be converted. Goes by the names alone.</summary>
    public static void AddTo(ItemsControl menu, FrameworkElement owner, IReadOnlyList<FileHub.UI.Common.FileItem> items)
    {
        if (items.Any(i => i.IsDirectory || i.IsVirtual || i.IsDevice || i.InArchive || !FastCopy.IsPlain(i.FullPath))) return;
        var formats = ConvertPlan.For(items.Select(i => i.Extension).ToList(), Library.FFmpeg.Installed);
        if (formats.Count == 0) return;
        var paths = items.Select(i => i.FullPath).ToList();
        bool video = items.Any(i => ConvertPlan.KindOf(i.Extension) == "video");
        var sub = new MenuItem { Header = "Convert to" };
        foreach (var f in formats)
        {
            if (video && f.Kind == "audio" && sub.Items.Count == 1) sub.Items.Add(new Separator());
            var mi = new MenuItem { Header = f.Name + (video && f.Kind == "audio" ? ", sound only" : "") }.Id("#convert");
            mi.Click += (_, _) => Start(owner, paths, f);
            sub.Items.Add(mi);
        }
        menu.Items.Add(sub);
    }

    /// <summary>What the menu entry does: wakes the drive if it sleeps, converts, and selects the new files where the folder is still open.</summary>
    public static void Start(FrameworkElement owner, IReadOnlyList<string> paths, ConvertPlan.Format format)
    {
        var pane = owner as ExplorerPane;
        List<string> Chosen() => pane?.FileList.SelectedItems.Select(i => i.FullPath).ToList() ?? new();
        void Go()
        {
            var tab = pane?.Tab; string? at = tab?.Path;
            var chosen = Chosen();
            Run(Window.GetWindow(owner) is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero, paths, format, made =>
            {
                // a conversion ending later never takes the list, the viewer or the keys from what's being done by then
                if (tab is { IsSearch: false } && tab.Path == at && pane!.IsAtRest && System.Windows.Input.Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase
                    && Chosen().SequenceEqual(chosen)) tab.RequestSelect(made[0], made.Skip(1).ToList());
            });
        }
        if (pane != null) pane.WakeThen(paths, "convert", Go); else DriveState.WhenAwake(paths, owner.Dispatcher, Go);
    }

    private static void Run(IntPtr hwnd, IReadOnlyList<string> paths, ConvertPlan.Format format, Action<List<string>>? select = null)
    {
        string title = $"Converting {ActionHistory.Count(paths)} to {format.Name}";
        Converter.Result r;
        try { r = FileJob.Run(title, paths, job => Converter.Run(job, paths, format)); }
        catch (OperationCanceledException) { return; }   // FileHub is closing
        catch (Exception ex)
        {
            Log.Warn($"{title}: {ex}");
            FileReportWindow.Show(title, new[] { $"Nothing was converted: {ZipWriter.Why(ex)}", "The originals are as they were." });
            return;
        }
        if (r.Made.Count > 0)
        {
            (long, DateTime) Stamp(string f) { var i = new FileInfo(f); return i.Exists ? (i.Length, i.LastWriteTimeUtc) : default; }
            var stamps = r.Made.ToDictionary(f => f, Stamp);   // undo leaves a file that was changed or replaced since
            ActionHistory.Add($"Converted {ActionHistory.Count(r.Made)} to {format.Name} in {ActionHistory.Where(Path.GetDirectoryName(r.Made[0]))}",
                h => r.Made.Where(f => File.Exists(f) && Stamp(f) == stamps[f]).ToList() is { Count: > 0 } there && FileOperations.Delete(h, there), h => Run(h, paths, format));
            _ = ExplorerTab.FilesTouched(r.Made, ready: () => select?.Invoke(r.Made));
        }
        var lines = new List<string>();
        if (r.Left.Count > 0)
        {
            lines.Add(r.Cancelled ? "Cancelled. " + (r.Made.Count == 0 ? "Nothing was converted." : $"What was converted by then stays ({r.Made.Count:N0}). These weren't:") : r.Left.Count == 1 ? "This wasn't converted; the original is as it was:" : $"These {r.Left.Count:N0} weren't converted; the originals are as they were:");
            if (!r.Cancelled || r.Made.Count > 0) lines.AddRange(r.Left);
        }
        if (r.Notes.Count > 0) { if (lines.Count > 0) lines.Add(""); lines.Add("Converted, but good to know:"); lines.AddRange(r.Notes); }
        if (lines.Count > 0) { if (App.TestMode) Log.Info($"{title}: {string.Join(" | ", lines.Take(50))}"); FileReportWindow.Show(title, lines); }
    }
}
