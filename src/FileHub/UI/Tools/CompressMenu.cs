using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using FileHub.Core.Shell;
using FileHub.Platform;
using FileHub.UI.Common;

namespace FileHub.UI.Tools;

/// <summary>"Compress to name.zip" (and .7z with 7-Zip in the library, and either with a password) in the right-click menu, and the run behind it.</summary>
internal static class CompressMenu
{
    /// <summary>The entries for these files and folders; none for what isn't on a drive (phones, the bin, inside an archive).</summary>
    private static bool Fits(IReadOnlyList<FileHub.UI.Common.FileItem> items) =>
        items.Count > 0 && !items.Any(i => i.IsVirtual || i.IsDevice || i.InArchive || !FastCopy.IsPlain(i.FullPath.TrimEnd('\\')));

    /// <summary>"Compress to zip" by its key: what the menu entry makes, under a free name beside the items.</summary>
    public static void Zip(FrameworkElement owner, IReadOnlyList<FileHub.UI.Common.FileItem> items)
    {
        if (!Fits(items)) return;
        var paths = items.Select(i => i.FullPath.TrimEnd('\\')).ToList();
        Run(Window.GetWindow(owner) is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero, paths,
            Path.GetDirectoryName(paths[0])!.TrimEnd('\\') + "\\" + ZipMake.NameFor(paths, items[0].IsDirectory) + ".zip");
    }

    public static void AddTo(ItemsControl menu, FrameworkElement owner, IReadOnlyList<FileHub.UI.Common.FileItem> items)
    {
        if (!Fits(items)) return;
        var paths = items.Select(i => i.FullPath.TrimEnd('\\')).ToList();
        string name = ZipMake.NameFor(paths, items[0].IsDirectory), beside = Path.GetDirectoryName(paths[0])!.TrimEnd('\\') + "\\" + name;
        IntPtr Hwnd() => Window.GetWindow(owner) is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero;
        foreach (string ext in Library.SevenZip.Installed ? new[] { ".zip", ".7z" } : new[] { ".zip" })
        {
            var mi = new MenuItem { Header = $"Compress to {(name + ext).Replace("_", "__")}" }.Id(ext == ".zip" ? "compress" : "compress.7z");
            mi.Click += (_, _) => Run(Hwnd(), paths, beside + ext);
            menu.Items.Add(mi);
        }
        var locked = new MenuItem { Header = "Compress with a password…" }.Id("compress.lock");
        locked.Click += (_, _) => RunLocked(Hwnd(), paths, beside);
        menu.Items.Add(locked);
    }

    /// <param name="target">without its ending, which the user picks</param>
    public static void RunLocked(IntPtr hwnd, IReadOnlyList<string> paths, string target)
    {
        if (!Library.SevenZip.Installed) FileReportWindow.Show("Compress with a password", new[] { "This needs 7-Zip, which isn't in FileHub's library yet. Get it under Hub → Dependencies." });
        else if (ZipPasswordWindow.New(hwnd, Path.GetFileName(target)) is var (password, ext)) Run(hwnd, paths, target + ext, password);
    }

    public static void Run(IntPtr hwnd, IReadOnlyList<string> paths, string target, string? password = null)
    {
        string title = "Compressing to " + Path.GetFileName(target);
        ZipMake.Result r;
        try
        {
            r = FileJob.Run(title, paths.Append(target), job => ZipMake.Run(job, paths, target, left =>
                FileReportWindow.Confirm(hwnd, title, left.Count == 1 ? "This couldn't be read, so it isn't in the archive:" : $"These {left.Count:N0} couldn't be read, so they aren't in the archive:", left,
                    "Keep the archive without " + (left.Count == 1 ? "it" : "them"), "Don't keep it"), password: password));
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
                          h => Run(h, paths, target, password));
        _ = Explorer.ExplorerTab.FilesTouched(new[] { made });
        if (r.Links.Count > 0) FileReportWindow.Show(title, r.Links.Prepend(r.Links.Count == 1 ? "This is a link to somewhere else, so it was left out:" : "These are links to somewhere else, so they were left out:").ToList());
    }
}
