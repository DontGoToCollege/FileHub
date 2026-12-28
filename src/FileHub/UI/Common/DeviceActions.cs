using System.IO;
using System.Windows;
using System.Windows.Interop;
using FileHub.Core.Shell;

namespace FileHub.UI.Common;

/// <summary>
/// What a phone's files and folders can do, the same in Explorer and in search results. The phone is read-only and its
/// files aren't on disk: they open, copy, "open with" and get Windows' own entries through local copies (made once,
/// reused while unchanged: WpdService.LocalCopy); filesystem commands (delete, rename, cut…) do nothing.
/// </summary>
public static class DeviceActions
{
    // commands that aren't about the selection: the caller handles them as usual
    private static readonly HashSet<string> NotAboutSelection = new(StringComparer.Ordinal)
        { "selectall", "refresh", "zoomin", "zoomout", "up", "back", "forward", "importdevice", "newfolder", "newfile", "paste" };

    /// <summary>Runs <paramref name="cmd"/> on a selection that includes phone items. False when the caller should
    /// handle it as usual (no phone item selected, or a command that isn't about the selection).</summary>
    /// <param name="owner">The list the selection is in: the status bar's owner, and where Windows' menu opens.</param>
    public static bool Run(string cmd, IReadOnlyList<FileItem> sel, FrameworkElement owner, Action<string> status)
    {
        if (!sel.Any(i => i.IsDevice) || NotAboutSelection.Contains(cmd) || cmd.StartsWith("view") || cmd.StartsWith("sort") || cmd.StartsWith("group")) return false;
        var files = sel.Where(i => i.IsDevice && !i.IsDirectory).ToList();
        IntPtr hwnd = Window.GetWindow(owner) is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero;
        switch (cmd)
        {
            case "open":
                foreach (var f in sel.Where(i => i.IsDirectory).Take(10)) App.ShowExplorer(f.FullPath);
                Open(files.Take(10).ToList(), owner, status);
                break;
            case "openfolder":
                if (sel.Count > 0) App.ShowExplorer(WpdService.Parent(sel[0].FullPath) ?? WpdService.Make(WpdService.Parse(sel[0].FullPath).Pnp, PortableDevice.RootObjectId), selectPath: sel[0].FullPath);
                break;
            case "newtab": case "newwindow": if (sel.Count > 0 && sel[0].IsDirectory) App.ShowExplorer(sel[0].FullPath, newWindow: cmd == "newwindow"); break;
            case "copy":
                WithLocalCopies(files, "copy", owner, status, local => { FileOperations.CopyToClipboard(local, false); status($"Copied {local.Count:N0} to the clipboard"); });
                break;
            case "openwith": WithLocalCopies(files.Take(1).ToList(), "open", owner, status, local => ShellUtil.OpenWith(local[0], hwnd)); break;
            case "devicemore":
                WithLocalCopies(files, "show options for", owner, status, local =>
                {
                    if (ContextMenuBuilder.WindowsMenu(owner, local) is { } m)
                    { m.PlacementTarget = owner; m.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint; m.IsOpen = true; }
                    else status("Windows has no other options for these");
                });
                break;
            case "savedevice": SaveTo(files, owner, status); break;
        }
        return true;
    }

    /// <summary>Opens phone files with their default apps, through local copies.</summary>
    public static void Open(IReadOnlyList<FileItem> files, FrameworkElement owner, Action<string> status)
    {
        IntPtr hwnd = Window.GetWindow(owner) is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero;
        WithLocalCopies(files, "open", owner, status, local => { foreach (var l in local) ShellUtil.Open(l, hwnd); });
    }

    /// <summary>
    /// Gets local copies of phone files off the window's thread, then runs <paramref name="then"/> on it with their
    /// paths. The status says what's happening; files that couldn't be copied are left out and counted.
    /// </summary>
    public static void WithLocalCopies(IReadOnlyList<FileItem> files, string what, FrameworkElement owner, Action<string> status, Action<List<string>> then)
    {
        if (files.Count == 0) return;
        status(files.Count == 1 ? $"Getting {files[0].Name} from the phone to {what} it…" : $"Getting {files.Count:N0} files from the phone to {what} them…");
        var wpdPaths = files.Select(f => f.FullPath).ToList();
        Task.Run(() =>
        {
            var local = new List<string>();
            foreach (var p in wpdPaths) if (WpdService.LocalCopy(p) is { } l) local.Add(l);
            owner.Dispatcher.BeginInvoke(() =>
            {
                int failed = wpdPaths.Count - local.Count;
                status(failed == 0 ? "" : $"Couldn't get {failed:N0} of {wpdPaths.Count:N0} from the phone (is it plugged in and unlocked?)");
                if (local.Count > 0) then(local);
            });
        });
    }

    /// <summary>Copies phone files to a folder the user picks, keeping their dates.</summary>
    public static void SaveTo(IReadOnlyList<FileItem> files, FrameworkElement owner, Action<string> status)
    {
        if (files.Count == 0) return;
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Save to…" };
        if (dlg.ShowDialog() != true) return;
        string dest = dlg.FolderName;
        status($"Saving {files.Count:N0} to {dest}…");
        var list = files.ToList();
        Task.Run(() =>
        {
            int ok = 0, fail = 0;
            foreach (var f in list)
            {
                try
                {
                    string target = Path.Combine(dest, f.Name), tmp = target + ".fhpart";
                    bool whole;
                    using (var fs = File.Create(tmp)) whole = WpdService.CopyTo(f.FullPath, fs);
                    if (!whole || new FileInfo(tmp).Length != f.Size) { File.Delete(tmp); fail++; continue; }   // the phone stopped part way
                    File.Move(tmp, target, true);
                    if (f.ModifiedUtc != default) File.SetLastWriteTimeUtc(target, f.ModifiedUtc);
                    ok++;
                }
                catch (Exception e) { fail++; Platform.Log.Warn($"Save {f.Name}: {e.Message}"); }
            }
            owner.Dispatcher.BeginInvoke(() => status($"Saved {ok:N0} to {dest}" + (fail > 0 ? $", {fail:N0} failed" : "")));
        });
    }
}
