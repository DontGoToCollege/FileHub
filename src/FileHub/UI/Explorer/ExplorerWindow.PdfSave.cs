using System.IO;
using FileHub.UI.Common;

namespace FileHub.UI.Explorer;

/// <summary>Closing a tab or window that would leave a filled-in PDF unsaved asks first. FileHub exiting (and Windows
/// shutting down) never asks: the drafts are on disk.</summary>
public partial class ExplorerWindow
{
    private bool _pdfAsking, _pdfAsked;

    public void CommitPdfs() { foreach (var t in Tabs) t.Pane.Media.UnsavedPdfs(); }

    /// <summary>True: the close waits for the answer, and <paramref name="close"/> does it then.</summary>
    private bool AskBeforeClosing(IReadOnlyList<ExplorerPane> panes, Action close)
    {
        if (App.Exiting || App.WindowsClosing) return false;
        if (_pdfAsking) return true;
        var unsaved = panes.SelectMany(p => p.Media.UnsavedPdfs().Select(path => (p.Media, Path: path))).DistinctBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToList();
        if (unsaved.Count == 0) return false;
        _pdfAsking = true;
        Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                var save = await AskSaveWindow.Ask(this, unsaved.Select(u => Path.GetFileName(u.Path)).ToList());
                if (save == null) return;
                foreach (var (media, path) in unsaved)
                {
                    var (ok, message) = await media.FinishPdf(path, save.Value);
                    if (ok) continue;
                    await AskSaveWindow.Tell(this, $"Couldn't save {Path.GetFileName(path)}: {message.TrimEnd('.')}.\n\nIt stays open, and your changes are kept.");
                    return;
                }
                close();
            }
            finally { _pdfAsking = false; }
        });
        return true;
    }
}
