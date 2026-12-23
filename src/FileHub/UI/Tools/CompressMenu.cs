using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.UI.Tools;

/// <summary>"Compress to name.zip" (and .7z with 7-Zip in the library) in the right-click menu, and the run behind it.</summary>
internal static class CompressMenu
{
    /// <summary>The entries for these files and folders; none for what isn't on a drive (phones, the bin, inside an archive).</summary>
    public static void AddTo(ItemsControl menu, FrameworkElement owner, IReadOnlyList<FileHub.UI.Common.FileItem> items)
    {
        if (items.Count == 0 || items.Any(i => i.IsVirtual || i.IsDevice || i.InArchive || !FastCopy.IsPlain(i.FullPath.TrimEnd('\\')))) return;
        var paths = items.Select(i => i.FullPath.TrimEnd('\\')).ToList();
        string name = ZipMake.NameFor(paths, items[0].IsDirectory);
        foreach (string ext in Library.SevenZip.Installed ? new[] { ".zip", ".7z" } : new[] { ".zip" })
        {
            var mi = new MenuItem { Header = $"Compress to {(name + ext).Replace("_", "__")}" };
            mi.Click += (_, _) => Run(Window.GetWindow(owner) is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero, paths, Path.GetDirectoryName(paths[0])!.TrimEnd('\\') + "\\" + name + ext);
            menu.Items.Add(mi);
        }
    }

    public static void Run(IntPtr hwnd, IReadOnlyList<string> paths, string target)
    {
        string title = "Compressing to " + Path.GetFileName(target);
        ZipMake.Result r;
        try
        {
            r = FileJob.Run(title, paths.Append(target), job => ZipMake.Run(job, paths, target, left =>
                FileReportWindow.Confirm(hwnd, title, left.Count == 1 ? "This couldn't be read, so it isn't in the archive:" : $"These {left.Count:N0} couldn't be read, so they aren't in the archive:", left,
                    "Keep the archive without " + (left.Count == 1 ? "it" : "them"), "Don't keep it")));
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            Log.Warn($"{title}: {ex}");
            FileReportWindow.Show(title, new[] { $"{Path.GetFileName(target)} wasn't made: {ZipWriter.Why(ex)}", "Nothing was changed." });
            return;
        }
        if (r.Path is not { } made) return;
        foreach (var l in r.Left) Log.Warn($"{title}, left out: {l}");
        ActionHistory.Add($"Compressed {ActionHistory.Count(paths)} to {Path.GetFileName(made)} in {ActionHistory.Where(Path.GetDirectoryName(made))}", h => File.Exists(made) && FileOperations.Delete(h, new[] { made }),
                          h => Run(h, paths, target));
        _ = Explorer.ExplorerTab.FilesTouched(new[] { made });
        if (r.Links.Count > 0) FileReportWindow.Show(title, r.Links.Prepend(r.Links.Count == 1 ? "This is a link to somewhere else, so it was left out:" : "These are links to somewhere else, so they were left out:").ToList());
    }
}
