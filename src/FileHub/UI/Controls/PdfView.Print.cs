using System.IO;
using System.Windows;
using FileHub.Core.Pdf;
using FileHub.UI.Tools;

namespace FileHub.UI.Controls;

/// <summary>Printing from the PDF viewer: its print window, one at a time. With unsaved changes in a form, what's printed is
/// a temporary copy of the version on screen.</summary>
public sealed partial class PdfView
{
    private PrintWindow? _printWindow;
    private string? _secret;   // the open file's password, in memory only while it's open: printing reads the file again
    private string? _printTo;  // --viewer pdf printto, waiting for the window

    /// <summary>False when there's nothing to print yet.</summary>
    private bool ShowPrint()
    {
        if (_path == null || _sizes == null || _layout == null) return false;
        if (_printWindow != null) { if (!App.TestMode) _printWindow.Activate(); return true; }
        int page = _layout.Current(_y, ViewH);
        Commit();
        if (_client == null || !HasChanges) { OpenPrint(_path, page, null); return true; }
        string path = _path;
        var client = _client;
        client.Current(bytes => Dispatcher.BeginInvoke(() =>
        {
            if (client != _client || _printWindow != null) return;
            if (bytes == null) { OpenPrint(path, page, null); return; }
            try
            {
                string copies = Path.Combine(PdfDrafts.DraftFolder, "print");
                // copies an earlier run didn't get to remove
                if (Directory.Exists(copies))
                    foreach (var old in new DirectoryInfo(copies).GetDirectories().Where(d => d.CreationTimeUtc < DateTime.UtcNow.AddDays(-1)))
                        try { old.Delete(true); } catch { }
                string folder = Path.Combine(copies, Path.GetRandomFileName());
                Directory.CreateDirectory(folder);
                string copy = Path.Combine(folder, Path.GetFileName(path));
                File.WriteAllBytes(copy, bytes);
                OpenPrint(copy, page, folder);
            }
            catch (Exception e) { Note("Couldn't prepare the print: " + e.Message, 6); }
        }));
        return true;
    }

    private void OpenPrint(string file, int page, string? temporary)
    {
        var w = _printWindow = new PrintWindow(file, _secret, page) { Owner = Window.GetWindow(this) };
        w.Closed += (_, _) =>
        {
            _printWindow = null;
            if (temporary != null) Task.Delay(3000).ContinueWith(_ => { try { Directory.Delete(temporary, true); } catch { } });
        };
        if (_printTo != null) { w.Output = _printTo; _printTo = null; }
        App.Present(w);
    }
}
