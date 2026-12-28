using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FileHub.Core.Pdf;
using FileHub.Platform;

namespace FileHub.UI.Controls;

/// <summary>The media pane's side of unsaved PDF forms: the bar that says a file you moved on from still has changes, and
/// what closing its tab or window has to ask about.</summary>
public partial class MediaPane
{
    private readonly HashSet<string> _pdfTouched = new(StringComparer.OrdinalIgnoreCase);   // files left unsaved by this pane
    private StackPanel? _leftBar;
    private string? _leftAsked;      // Discard wants a second click
    private bool _watchingDocs;

    /// <summary>"Save as" made a new file.</summary>
    public event Action<string>? PdfSavedAs;

    private void HookPdf(PdfView pdf)
    {
        pdf.SavedAs += path => PdfSavedAs?.Invoke(path);
        pdf.Unsaved += path => _pdfTouched.Add(path);
        // the keys went to the list or elsewhere: nothing stays selected to be deleted by surprise later. Not for its own
        // right-click menu, nor while another program is in front
        IsKeyboardFocusWithinChanged += (_, e) =>
        {
            if ((bool)e.NewValue) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (IsKeyboardFocusWithin || System.Windows.Input.Keyboard.FocusedElement is null or MenuItem or System.Windows.Controls.ContextMenu || Window.GetWindow(this) is not { IsActive: true }) return;
                pdf.Deselect();
            });
        };
        Loaded += (_, _) => WatchDocs(true);
        Unloaded += (_, _) => WatchDocs(false);
        WatchDocs(true);
    }

    private void WatchDocs(bool on)
    {
        if (on == _watchingDocs) { if (on) ShowLeftBar(); return; }
        _watchingDocs = on;
        if (on) { PdfDocs.Changed += DocsChanged; ShowLeftBar(); }
        else PdfDocs.Changed -= DocsChanged;
    }

    private void DocsChanged() => Dispatcher.BeginInvoke(ShowLeftBar);

    /// <summary>Before the viewer lets go of a file: what's typed is sent, and an unsaved file is remembered.</summary>
    private void LeavingPdf()
    {
        if (_pdf?.Path_ is not { } path) return;
        _pdf.Commit();
        if (_pdf.HasChanges) _pdfTouched.Add(path);
    }

    private void ShowLeftBar()
    {
        if (IsPreview) return;
        var shown = IsPdfShown ? _pdf!.Path_ : null;
        // a file another viewer holds is that one's to talk about
        var left = _pdfTouched.Where(p => !string.Equals(p, shown, StringComparison.OrdinalIgnoreCase) && PdfDocs.Find(p) is { Dirty: true, Owner: null }).ToList();
        if (_leftBar == null)
        {
            if (left.Count == 0) return;
            var grid = (Grid)Frame.Child;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _leftBar = new StackPanel();
            Grid.SetRow(_leftBar, grid.RowDefinitions.Count - 1);
            grid.Children.Add(_leftBar);
        }
        _leftBar.Children.Clear();
        foreach (var path in left.Take(3))
        {
            var row = new WrapPanel { Margin = new Thickness(8, 4, 8, 4) };
            var text = new TextBlock { Text = System.IO.Path.GetFileName(path) + " has unsaved changes", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = path };
            row.Children.Add(text);
            void Add(string name, string says, Action run)
            {
                var b = new Button { Name = name, Content = says, Focusable = false, Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(2) };
                Common.KeyDispatcher.SetTipKey(b, Common.KeyDispatcher.None);
                b.Click += (_, _) => run();
                row.Children.Add(b);
            }
            string file = path;
            Add("PdfLeftSave", "Save", async () =>
            {
                var (ok, message) = await FinishPdf(file, true);
                if (!ok) { text.Text = $"{System.IO.Path.GetFileName(file)} not saved: {message.TrimEnd('.')}. Open it to choose what to do."; text.TextWrapping = TextWrapping.Wrap; }
            });
            Add("PdfLeftDiscard", _leftAsked == file ? "Click again to discard" : "Discard", async () =>
            {
                if (_leftAsked != file) { _leftAsked = file; ShowLeftBar(); return; }
                _leftAsked = null;
                await FinishPdf(file, false);
                ShowLeftBar();
            });
            _leftBar.Children.Add(row);
        }
    }

    /// <summary>Files this pane would leave unsaved if it closed now.</summary>
    public List<string> UnsavedPdfs()
    {
        LeavingPdf();
        return _pdfTouched.Where(p => PdfDocs.IsDirty(p) || _pdf?.HasChanges == true && string.Equals(p, _pdf.Path_, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>Saves or drops one file's changes, shown here or not.</summary>
    public async Task<(bool Ok, string Message)> FinishPdf(string path, bool save)
    {
        // through the viewer only while it really has the form (not after its helper died, or before the form arrived)
        if (_pdf is { HasForm: true, Path_: { } shown } && string.Equals(shown, path, StringComparison.OrdinalIgnoreCase)) return await _pdf.Finish(save);
        if (PdfDocs.Find(path) is not { } doc) return (true, "");
        // a change sent just before the viewer moved on is still being applied
        for (int i = 0; i < 200 && doc.Owner != null; i++) await Task.Delay(50);
        if (doc.Owner != null) return (false, "it's still being changed");
        if (!save) { PdfDocs.Discard(path); return (true, ""); }
        var done = new TaskCompletionSource<(PdfSaveResult Result, string Message)>(TaskCreationOptions.RunContinuationsAsynchronously);
        DriveState.WhenAwake(new[] { path }, Dispatcher, () => Task.Run(() => done.SetResult(PdfDocs.Save(doc, path))));
        var (result, message) = await done.Task;
        return (result == PdfSaveResult.Saved, message);
    }
}
