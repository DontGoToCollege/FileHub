using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FileHub.Core.Pdf;

namespace FileHub.UI.Controls;

/// <summary>
/// Marking up a page with the mouse: drawing, selecting, moving, resizing and deleting. Places are kept in the page's own
/// points (PageUnder and ToView go through PdfLayout's turns), so scrolling or zooming mid-drag changes nothing. Every
/// change goes to the helper the same way a form field does: same history, draft, backup and save.
/// </summary>
public sealed partial class PdfView
{
    private sealed class Drag
    {
        public bool Resize, Move;
        public int Page;
        public Point Start;
        public readonly List<Point> Points = new();   // drawing
        public Rect From, To;                         // moving, resizing
    }

    private const PdfMarkKind NoTool = PdfMarkKind.Other;
    private static bool _markOpen;
    private PdfMarkKind _tool = NoTool;
    private Drag? _drag;
    private (int Page, int Index)? _sel;
    private PdfMark? _selMark;                        // null until the page's marks are (re)read
    private string? _selKey;                          // picked while another change was on its way: found again by this
    private (int Page, int Index)? _selAtSend;        // what was selected when the last change was asked for
    private PdfMark? _pick;                           // a highlight under the press: selected if it wasn't a drag
    private readonly List<(int Page, PdfMarkKind Kind, Point[] Points, uint Color)> _ghosts = new();   // drawn, not yet on the page's picture
    private readonly HashSet<int> _staleText = new();

    private bool CanMark => CanFill;

    private bool IsTextTool => _tool is PdfMarkKind.Highlight or PdfMarkKind.Underline or PdfMarkKind.Strikeout;

    private IReadOnlyList<PdfMark> MarksOn(int page) => _text.TryGetValue(page, out var t) ? t.Marks : Array.Empty<PdfMark>();

    private void ClearMarks()
    {
        _tool = NoTool; _drag = null; _sel = null; _selMark = _pick = null; _toPlace = null;
        ClearBoxes();
        _ghosts.Clear(); _staleText.Clear(); _selKey = null;
        ClearComments();
        ShowMarkBar();
    }

    private double PointsToView(int page) => _layout![page].Width / (_rotate % 2 == 0 ? _sizes![page].W : _sizes![page].H);

    private Point ToView(int page, Point at)
    {
        var r = _layout![page];
        double s = PointsToView(page);
        var t = PdfLayout.Turned(at, _sizes![page], _rotate);
        return new(r.X - _x + t.X * s, r.Y - _y + t.Y * s);
    }

    private Rect ToView(int page, Rect area) => new(ToView(page, area.TopLeft), ToView(page, area.BottomRight));

    /// <summary>A view point on one particular page, kept on the paper.</summary>
    private Point OnSheet(int page, Point view)
    {
        var p = _layout!.OnPage(page, new Point(view.X + _x, view.Y + _y), _sizes![page], _rotate);
        return new(Math.Clamp(p.X, 0, _sizes[page].W), Math.Clamp(p.Y, 0, _sizes[page].H));
    }

    private Rect HandleRect(PdfMark m)
    {
        var r = ToView(m.Page, m.Area);
        return new(r.Right - 5, r.Bottom - 5, 11, 11);
    }

    private PdfMark? MarkAt(Point view)
    {
        if (_layout == null) return null;
        var (page, at) = PageUnder(view);
        bool overText = _text.TryGetValue(page, out var t) && t.Boxes.Any(b => b.Width > 0 && b.Contains(at));
        return PdfAnnots.Hit(MarksOn(page), at, 5 / PointsToView(page), overText);
    }

    // ------------------------------------------------------------------ the mouse

    /// <summary>A press with a tool armed; false leaves it to text selection (the highlight tools).</summary>
    private bool ToolDown(Point p)
    {
        if (_layout == null) return false;
        if (IsTextTool) { Deselect(); return false; }
        var (page, at) = PageUnder(p);
        if (at.X < 0 || at.Y < 0 || at.X > _sizes![page].W || at.Y > _sizes[page].H || !CanMark) return true;
        var tool = _tool;
        switch (tool)
        {
            case PdfMarkKind.Pen or PdfMarkKind.Arrow or PdfMarkKind.Box or PdfMarkKind.Circle:
                _drag = new() { Page = page, Start = at };
                _drag.Points.Add(at);
                Deselect();
                break;
            case PdfMarkKind.Redact:
                if (PickBox(p)) break;
                Deselect();
                _drag = new() { Page = page, Start = at };
                _drag.Points.Add(at);
                break;
            case PdfMarkKind.Retype:
                _tool = NoTool;
                Deselect();
                ShowMarkBar();
                RetypeAt(page, at);
                break;
            case PdfMarkKind.Note or PdfMarkKind.Text:
                _tool = NoTool;
                Deselect();
                ShowMarkBar();
                StartText(tool, page, at, null);
                break;
            case PdfMarkKind.Picture or PdfMarkKind.Signature:
                _tool = NoTool;
                Deselect();
                PlaceArmed(tool, page, at);
                ShowMarkBar();
                break;
        }
        return true;
    }

    /// <summary>A press with no tool, while marking up: the selected mark's corner, or a mark to select and drag.</summary>
    private bool MarkDown(Point p, int clicks)
    {
        _pick = null;
        if (!_markOpen || _layout == null || !CanMark) return false;
        if (PickBox(p)) return true;
        if (_selMark is { Resizable: true } chosen && HandleRect(chosen).Contains(p))
        {
            _drag = new() { Resize = true, Page = chosen.Page, From = chosen.Area, To = chosen.Area, Start = OnSheet(chosen.Page, p) };
            return true;
        }
        // the one already selected is dragged from anywhere inside its frame (a box round text counts there too)
        var hit = MarkAt(p) ?? (_selMark is { Movable: true, Kind: PdfMarkKind.Box or PdfMarkKind.Circle or PdfMarkKind.Pen or PdfMarkKind.Arrow } held && ToView(held.Page, held.Area).Contains(p) ? held : null);
        if (hit == null) { Deselect(); return false; }
        if (!hit.Movable) { Deselect(); _pick = hit; return false; }
        Select(hit);
        if (clicks == 2 && hit.Kind is PdfMarkKind.Note or PdfMarkKind.Text) StartText(hit.Kind, hit.Page, PdfAnnots.Origin(hit.Area, hit.Turn), hit);
        else _drag = new() { Move = true, Page = hit.Page, From = hit.Area, To = hit.Area, Start = OnSheet(hit.Page, p) };
        return true;
    }

    private void DragTo(Point p)
    {
        if (_drag is not { } d || _layout == null) return;
        var at = OnSheet(d.Page, p);
        if (d.Move)
        {
            var (w, h) = _sizes![d.Page];
            var to = d.From;
            to.X = Math.Clamp(to.X + at.X - d.Start.X, 0, Math.Max(0, w - to.Width));
            to.Y = Math.Clamp(to.Y + at.Y - d.Start.Y, 0, Math.Max(0, h - to.Height));
            d.To = to;
        }
        else if (d.Resize && _selMark is { } m)
        {
            // the corner under the pointer, as seen; the one opposite stays
            var seen = ToView(d.Page, d.From);
            double width = Math.Max(10, p.X - seen.X), height = Math.Max(10, p.Y - seen.Y);
            if (m.KeepsShape && seen.Width > 0 && seen.Height > 0)
            {
                double s = Math.Max(width / seen.Width, height / seen.Height);
                width = seen.Width * s; height = seen.Height * s;
            }
            d.To = new Rect(OnSheet(d.Page, seen.TopLeft), OnSheet(d.Page, new Point(seen.X + width, seen.Y + height)));
        }
        else if (_tool == PdfMarkKind.Pen) { if (d.Points.Count < PdfAnnots.MaxStroke) d.Points.Add(at); }
        else if (d.Points.Count > 1) d.Points[1] = at;
        else d.Points.Add(at);
        _surface.InvalidateVisual();
    }

    private void DragEnd(Point p)
    {
        DragTo(p);
        if (_drag is not { } d) return;
        _drag = null;
        if (_client == null || !CanMark) return;
        if (d.Move || d.Resize)
        {
            if (_selMark is { } m && (Math.Abs(d.To.X - d.From.X) > 1 || Math.Abs(d.To.Y - d.From.Y) > 1 || Math.Abs(d.To.Width - d.From.Width) > 1 || Math.Abs(d.To.Height - d.From.Height) > 1))
            {
                SendMark(new(PdfMarkOp.Change, m.Kind, m.Page) { Index = m.Index, Key = m.Key, Area = d.To });
                _selMark = m with { Area = d.To, Key = "" };   // the frame stays where it was dropped; the real one follows
            }
        }
        else if (_tool == PdfMarkKind.Redact)
        {
            if (d.Points.Count > 1) AddBox(d.Page, d.Points[0], d.Points[1]);
        }
        else
        {
            var points = _tool == PdfMarkKind.Pen ? PdfAnnots.Smooth(d.Points) : d.Points.Count > 1 && (d.Points[1] - d.Points[0]).Length >= 4 ? d.Points.ToArray() : null;
            if (points != null)
            {
                uint color = ColourOf(_tool);
                _ghosts.Add((d.Page, _tool, points, color));
                SendMark(new(PdfMarkOp.Add, _tool, d.Page) { Points = points, Color = color });
                if (_tool != PdfMarkKind.Pen) { _tool = NoTool; ShowMarkBar(); }   // a shape can be adjusted at once
            }
        }
        _surface.InvalidateVisual();
    }

    private void HoverMark(Point p)
    {
        if (_tool != NoTool && !IsTextTool) { _surface.Cursor = Cursors.Cross; ShowLink(null); return; }
        if (_tool != NoTool || !_markOpen) return;
        if (_selMark is { Resizable: true } chosen && HandleRect(chosen).Contains(p)) _surface.Cursor = Cursors.SizeNWSE;
        else if (MarkAt(p) is { Movable: true }) _surface.Cursor = Cursors.SizeAll;
    }

    /// <summary>A note's text (or another program's comment), shown while the pointer is on it.</summary>
    private string? CommentAt(Point view)
    {
        if (_layout == null) return null;
        var (page, at) = PageUnder(view);
        return MarksOn(page).LastOrDefault(m => m.Text.Length > 0 && m.Kind is PdfMarkKind.Note or PdfMarkKind.Other && m.Area.Contains(at))?.Text.ReplaceLineEndings(" ");
    }

    // ------------------------------------------------------------------ selecting and changing

    private void SendMark(PdfMarkEdit edit)
    {
        _failed = null;
        _selAtSend = _sel;
        _boxesLast = false;
        _client?.Mark(edit);
        _save.IsEnabled = true;
    }

    private void Select(PdfMark mark)
    {
        _anchor = _caret = default;
        _sel = (mark.Page, mark.Index);
        _box = -1;
        _selMark = mark;
        ShowMarkBar();
        _surface.InvalidateVisual();
    }

    public void Deselect()
    {
        if (_box >= 0) { _box = -1; ShowMarkBar(); _surface.InvalidateVisual(); }
        if (_sel == null) return;
        _sel = null; _selMark = null;
        if (_drag is { Move: true } or { Resize: true }) _drag = null;
        ShowMarkBar();
        _surface.InvalidateVisual();
    }

    private void DeleteSelected()
    {
        if (_box >= 0) { DeleteBox(); return; }
        if (_draft != null) { _draft = null; CloseEditor(); }   // being typed again: what's typed goes with it
        if (_selMark is not { Key.Length: > 0 } m || _client == null || !CanMark) return;
        SendMark(new(PdfMarkOp.Delete, m.Kind, m.Page) { Index = m.Index, Key = m.Key });
        Deselect();
    }

    /// <summary>Delete and Esc while the viewer has the keys. With a mark selected every delete key is the mark's, never
    /// the file's; Esc drops a drag, then the tool, then the selection.</summary>
    public bool MarkKey(string gesture)
    {
        if (_layout == null) return false;
        bool deletes = Core.Settings.Shortcuts.Is("viewerdelete", gesture) || gesture.EndsWith("Delete", StringComparison.Ordinal) || gesture == "Backspace";
        if (deletes && (_sel != null || _box >= 0))
        {
            DeleteSelected();
            return true;
        }
        // while redacting a delete key is never the file's
        if (deletes && (_boxes.Count > 0 || _tool == PdfMarkKind.Redact)) { Note("Click a box, then press Delete"); return true; }
        if (gesture != "Esc") return false;
        if (_drag != null) { _drag = null; _surface.InvalidateVisual(); }
        else if (_tool != NoTool) { _tool = NoTool; _surface.Cursor = null; _noteShown = null; ShowNote(); ShowMarkBar(); }
        else if (_sel != null || _box >= 0) Deselect();
        else return false;
        return true;
    }

    /// <summary>After the file changed: the selection goes (or moves to what was just added), marks are read again.</summary>
    private void MarksChanged(PdfFormState state)
    {
        if (state.Refused.Length > 0) _ghosts.Clear();
        if (!state.Redraw) return;
        _staleText.UnionWith(_text.Keys);
        // something else clicked while the change was on its way (a note committed by that very click) stays picked
        _selKey = state.SelectIndex >= 0 && _sel != _selAtSend && _selMark is { Key.Length: > 0 } other ? other.Key : null;
        if (_selKey == null) _sel = state.SelectIndex >= 0 && _tool == NoTool && _markOpen ? (state.SelectPage, state.SelectIndex) : null;
        _selMark = null;
        if (_drag is { Move: true } or { Resize: true }) _drag = null;
        ListComments();
    }

    /// <summary>A page's marks have (again) arrived: the selection finds its mark.</summary>
    private void MarksArrived(int page)
    {
        _staleText.Remove(page);
        if (_sel is not { } sel || sel.Page != page) return;
        _selMark = MarksOn(page).FirstOrDefault(m => m.Editable && (_selKey == null ? m.Index == sel.Index : m.Key == _selKey));
        _sel = _selMark == null ? null : (page, _selMark.Index);
        _selKey = null;
        ShowMarkBar();
    }

    // ------------------------------------------------------------------ on screen

    private void PaintMarkup(DrawingContext dc)
    {
        if (_layout == null) return;
        PaintBoxes(dc);
        foreach (var (page, kind, points, color) in _ghosts) Sketch(dc, page, kind, points, color);
        if (_drag is { Move: false, Resize: false } d) Sketch(dc, d.Page, _tool, d.Points, ColourOf(_tool));
        if (_selMark is not { } m || _sel == null) return;
        var accent = TryFindResource("AccentBrush") as Brush ?? SelectionBrush;
        var frame = ToView(m.Page, _drag is { Move: true } or { Resize: true } ? _drag.To : m.Area);
        dc.DrawRectangle(null, new Pen(Brushes.White, 3), frame);   // seen on dark and light pages
        dc.DrawRectangle(null, new Pen(accent, 1.5) { DashStyle = DashStyles.Dash }, frame);
        if (m.Resizable) dc.DrawRectangle(accent, new Pen(Brushes.White, 1), new Rect(frame.Right - 5, frame.Bottom - 5, 10, 10));
    }

    /// <summary>A drawing as it is being made, before the page's picture has it.</summary>
    private void Sketch(DrawingContext dc, int page, PdfMarkKind kind, IReadOnlyList<Point> points, uint color)
    {
        if (points.Count == 0 || page >= _layout!.Count) return;
        var pen = new Pen(new SolidColorBrush(Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color)), PdfAnnots.LineWidth * PointsToView(page))
        { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        if (kind == PdfMarkKind.Pen)
        {
            var line = new StreamGeometry();
            using (var g = line.Open())
            {
                g.BeginFigure(ToView(page, points[0]), false, false);
                g.PolyLineTo(points.Skip(1).Select(p => ToView(page, p)).ToList(), true, true);
            }
            dc.DrawGeometry(null, pen, line);
            return;
        }
        if (points.Count < 2) return;
        var box = new Rect(ToView(page, points[0]), ToView(page, points[1]));
        if (kind == PdfMarkKind.Redact) { dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)), new Pen(Brushes.Red, 1), box); return; }
        if (kind == PdfMarkKind.Box) dc.DrawRectangle(null, pen, box);
        else if (kind == PdfMarkKind.Circle) dc.DrawEllipse(null, pen, new Point(box.X + box.Width / 2, box.Y + box.Height / 2), box.Width / 2, box.Height / 2);
        else
            foreach (var stroke in PdfAnnots.Arrow(points[0], points[1]))
                for (int i = 0; i + 1 < stroke.Length; i++) dc.DrawLine(pen, ToView(page, stroke[i]), ToView(page, stroke[i + 1]));
    }
}
