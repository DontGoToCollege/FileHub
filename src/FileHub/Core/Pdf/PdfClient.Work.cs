using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FileHub.Core.Pdf;

/// <summary>
/// What the client's thread asks the helper, one request at a time, the most urgent first: pages in view, then their text,
/// then the outline or details, a copy, sidebar thumbnails and last a search. Everything but drawing is a page at a time,
/// so a long search or copy never holds up what's on screen for more than that page.
/// </summary>
public sealed unsafe partial class PdfClient
{
    private int _pages;
    private readonly List<int> _wantedText = new();
    private readonly List<PdfJob> _thumbs = new();
    private bool _outlineWanted, _infoWanted;
    private CopyWork? _copy;
    private SearchWork? _search;
    private (int Generation, int Page)? _marks;

    /// <summary>A page's marks for the comments list: the list's number, the page, its marks, whether that's the last.</summary>
    public Action<int, int, PdfMark[], bool>? Listed;

    /// <summary>Goes through every page's markup; replaces any pass under way (0: stops it).</summary>
    public void ListMarks(int generation) => Post(() => _marks = generation == 0 ? null : (generation, 0));

    private sealed class CopyWork
    {
        public int Page, From, LastPage, To;
        public readonly StringBuilder Text = new();
    }

    private sealed class SearchWork
    {
        public int Generation, Start, Done, Matches;
        public string Query = "";
        public readonly Stopwatch Told = new();
    }

    /// <summary>A page's text, boxes and links; null when the page can't be read.</summary>
    public Action<int, PdfPageText?>? TextRead;
    public Action<List<PdfOutlineItem>>? OutlineRead;
    public Action<List<KeyValuePair<string, string>>>? InfoRead;
    /// <summary>Search progress: the search's number, the page just searched, its hits, pages searched and whether that's
    /// the end. Pages without hits are only reported now and then.</summary>
    public Action<int, int, PdfMatch[], int, bool>? Found;
    /// <summary>The copied text, and whether it was cut short.</summary>
    public Action<string, bool>? Copied;

    private void Post(Action change)
    {
        lock (_gate)
        {
            if (_disposed) return;
            change();
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>The pages whose text is wanted now (replaces the list).</summary>
    public void WantText(IReadOnlyList<int> pages) => Post(() => { _wantedText.Clear(); _wantedText.AddRange(pages); });

    public void WantOutline() => Post(() => _outlineWanted = true);
    public void WantInfo() => Post(() => _infoWanted = true);

    /// <summary>The sidebar thumbnails wanted (replaces the list).</summary>
    public void WantThumbs(IReadOnlyList<PdfJob> jobs) => Post(() =>
    {
        _thumbs.Clear();
        _thumbs.AddRange(jobs);
        if (_inFlight is { Thumb: true } && !_cancelled && !_thumbs.Remove(_inFlight)) CancelInFlight();
    });

    /// <summary>Searches every page, from <paramref name="startPage"/> on and round; replaces any search under way.</summary>
    public void Find(int generation, string query, int startPage) => Post(() =>
        _search = query.Length == 0 ? null : new SearchWork { Generation = generation, Query = query, Start = startPage });

    public void StopFind() => Post(() => _search = null);

    /// <summary>Gathers the text from (page, character) to (page, character); replaces any copy under way.</summary>
    public void Copy(int fromPage, int from, int toPage, int to) => Post(() => _copy = new CopyWork { Page = fromPage, From = from, LastPage = toPage, To = to });

    private void CancelInFlight()
    {
        _cancelled = true;
        _helper?.Cancel(_request);
    }

    private void Serve(PdfHelper helper)
    {
        while (true)
        {
            Action<PdfHelper>? work = null;
            int limit;
            lock (_gate)
            {
                if (_work.Count == 0) PdfDocs.Idle(Thread.CurrentThread);
                while (!_disposed && !_exited && (work = Next()) == null) Monitor.Wait(_gate);
                if (_disposed && _work.Count == 0 && work == null) return;
                if (_exited) throw new EndOfStreamException("the helper ended");
                // saving a big form, or reading its fields, takes longer than any page
                limit = _queued > 0 || _readingForm ? 120_000 : 30_000;
                work ??= Next();
            }
            using (helper.Deadline(limit)) work!(helper);
        }
    }

    /// <summary>The most urgent thing to do, taken off its list. Called with the lock held.</summary>
    private Action<PdfHelper>? Next()
    {
        if (_work.Count > 0) return _work.Dequeue();   // a change to the form: before any drawing, in the order made
        if (_disposed) return null;
        if (_wanted.Count > 0) return Draw(Take(_wanted));
        if (_wantedText.Count > 0) { int page = Take(_wantedText); return h => ReadText(h, page); }
        if (_formWanted) { _formWanted = false; _readingForm = true; return h => { OpenForm(h); lock (_gate) _readingForm = false; }; }
        if (_outlineWanted) { _outlineWanted = false; return ReadOutline; }
        if (_infoWanted) { _infoWanted = false; return ReadInfo; }
        if (_copy is { } copy) return h => CopyPage(h, copy);
        if (_thumbs.Count > 0) return Draw(Take(_thumbs));
        if (_search is { } search) return h => SearchPage(h, search);
        if (_marks is { } marks) return h => MarksPage(h, marks);
        return null;
    }

    private static T Take<T>(List<T> list)
    {
        var first = list[0];
        list.RemoveAt(0);
        return first;
    }

    private Action<PdfHelper> Draw(PdfJob job)
    {
        _inFlight = job; _cancelled = false;
        int id = ++_request;
        return helper =>
        {
            if (job.W > PdfHost.MaxSide || job.H > PdfHost.MaxSide || job.W < 1 || job.H < 1) { lock (_gate) _inFlight = null; return; }
            var render = Stopwatch.StartNew();
            var o = helper.Out;
            o.Write(PdfHost.RenderCommand); o.Write(id); o.Write(job.Page); o.Write(job.FullW); o.Write(job.FullH);
            o.Write(job.X); o.Write(job.Y); o.Write(job.W); o.Write(job.H); o.Write(job.Rotate); o.Write(!job.Thumb); o.Flush();
            byte status = helper.In.ReadByte();
            BitmapSource? bitmap = null;
            if (status == PdfHost.Ok)
            {
                bitmap = BitmapSource.Create(job.W, job.H, 96, 96, PixelFormats.Bgr32, null, (IntPtr)(helper.Shared + PdfHost.PixelsAt), job.W * 4 * job.H, job.W * 4);
                bitmap.Freeze();
                if (!job.Thumb) LastRenderMs = render.ElapsedMilliseconds;
            }
            lock (_gate)
            {
                _inFlight = null;
                if (_disposed) return;
                // a thumbnail put aside for a page is drawn afterwards
                if (status == PdfHost.Cancelled && job.Thumb && !_thumbs.Contains(job) && _wanted.Count > 0) _thumbs.Insert(0, job);
            }
            if (status != PdfHost.Cancelled) Rendered?.Invoke(job, bitmap);
        };
    }

    private static PdfPageText? Text(PdfHelper helper, int page, bool boxes)
    {
        helper.Out.Write(PdfHost.TextCommand); helper.Out.Write(page); helper.Out.Write(boxes); helper.Out.Flush();
        return helper.In.ReadByte() == PdfHost.Ok ? PdfText.ReadPage(helper.In, boxes) : null;
    }

    private void ReadText(PdfHelper helper, int page)
    {
        var text = Text(helper, page, true);
        if (!IsDisposed) TextRead?.Invoke(page, text);
    }

    private void ReadOutline(PdfHelper helper)
    {
        helper.Out.Write(PdfHost.OutlineCommand); helper.Out.Flush();
        if (helper.In.ReadByte() != PdfHost.Ok) return;
        var items = PdfText.ReadOutline(helper.In);
        if (!IsDisposed) OutlineRead?.Invoke(items);
    }

    private void ReadInfo(PdfHelper helper)
    {
        helper.Out.Write(PdfHost.InfoCommand); helper.Out.Flush();
        if (helper.In.ReadByte() != PdfHost.Ok) return;
        var info = PdfText.ReadInfo(helper.In);
        if (!IsDisposed) InfoRead?.Invoke(info);
    }

    private void CopyPage(PdfHelper helper, CopyWork copy)
    {
        if (Text(helper, copy.Page, false) is { } text)
        {
            int from = copy.From, to = copy.Page == copy.LastPage ? copy.To : text.Codes.Length;
            copy.Text.Append(PdfText.Copy(text.Codes, from, to));
        }
        bool cut = copy.Text.Length > PdfText.MaxCopy, done = cut || copy.Page >= Math.Min(copy.LastPage, _pages - 1);
        if (!done && copy.Text.Length > 0 && copy.Text[^1] != '\n') copy.Text.Append("\r\n");
        copy.Page++; copy.From = 0;
        lock (_gate)
        {
            if (_disposed || _copy != copy) return;
            if (done) _copy = null;
        }
        if (done) Copied?.Invoke(cut ? copy.Text.ToString(0, PdfText.MaxCopy) : copy.Text.ToString(), cut);
    }

    private void MarksPage(PdfHelper helper, (int Generation, int Page) at)
    {
        helper.Out.Write(PdfHost.MarksCommand); helper.Out.Write(at.Page); helper.Out.Flush();
        var marks = helper.In.ReadByte() == PdfHost.Ok ? PdfAnnots.ReadMarks(helper.In) : Array.Empty<PdfMark>();
        bool end = at.Page + 1 >= _pages;
        lock (_gate)
        {
            if (_disposed || _marks != at) return;
            _marks = end ? null : (at.Generation, at.Page + 1);
        }
        if (marks.Length > 0 || end) Listed?.Invoke(at.Generation, at.Page, marks, end);
    }

    private void SearchPage(PdfHelper helper, SearchWork search)
    {
        int page = (search.Start + search.Done) % Math.Max(1, _pages);
        helper.Out.Write(PdfHost.FindCommand); helper.Out.Write(page); helper.Out.Write(search.Query); helper.Out.Flush();
        var matches = helper.In.ReadByte() == PdfHost.Ok ? PdfText.ReadMatches(helper.In) : Array.Empty<PdfMatch>();
        search.Done++;
        search.Matches += matches.Length;
        bool end = search.Done >= _pages || search.Matches >= PdfText.MaxMatches;
        lock (_gate)
        {
            if (_disposed || _search != search) return;
            if (end) _search = null;
        }
        if (matches.Length == 0 && !end && search.Told.IsRunning && search.Told.ElapsedMilliseconds < 150) return;
        search.Told.Restart();
        Found?.Invoke(search.Generation, page, matches, search.Done, end);
    }
}
