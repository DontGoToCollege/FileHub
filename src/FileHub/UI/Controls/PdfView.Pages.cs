using System.Windows;
using FileHub.Core.Pdf;
using FileHub.UI.Tools;

namespace FileHub.UI.Controls;

/// <summary>The viewer's side of the page manager: opening it on the version shown, taking its result as one change, and
/// laying the pages out again when they've moved.</summary>
public sealed partial class PdfView
{
    private PdfPagesWindow? _pagesWindow;
    private bool _pagesOpening;

    private bool ShowPagesWindow()
    {
        if (_pagesWindow != null) { if (!App.TestMode) _pagesWindow.Activate(); return true; }
        if (_client == null || _path == null || _sizes == null || _pagesOpening) return false;
        if (!_client.Editable) { Note("This file is too big to change", 4); return true; }
        if (_form is { Conflict: true }) { Note("This file changed on disk: save or discard your earlier version first", 5); return true; }
        if (_form is { Elsewhere: true }) { Note("It's being changed in another FileHub view", 4); return true; }
        Commit();
        CloseEditor();
        var client = _client;
        string path = _path;
        _pagesOpening = true;
        client.Snapshot((bytes, password) => Dispatcher.BeginInvoke(() =>
        {
            _pagesOpening = false;
            if (client != _client || bytes == null) return;
            var w = _pagesWindow = PdfPagesWindow.ForViewer(path, bytes, password, ApplyPages(path));
            w.Owner = Window.GetWindow(this);
            w.Closed += (_, _) => { _pagesWindow = null; KeysBack?.Invoke(); };
            App.Present(w);
        }));
        return true;
    }

    private Func<byte[], byte[], string, Task<string>> ApplyPages(string path) => (basedOn, bytes, expected) =>
    {
        if (_client == null || !string.Equals(_path, path, StringComparison.OrdinalIgnoreCase))
            return Task.FromResult("The viewer shows another file now: go back to it, or use Save as");
        Commit();
        CloseEditor();
        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = _client;
        client.Replace(basedOn, bytes, expected, why => done.TrySetResult(why));
        return done.Task;
    };

    /// <summary>The pages are no longer the ones laid out: everything kept by page number goes.</summary>
    private void Repaged((float W, float H)[] sizes)
    {
        int page = _layout?.Current(_y, ViewH) ?? 0;
        CloseEditor();
        CloseFind();
        Deselect();
        ClearBoxes();
        ClearText();
        _ghosts.Clear(); _staleText.Clear();
        _whole.Clear(); _tiles.Clear(); _bad.Clear(); _stale.Clear();
        _sizes = sizes;
        _layout = null;   // nothing to anchor to: other pages
        _sidebar.Clear();
        Relayout();
        GoToPage(page);
        ShowSidebar();
        ListComments();
    }
}
