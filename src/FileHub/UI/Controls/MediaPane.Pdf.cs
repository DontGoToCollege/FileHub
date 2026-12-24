using System.Windows;
using System.Windows.Threading;
using FileHub.Core.Shell;
using FileHub.Platform;
using FileHub.UI.Common;

namespace FileHub.UI.Controls;

/// <summary>The media pane's PDF viewer: a <see cref="PdfView"/> in the stage, its helper ended with the file, the pane
/// and the window; a sleeping drive shows the stored thumbnail and View, as pictures do.</summary>
public partial class MediaPane
{
    private PdfView? _pdf;
    private string? _asleepPdf;          // shown as a thumbnail on a sleeping drive until View
    private DispatcherTimer? _pdfRest;   // holding an arrow key over PDFs starts no helpers until it rests
    private long _pdfAt;
    private Window? _pdfWindow;

    /// <summary>A PDF is in the viewer (and awake): the picture keys and scrolling keys go to it.</summary>
    public bool IsPdfShown => _pdf is { Visibility: Visibility.Visible };

    public static bool IsPdf(FileItem i) => !i.IsDirectory && !i.IsVirtual && !i.IsDevice && !i.InArchive
        && i.Extension.Equals("pdf", StringComparison.OrdinalIgnoreCase) && Library.Pdfium.Installed;

    private void ShowPdf(FileItem item, List<KeyValuePair<string, string>> props)
    {
        HidePicture();
        _pdfRest?.Stop();
        // a tab in the background still follows its list (a folder refresh): no helper for a pane that isn't on screen,
        // as nothing would ever end it. Loaded shows the file.
        if (!IsLoaded) { LeavingPdf(); _pdf?.Close(); _current = null; _reshow = item; return; }
        if (_pdf == null)
        {
            _pdf = new PdfView();
            _pdf.CloseAt = (p, w, h) => CloseAt(p, w, h);
            _pdf.OpenWithRequested += OpenWith;
            _pdf.KeysBack += () => { if (!App.TestMode) Focus(); };   // tests drive a window that must not take focus
            _pdf.SetFullscreen(_state == ViewerState.Fullscreen);
            if (IsPreview) _pdf.SetReadOnly();
            StageHost.Children.Add(_pdf);
            HookPdf(_pdf);
        }
        LeavingPdf();
        _pdf.Close();   // the last one's pages go at once
        _shownSince = true;
        string path = item.FullPath;
        // a window closing doesn't always unload the pane, so the helper is ended from here
        if (Window.GetWindow(this) is { } w && w != _pdfWindow)
        {
            if (_pdfWindow != null) _pdfWindow.Closed -= PdfWindowClosed;
            (_pdfWindow = w).Closed += PdfWindowClosed;
        }
        StageHost.Visibility = Visibility.Visible;
        if (DriveState.IsAsleep(path))   // selecting isn't a real action: nothing is read; View wakes it
        {
            _asleepPdf = path;
            _pdf.Visibility = Visibility.Collapsed;
            var view = EnsureView();
            view.Visibility = Visibility.Visible;
            view.SetInfo(item.Name, props);
            view.ShowPlaceholder(App.Imaging.Stored(path, false, 256, item.ModifiedUtc.Ticks), null, asleep: true);
            LayoutStage();
            return;
        }
        ShowPdfView();
        LayoutStage();
        long now = Environment.TickCount64;
        bool rushing = now - _pdfAt < 250;
        _pdfAt = now;
        if (!rushing) { _pdf.Open(path); return; }
        _pdfRest ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _pdfRest.Tag = path;
        _pdfRest.Tick -= PdfRested; _pdfRest.Tick += PdfRested;
        _pdfRest.Start();
    }

    private void PdfRested(object? sender, EventArgs e)
    {
        _pdfRest!.Stop();
        if (IsPdfShown && _pdfRest.Tag is string path) _pdf!.Open(path);
    }

    private void ShowPdfView()
    {
        _asleepPdf = null;
        if (_view != null) _view.Visibility = Visibility.Collapsed;
        _pdf!.Visibility = Visibility.Visible;
    }

    /// <summary>View on a sleeping drive: the drive wakes, then the PDF opens (if it's still the one shown).</summary>
    private void WakePdf(string path)
    {
        _view?.Waking();
        DriveState.WhenAwake(new[] { path }, Dispatcher, () =>
        {
            if (_asleepPdf != path) return;
            _view?.Clear();
            ShowPdfView();
            LayoutStage();
            _pdf!.Open(path);
        });
    }

    private void HidePdf()
    {
        _pdfRest?.Stop();
        if (_asleepPdf != null) { _asleepPdf = null; _view?.Clear(); }
        if (_pdf == null) return;
        LeavingPdf();
        _pdf.Close();
        _pdf.Visibility = Visibility.Collapsed;
        if (_view != null) _view.Visibility = Visibility.Visible;
        ShowLeftBar();
    }

    private void PdfWindowClosed(object? sender, EventArgs e) => HidePdf();

    /// <summary>Up/Down, Page Up/Down, Space, Home/End while the viewer has the keys.</summary>
    public bool PdfScroll(string gesture) => IsPdfShown && _pdf!.ScrollKey(gesture);

    /// <summary>A key the PDF sidebar's list or tree uses itself while it has the keys.</summary>
    public bool PdfSidebarKey(string gesture) => IsPdfShown && _pdf!.SidebarHasKeys
        && gesture is "Up" or "Down" or "Left" or "Right" or "PageUp" or "PageDown" or "Home" or "End" or "Space" or "Enter";

    /// <summary>Ctrl+Z while the viewer has the keys: a form's own undo. A fillable form keeps the key even with nothing left
    /// to undo, so it never undoes a file operation by surprise.</summary>
    public bool PdfUndo(bool redo = false) => IsPdfShown && _pdf!.UndoKey(redo);

    /// <summary>Ctrl+F while the viewer has the keys: the PDF's own find.</summary>
    public bool PdfFind() => IsPdfShown && _pdf!.CanFind && _pdf.Command("find");

    /// <summary>Delete and Esc for the markup, while the viewer has the keys.</summary>
    public bool PdfMarkKey(string gesture) => IsPdfShown && _pdf!.MarkKey(gesture);

    /// <summary>--viewer pdf &lt;command&gt; [argument].</summary>
    public bool PdfTest(string command, string arg) => IsPdfShown && _pdf!.Test(command, arg);
}
