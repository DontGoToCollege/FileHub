using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileHub.Core.Pdf;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.UI.Controls;

/// <summary>
/// The media pane's PDF viewer: the pages one under another, drawn by a helper process (<see cref="PdfClient"/>) only
/// around the view. Scrolling and zooming move and stretch what's there at once; sharp pictures swap in as they arrive.
/// Nothing here waits for the helper.
/// </summary>
public sealed partial class PdfView : Grid
{
    private enum Fit { None, Width, Page }
    private sealed record Place(int Page, double Down, Fit Fit, double Zoom, int Rotate);
    private static readonly Dictionary<string, Place> Places = new(StringComparer.OrdinalIgnoreCase);   // last position, this session

    public event Action? OpenWithRequested, KeysBack;

    private PdfClient? _client;
    private string? _path;
    private (float W, float H)[]? _sizes;
    private PdfLayout? _layout;
    private Fit _fit = Fit.Width;
    private double _zoom = 1, _x, _y;
    private int _rotate;
    // drawn pictures: one of each whole page (any size: stretched until the sharp one comes), tiles of the current size
    private readonly Dictionary<int, (PdfJob job, BitmapSource bitmap)> _whole = new();
    private readonly Dictionary<PdfJob, BitmapSource> _tiles = new();
    private readonly HashSet<PdfJob> _bad = new();
    private readonly HashSet<PdfJob> _stale = new();   // drawn before the last change to a form: shown until redrawn
    private readonly Stopwatch _clock = new();
    private long _firstMs = -1;
    public bool FirstShown => _firstMs >= 0;
    private PdfProblem? _problem;
    private Place? _restore;                   // applied to the first layout
    private readonly DispatcherTimer _slow;

    /// <summary>A PDF is open or showing why it can't be.</summary>
    public bool IsShown => _path != null;

    // ------------------------------------------------------------------ open, close

    public void Open(string path)
    {
        Close();
        _path = path;
        _copied = _opened = null;
        _clock.Restart(); _firstMs = -1;
        _slow.Start();
        Connect();
    }

    private void Connect(string? password = null)
    {
        _triedPassword = password != null;
        _secret = password;
        var client = _client = new PdfClient(_path!, password);
        void Post(Action a) => Dispatcher.BeginInvoke(() => { if (client == _client) a(); }, DispatcherPriority.Normal);   // a late answer for another file is dropped
        client.Opened = sizes => Post(() => Opened(sizes));
        client.Failed = (problem, why) => Post(() => Fail(problem, why));
        client.Rendered = (job, bitmap) => Post(() => Arrived(job, bitmap));
        client.TextRead = (page, text) => Post(() => TextArrived(page, text));
        client.OutlineRead = items => Post(() => _sidebar.SetOutline(items));
        client.InfoRead = details => Post(() => DetailsArrived(details));
        client.Found = (id, page, matches, searched, end) => Post(() => HitsFound(id, page, matches, searched, end));
        client.Copied = (text, cut) => Post(() => TextCopied(text, cut));
        client.FormChanged = state => Post(() => FormArrived(state));
        client.Paged = sizes => Post(() => Repaged(sizes));
        client.Listed = (generation, _, marks, end) => Post(() => CommentsArrived(generation, marks, end));
        client.Start();
    }

    /// <summary>Ends the helper and drops every picture; where you were is remembered.</summary>
    public void Close()
    {
        _firstMs = -1;   // the next one hasn't shown, also while its Open still waits
        Commit();   // what's typed in a field goes to the draft, not away
        if (_path != null && _layout != null)
        {
            int page = _layout.PageAt(_y);
            Places[_path] = new(page, (_y - _layout[page].Top) / _layout[page].Height, _fit, _zoom, _rotate);
        }
        Reset();
        _path = null;
        Message(null);
    }

    private void Reset()
    {
        ClearForm(); ClearSaving(); ClearMarks();
        _client?.Dispose(); _client = null;
        _secret = null;
        _slow.Stop();
        _sizes = null; _layout = null; _problem = null; _restore = null;
        _whole.Clear(); _tiles.Clear(); _bad.Clear(); _stale.Clear();
        _x = _y = 0; _fit = Fit.Width; _zoom = 1; _rotate = 0;
        ClearText();
        ForgetHits();
        _findBar.Visibility = Visibility.Collapsed;
        _propertiesCard.Visibility = Visibility.Collapsed;
        _details = null;
        _password.Clear();
        _passwordRow.Visibility = Visibility.Collapsed;
        _noteTime?.Stop(); _noteShown = _linkShown = null; ShowNote();
        _sidebar.Clear();
        _surface.Cursor = null;
        ShowState();
        _surface.InvalidateVisual();
    }

    private void Opened((float W, float H)[] sizes)
    {
        _slow.Stop();
        Message(null);
        _sizes = sizes;
        var place = Places.GetValueOrDefault(_path!);
        if (place != null) { _fit = place.Fit; _zoom = place.Zoom; _rotate = place.Rotate; }
        else if (AppSettings.Current.Viewer.PdfOpensAt is var opens && opens != PdfZoom.FitWidth)
            (_fit, _zoom) = opens == PdfZoom.FitPage ? (Fit.Page, 1.0) : (Fit.None, 1.0);
        _restore = place;
        Relayout();
        Update();
        ShowMarkBar();
        ShowSidebar();
        ListComments();
    }

    private void Fail(PdfProblem problem, string why)
    {
        string path = _path!;
        FileOpenLog.Shown(path, "can't open");
        if (problem == PdfProblem.Stopped) Places.Remove(path);   // Retry starts at the top, not on the page that stopped it
        Reset();
        _problem = problem;
        ShowSidebar();   // nothing to list
        Message(problem switch
        {
            PdfProblem.Stopped => "This PDF stopped the viewer",
            PdfProblem.Password => _triedPassword ? "That password isn't right" : "This PDF needs a password",
            _ => $"Can't open this file ({why})",
        }, retry: problem is PdfProblem.Stopped or PdfProblem.Unreadable, openWith: true);
        if (problem == PdfProblem.Password) _passwordRow.Visibility = Visibility.Visible;   // not focused: arrowing through files must go on
    }

    private void Retry()
    {
        if (_path == null || _problem == null) return;
        Reset();
        Message(null);
        _clock.Restart(); _firstMs = -1;
        _slow.Start();
        Connect();
    }

    private void Arrived(PdfJob job, BitmapSource? bitmap)
    {
        if (job.Thumb) { _sidebar.SetThumb(job, bitmap); return; }
        // a drawing just made is on the page's picture now (the picture that replaces the old one is still marked stale here:
        // waiting for one that isn't left the drawing over the page for good, so a deleted box seemed to stay)
        if (_ghosts.Count > 0 && _client?.Busy == false) _ghosts.RemoveAll(g => g.Page == job.Page);
        _stale.Remove(job);
        if (bitmap == null) _bad.Add(job);
        else if (job.W == job.FullW && job.H == job.FullH) _whole[job.Page] = (job, bitmap);
        else _tiles[job] = bitmap;
        if (_firstMs < 0 && bitmap != null)
        {
            _firstMs = _clock.ElapsedMilliseconds;
            FileOpenLog.Shown(_path!);
            if (_firstMs > 300) Log.Info($"Slow viewer: {Path.GetFileName(_path)} first page {_firstMs} ms");
        }
        _surface.InvalidateVisual();
        Request();
    }

    // ------------------------------------------------------------------ layout and scrolling

    private double ViewW => _surface.ActualWidth;
    private double ViewH => _surface.ActualHeight;
    private double Dpi => VisualTreeHelper.GetDpi(this).DpiScaleX;

    /// <summary>Lays the pages out for the zoom or fit, keeping the spot under <paramref name="pointer"/> where it is.</summary>
    private void Relayout(Point? pointer = null)
    {
        if (_sizes == null || ViewW < 1 || ViewH < 1) return;
        var old = _layout;
        int page = old?.Current(_y, ViewH) ?? 0;
        if (_fit == Fit.Width) _zoom = PdfLayout.FitWidth(_sizes, _rotate, ViewW);
        else if (_fit == Fit.Page) _zoom = PdfLayout.FitPage(_sizes[page], _rotate, ViewW, ViewH);
        _layout = new PdfLayout(_sizes, _rotate, _zoom, ViewW);
        if (old != null)
        {
            var to = PdfLayout.Anchor(old, new Point(_x, _y), pointer ?? new Point(ViewW / 2, 0), _layout);
            (_x, _y) = (to.X, to.Y);
        }
        else if (_restore is { } place)
        {
            var r = _layout[Math.Min(place.Page, _layout.Count - 1)];
            _y = r.Top + place.Down * r.Height;
            _restore = null;
        }
    }

    /// <summary>After anything moved: offsets kept in range, scroll bars and toolbar brought up to date, pictures asked for.</summary>
    private void Update()
    {
        if (_layout != null)
        {
            _x = Math.Clamp(_x, 0, Math.Max(0, _layout.Width - ViewW));
            _y = Math.Clamp(_y, 0, Math.Max(0, _layout.Height - ViewH));
        }
        ShowState();
        PlaceEditor();
        _surface.InvalidateVisual();
        Request();
    }

    /// <summary>The file changed (a form filled in): every picture is drawn again, the old ones staying until then.</summary>
    private void Redraw()
    {
        foreach (var w in _whole.Values) _stale.Add(w.job);
        foreach (var t in _tiles.Keys) _stale.Add(t);
        _bad.Clear();
        _sidebar.Redraw();
        Request();
    }

    private void ScrollTo(double x, double y)
    {
        if (_layout == null) return;
        _x = x; _y = y;
        Update();
    }

    private void GoToPage(int page)
    {
        if (_layout == null) return;
        page = Math.Clamp(page, 0, _layout.Count - 1);
        ScrollTo(_x, _layout[page].Top - PdfLayout.Gap);
    }

    private void SetZoom(double zoom, Point? pointer = null)
    {
        if (_layout == null) return;
        _fit = Fit.None; _zoom = PdfLayout.Clamp(zoom);
        Relayout(pointer ?? new Point(ViewW / 2, ViewH / 2));
        Update();
    }

    private void SetFit(Fit fit)
    {
        if (_layout == null) return;
        int page = _layout.Current(_y, ViewH);
        _fit = fit;
        Relayout();
        if (fit == Fit.Page) GoToPage(page); else Update();
    }

    private void Turn(int quarters)
    {
        if (_sizes == null || _layout == null) return;
        int page = _layout.Current(_y, ViewH);
        _rotate = (_rotate + quarters) & 3;
        _whole.Clear(); _tiles.Clear(); _bad.Clear();
        _layout = null;   // nothing to anchor to: the shape changed
        Relayout();
        GoToPage(page);
        ShowSidebar();
    }

    // ------------------------------------------------------------------ what to draw

    private Size Pixels(Rect page) => new(Math.Max(1, Math.Round(page.Width * Dpi)), Math.Max(1, Math.Round(page.Height * Dpi)));

    /// <summary>Asks for what's in view and not drawn yet (the current page first), then the pages either side; drops
    /// pictures that are far away.</summary>
    private void Request()
    {
        if (_client == null || _layout == null || ViewW < 1) return;
        var (first, last) = _layout.Visible(_y, ViewH);
        int current = _layout.Current(_y, ViewH);
        double dpi = Dpi;
        var view = new Rect(_x, _y, ViewW, ViewH);
        var wholes = new List<PdfJob>(); var tiles = new List<PdfJob>();
        void Add(int i, bool inView)
        {
            var r = _layout[i];
            var size = Pixels(r);
            var seen = Rect.Intersect(r, view);
            if (!inView) seen = Rect.Empty;
            else if (!seen.IsEmpty) seen = new Rect((seen.X - r.X) * dpi, (seen.Y - r.Y) * dpi, seen.Width * dpi, seen.Height * dpi);
            var (whole, parts) = PdfLayout.Jobs(i, (int)size.Width, (int)size.Height, seen, _rotate);
            if (!(_whole.TryGetValue(i, out var have) && have.job == whole && !_stale.Contains(whole)) && !_bad.Contains(whole)) wholes.Add(whole);
            tiles.AddRange(parts.Where(t => (!_tiles.ContainsKey(t) || _stale.Contains(t)) && !_bad.Contains(t)));
        }
        for (int i = first; i <= last; i++) Add(i, true);
        wholes.Sort((a, b) => Math.Abs(a.Page - current).CompareTo(Math.Abs(b.Page - current)));
        var wanted = wholes.Concat(tiles).ToList();
        wholes.Clear(); tiles.Clear();
        if (last + 1 < _layout.Count) Add(last + 1, false);
        if (first > 0) Add(first - 1, false);
        wanted.AddRange(wholes);
        _client.Want(wanted);
        RequestText(first, last);
        _sidebar.SetCurrent(current);

        foreach (var page in _whole.Keys.Where(p => p < first - 1 || p > last + 1).ToList()) _whole.Remove(page);
        var near = Rect.Inflate(view, ViewW, ViewH);
        foreach (var t in _tiles.Keys.Where(t => t.Page < first || t.Page > last || t.FullW != (int)Pixels(_layout[t.Page]).Width
                     || !near.IntersectsWith(new Rect(_layout[t.Page].X + t.X / dpi, _layout[t.Page].Y + t.Y / dpi, t.W / dpi, t.H / dpi))).ToList())
            _tiles.Remove(t);
    }

    private void Paint(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ViewW, ViewH));
        if (_layout == null) return;
        var (first, last) = _layout.Visible(_y, ViewH);
        double dpi = Dpi;
        double Snap(double v) => Math.Round(v * dpi) / dpi;   // pictures land on device pixels, so they stay sharp
        for (int i = first; i <= last; i++)
        {
            var r = _layout[i];
            var size = Pixels(r);
            var at = new Rect(Snap(r.X - _x), Snap(r.Y - _y), size.Width / dpi, size.Height / dpi);
            dc.DrawRectangle(Brushes.White, null, at);
            if (_whole.TryGetValue(i, out var whole) && whole.job.Rotate == _rotate) dc.DrawImage(whole.bitmap, at);
            foreach (var (t, bitmap) in _tiles)
                if (t.Page == i && t.FullW == (int)size.Width && t.Rotate == _rotate)
                    dc.DrawImage(bitmap, new Rect(at.X + t.X / dpi, at.Y + t.Y / dpi, t.W / dpi, t.H / dpi));
            PaintMarks(dc, i, at);
            if (_bad.Any(b => b.Page == i && b.W == b.FullW))
                dc.DrawText(new FormattedText("This page can't be drawn", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 13, Brushes.Gray, dpi), new Point(at.X + 12, at.Y + 12));
        }
        PaintMarkup(dc);
    }

    // ------------------------------------------------------------------ commands, keys, wheel

    /// <summary>A viewer command (toolbar, keys, test hooks); false when it means nothing for a PDF.</summary>
    public bool Command(string cmd, double arg = 0)
    {
        switch (cmd)
        {
            case "fit": SetFit(Fit.Width); break;
            case "fitpage": SetFit(Fit.Page); break;
            case "highlight" when !_readOnly: PickTool(PdfMarkKind.Highlight); break;
            case "underline" when !_readOnly: PickTool(PdfMarkKind.Underline); break;
            case "strikeout" when !_readOnly: PickTool(PdfMarkKind.Strikeout); break;
            case "editnote" when !_readOnly && _markOpen && CanMark && _selMark is { Kind: PdfMarkKind.Note or PdfMarkKind.Text } note:
                Select(note); StartText(note.Kind, note.Page, FileHub.Core.Pdf.PdfAnnots.Origin(note.Area, note.Turn), note); break;
            case "copylink": CopyLink(Mouse.GetPosition(_surface)); break;   // with no link there: nothing, not the toolbar toggle
            case "actual": SetZoom(1); break;
            case "zoomin": SetZoom(_zoom * 1.2); break;
            case "zoomout": SetZoom(_zoom / 1.2); break;
            case "zoom": if (arg > 0) SetZoom(_zoom * arg); break;
            case "rotate": Turn(1); break;
            case "rotateleft": Turn(3); break;
            case "page": GoToPage((int)arg - 1); break;
            case "retry": Retry(); break;
            case "copy": return CopySelection();   // with nothing selected Ctrl+C still copies the file
            case "info": ToggleProperties(); break;
            case "find": OpenFind(); break;
            case "sidebar": ToggleSidebar(); break;
            case "print": return ShowPrint();
            case "markup": ToggleMarkup(); break;
            case "pages": return ShowPagesWindow();
            default: return FormCommand(cmd);
        }
        return true;
    }

    /// <summary>A "pdf" action (Core\Keys) while the viewer has the keys; false leaves the key its usual meaning.</summary>
    public bool RunKey(string id)
    {
        if (_layout == null) return false;
        double step = 48, screen = Math.Max(step, ViewH - 40);
        switch (id)
        {
            case "pdfselectall": SelectAll(); break;
            case "pdfescape":
                if (MarkEscape()) return true;
                if (_propertiesCard.Visibility == Visibility.Visible) ToggleProperties();
                else if (IsFinding) CloseFind();
                else return false;
                break;
            case "pdffindnext" or "pdffindprev": if (!IsFinding) return false; Step(id == "pdffindnext" ? 1 : -1); break;
            case "pdflineup": ScrollTo(_x, _y - step); break;
            case "pdflinedown": ScrollTo(_x, _y + step); break;
            case "pdfpageup": ScrollTo(_x, _y - screen); break;
            case "pdfpagedown": ScrollTo(_x, _y + screen); break;
            case "pdftop": ScrollTo(_x, 0); break;
            case "pdfbottom": ScrollTo(_x, _layout.Height); break;
            default: return false;
        }
        return true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (_layout == null) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) SetZoom(_zoom * Math.Pow(1.2, e.Delta / 120.0), e.GetPosition(_surface));
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) ScrollTo(_x - e.Delta * 0.8, _y);
        else ScrollTo(_x, _y - e.Delta * 0.8);   // a notch (120) is 96 DIP; a touchpad's small deltas scroll as finely
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _whole.Clear(); _tiles.Clear(); _bad.Clear();
        Update();
        ShowSidebar();
    }

    /// <summary>For --viewer-state.</summary>
    public Dictionary<string, object?> Info()
    {
        var info = new Dictionary<string, object?>
        {
            ["helper"] = _client?.HelperId, ["problem"] = _problem?.ToString(), ["message"] = _messageBox.Visibility == Visibility.Visible ? _messageText.Text : null,
            ["pages"] = _sizes?.Length, ["zoom"] = Math.Round(_zoom * 100, 1), ["fit"] = _fit.ToString(), ["rotation"] = _rotate * 90,
            ["firstPageMs"] = _firstMs, ["lastRenderMs"] = _client?.LastRenderMs, ["toolbar"] = _bar.IsVisible,
        };
        AddTextInfo(info);
        info["print"] = _printWindow?.Info();
        info["pagesWindow"] = _pagesWindow?.Info();
        if (_layout == null) return info;
        int page = _layout.Current(_y, ViewH);
        var size = Pixels(_layout[page]);
        info["page"] = page + 1; info["offset"] = $"{_x:0},{_y:0}"; info["view"] = $"{ViewW:0}x{ViewH:0}"; info["dpi"] = Dpi;
        info["pagePixels"] = $"{size.Width:0}x{size.Height:0}";
        info["drawnPixels"] = _whole.TryGetValue(page, out var w) ? $"{w.bitmap.PixelWidth}x{w.bitmap.PixelHeight}" : null;
        info["whole"] = _whole.Count; info["tiles"] = _tiles.Count; info["badPictures"] = _bad.Count;
        info["bitmapMB"] = Math.Round((_whole.Values.Sum(v => (long)v.bitmap.PixelWidth * v.bitmap.PixelHeight) + _tiles.Values.Sum(b => (long)b.PixelWidth * b.PixelHeight)) * 4 / 1048576.0, 1);
        return info;
    }
}
