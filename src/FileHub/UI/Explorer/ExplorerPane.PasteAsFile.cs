using System.IO;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.UI.Explorer;

/// <summary>Pasting text or a picture into the open folder (or a folder in it) as a new file, its name ready to type over.</summary>
public partial class ExplorerPane
{
    /// <summary>shortcut: a paste over 8 MB can be undone but not redone, as the history would keep it in memory; keep it in a file if that's missed.</summary>
    private const int MostKept = 8 << 20;

    private async void PasteContent(string folder, object content)
    {
        (string Name, string Ext, byte[] Data) file;
        string path;
        try { (file, path) = await Task.Run(() => { var f = PasteAsFile.FileOf(content); return (f, PasteAsFile.Write(folder, f)); }); }
        catch (Exception ex)
        {
            Log.Warn($"Pasting as a file into {folder}: {ex.Message}");
            StatusText.Text = "Couldn't paste: " + ex.Message;
            return;
        }
        Pasted(folder, file, path);
        bool here = !Tab.IsSearch && string.Equals(Tab.Path.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);   // still open (a big picture takes a moment)
        Touched([path], ready: here ? () => _pendingSelect = _renameAfterLoad = path : null);
        if (!here) StatusText.Text = $"Pasted as \"{Path.GetFileName(path)}\" in {ActionHistory.Where(folder)}";
    }

    /// <summary>Remembers a paste. Static, and with the finished file rather than the picture: the history would hold on to a closed tab, or to a whole screenshot.</summary>
    private static void Pasted(string folder, (string Name, string Ext, byte[] Data) file, string path)
        => ActionHistory.Add($"Pasted {(file.Ext == ".txt" ? "text" : "a picture")} as \"{Path.GetFileName(path)}\" in {ActionHistory.Where(folder)}", h => File.Exists(path) && FileOperations.Delete(h, [path]), file.Data.Length > MostKept ? null : _ =>
        {
            try { Pasted(folder, file, FileJob.Run("Redo", [folder], _ => PasteAsFile.Write(folder, file))); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { FastFileWork.Report("Redo", ["Couldn't paste again: " + ex.Message]); }
        });
}
