using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using FileHub.UI.Common;
using Microsoft.Win32;

namespace FileHub.Core.Shell;

/// <summary>Deleting with FileHub's own engine: the questions, the Recycle Bin (RecycleBin.Send) or for good (FastDelete), and Undo.</summary>
public static partial class FileOperations
{
    private static bool DeleteFast(IntPtr hwnd, List<string> list, bool permanent)
    {
        string what = ActionHistory.Count(list), names = ActionHistory.Names(list), where = In(list);
        if (permanent ? !AskForever(hwnd, list) : AsksBeforeBin() && !Ask(hwnd, "Delete", $"Move {what} to the Recycle Bin?\n\n{Listed(list)}", "Move to Recycle Bin")) return false;

        var binned = new List<(string From, string BinPath)>();
        var forever = permanent ? list : new List<string>();
        if (!permanent)
        {
            var (refused, stuck) = FileJob.Run("Deleting", list, job =>
            {
                job.TotalItems = list.Count;
                var (done, left) = RecycleBin.Send(list, job, count: true);
                binned = done;
                // what's online only is Windows' to delete: it goes to the cloud's own bin
                return (left.Where(l => l.Why is not (null or RecycleBin.OnlineOnly)).ToList(),
                        job.Token.IsCancellationRequested ? new() : left.Where(l => l.Why is null or RecycleBin.OnlineOnly && FastDelete.Exists(l.Path)).Select(l => l.Path).ToList());
            });
            // what wouldn't go (in use, no rights) goes to Windows as before: it says why, tries again, asks for an administrator,
            // and asks before it deletes anything for good
            var odd = stuck.Where(p => !FastDelete.Plain(p)).ToList();   // to Windows "x." is "x"
            stuck = stuck.Except(odd).ToList();
            if (odd.Count > 0) UI.Tools.FileReportWindow.Show("Deleting", odd.Select(p => p + ": not deleted, it's in use or protected.").ToList());
            if (stuck.Count > 0 && !App.TestMode) DeleteByWindows(hwnd, stuck, false);
            if (refused.Count > 0 && Ask(hwnd, "Delete permanently", string.Join("\n\n", refused.GroupBy(r => r.Why).Select(g =>
                    $"The Recycle Bin can't take {(g.Count() == 1 ? "this" : $"these {g.Count()} items")}: {g.Key}.\n{Listed(g.Select(r => r.Path).ToList())}"))
                    + $"\n\nDelete {(refused.Count == 1 ? "it" : "them")} permanently instead? This can't be undone.", "Delete permanently"))
                forever = refused.Select(r => r.Path).ToList();
        }
        if (forever.Count > 0) FileJob.Run("Deleting", forever, job => FastDelete.Run(hwnd, forever, job, App.TestMode));

        var gone = forever.Where(p => !FastDelete.Exists(p)).ToList();
        var back = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (binned.Count > 0)
            ActionHistory.Add($"Deleted {Part(binned.Count)} in {where}: {(binned.Count == list.Count ? names : ActionHistory.Names(binned.Select(b => b.From)))}",
                              _ => RecycleBin.Restore(binned.Select(b => RecycleBin.ForDataPath(b.BinPath)).OfType<BinItem>(), back) > 0,
                              Again(binned.Select(b => b.From).ToList(), (h, there) => Delete(h, there), back));
        if (gone.Count > 0)
            ActionHistory.Add($"Permanently deleted {Part(gone.Count)} in {where}: {(gone.Count == list.Count ? names : ActionHistory.Names(gone))}", null);
        return !list.Any(FastDelete.Exists);

        string Part(int n) => n == list.Count ? what : $"{n} of {list.Count} items";
    }

    /// <summary>The question before anything is deleted for good.</summary>
    internal static bool AskForever(IntPtr hwnd, IReadOnlyList<string> paths)
        => Ask(hwnd, "Delete permanently", $"Permanently delete {(paths.Count == 1 ? "this" : $"these {paths.Count:N0} items")}?\n\n{Listed(paths)}\n\nThis can't be undone.", "Delete permanently");

    /// <summary>A question about deleting: No is the default.</summary>
    internal static bool Ask(IntPtr hwnd, string title, string text, string yes)
        => System.Windows.Application.Current != null   // nobody to ask is a no
           && AskSaveWindow.Confirm((hwnd == IntPtr.Zero ? null : HwndSource.FromHwnd(hwnd)?.RootVisual) as System.Windows.Window, title, text, yes);

    /// <summary>The names, one per line, ten at most.</summary>
    private static string Listed(IReadOnlyList<string> paths)
        => string.Join("\n", paths.Take(10).Select(p => Path.GetFileName(p.TrimEnd('\\')))) + (paths.Count > 10 ? $"\nand {paths.Count - 10:N0} more" : "");

    /// <summary>Windows' own "Display delete confirmation dialog" (the Recycle Bin's properties), or the policy for it.</summary>
    private static bool AsksBeforeBin()
    {
        var state = new byte[64];
        SHGetSetSettings(state, 0x8000 /* SSF_NOCONFIRMRECYCLE */, false);
        if ((state[0] & 4) == 0) return true;   // SHELLSTATE.fNoConfirmRecycle
        return new[] { Registry.CurrentUser, Registry.LocalMachine }.Any(h =>
        {
            using var k = h.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer");
            return k?.GetValue("ConfirmFileDelete") is 1;
        });
    }

    [DllImport("shell32.dll")] private static extern void SHGetSetSettings(byte[] state, uint mask, bool set);
}
