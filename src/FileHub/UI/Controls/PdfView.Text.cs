using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Core.Pdf;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.UI.Controls;

/// <summary>Text in the PDF viewer: selecting with the mouse, select all, copy, links and the right-click menu. Positions
/// are (page, place between two characters) in PDFium's reading order.</summary>
public sealed partial class PdfView
{
    private readonly record struct Spot(int Page, int Caret) : IComparable<Spot>
    {
        public int CompareTo(Spot o) => Page != o.Page ? Page.CompareTo(o.Page) : Caret.CompareTo(o.Caret);
    }

    private readonly Dictionary<int, PdfPageText> _text = new();   // the pages in and near the view
    private Spot _anchor, _caret;
    private bool _pressed, _dragged;
    private Point _downAt, _dragAt;
    private PdfLink? _downLink;
    private DispatcherTimer? _dragScroll;
    private string? _copied, _opened;   // test mode keeps these instead of using the clipboard and the browser

    private static readonly Brush SelectionBrush = Frozen(0x5A, 0x00, 0x78, 0xD7);

    private static Brush Frozen(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private bool HasSelection => _anchor != _caret;
    private (Spot From, Spot To) Selection => _anchor.CompareTo(_caret) <= 0 ? (_anchor, _caret) : (_caret, _anchor);

    private void ClearText()
    {
        _text.Clear();
        _anchor = _caret = default;
        _pressed = false; _downLink = null;
        _dragScroll?.Stop();
    }

    private void HookMouse()
    {
        _surface.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            KeysBack?.Invoke();   // the viewer has the keys again (not the find box)
            _surface.CaptureMouse();
            Down(e.GetPosition(_surface), e.ClickCount, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        };
        _surface.MouseMove += (_, e) => Move(e.GetPosition(_surface), e.LeftButton == MouseButtonState.Pressed);
        _surface.MouseLeftButtonUp += (_, e) => { Up(e.GetPosition(_surface)); _surface.ReleaseMouseCapture(); };
        _surface.LostMouseCapture += (_, _) => { _pressed = false; _dragScroll?.Stop(); if (_drag != null) { _drag = null; _surface.InvalidateVisual(); } };
        _surface.MouseLeave += (_, _) => { if (!_pressed) Hover(null); };
        _surface.ContextMenu = FileHub.UI.Common.MenuKeys.For(new ContextMenu(), FileHub.Core.Keys.Area.Pdf);
        _surface.ContextMenuOpening += (_, e) =>
        {
            if (_layout == null) { e.Handled = true; return; }
            FillMenu(_surface.ContextMenu, Mouse.GetPosition(_surface));
        };
    }

    /// <summary>The page at a point of the view, and that point on it (points of the page as the file has it).</summary>
    private (int Page, Point At) PageUnder(Point view)
    {
        var at = new Point(view.X + _x, view.Y + _y);
        int page = _layout!.PageAt(at.Y);
        return (page, _layout.OnPage(page, at, _sizes![page], _rotate));
    }

    private PdfLink? LinkAt(Point view)
    {
        if (_layout == null) return null;
        var (page, at) = PageUnder(view);
        return _text.TryGetValue(page, out var t) ? t.Links.FirstOrDefault(l => l.Area.Contains(at)) : null;
    }

    /// <summary>Set by the media pane: closes the viewer for a double-click at that point of the view, if it's in the close section.</summary>
    public Func<Point, double, double, bool>? CloseAt;

    private bool OnText(Point view)
    {
        if (_layout == null) return false;
        var (page, at) = PageUnder(view);
        return _text.TryGetValue(page, out var t) && t.Boxes.Any(b => b.Width > 0 && b.Contains(at));
    }

    private Spot? SpotAt(Point view)
    {
        if (_layout == null) return null;
        var (page, at) = PageUnder(view);
        return _text.TryGetValue(page, out var t) ? new Spot(page, PdfText.Caret(t.Codes, t.Boxes, at)) : null;
    }

    private void Down(Point p, int clicks, bool shift)
    {
        _pick = null;
        if (_draft != null) Commit();   // a click away keeps what's typed
        if (_tool != NoTool && ToolDown(p)) { _downLink = null; _surface.InvalidateVisual(); return; }
        if (_tool == NoTool && FieldAt(p) is { } field) { _anchor = _caret = default; _downLink = null; Deselect(); _boxesLast = false; Activate(field, true); _surface.InvalidateVisual(); return; }
        if (_editor != null) { Commit(); CloseEditor(); }
        if (_tool == NoTool && MarkDown(p, clicks)) { _downLink = null; _surface.InvalidateVisual(); return; }
        // a double-click on a word selects it (below); on empty space in the top-left section it closes
        if (clicks == 2 && _tool == NoTool && !shift && !OnText(p) && CloseAt?.Invoke(p, ViewW, ViewH) == true) return;
        _pressed = true; _dragged = false; _downAt = _dragAt = p;
        _downLink = clicks == 1 && !shift && _tool == NoTool ? LinkAt(p) : null;
        if (SpotAt(p) is not { } spot) { if (!shift) _anchor = _caret = default; }
        else if (shift) _caret = spot;
        else if (clicks >= 2 && _text.TryGetValue(spot.Page, out var t) && t.Codes.Length > 0)
        {
            var (page, at) = PageUnder(p);
            int i = Array.FindIndex(t.Boxes, b => b.Width > 0 && b.Contains(at));
            if (i < 0) i = Math.Min(spot.Caret, t.Codes.Length - 1);
            var (from, to) = clicks == 2 ? PdfText.Word(t.Codes, i) : PdfText.Line(t.Codes, i);
            _anchor = new(page, from); _caret = new(page, to);
        }
        else _anchor = _caret = spot;
        _surface.InvalidateVisual();
    }

    private void Move(Point p, bool pressed)
    {
        if (_drag != null && pressed) { DragTo(p); return; }
        if (!_pressed || !pressed) { Hover(p); return; }
        if (!_dragged && (p - _downAt).Length < 4) return;
        _dragged = true; _dragAt = p;
        if (SpotAt(p) is { } spot) _caret = spot;
        _surface.InvalidateVisual();
        // dragging past the top or bottom scrolls, faster the further out
        if (p.Y < 0 || p.Y > ViewH)
        {
            if (_dragScroll == null)
            {
                _dragScroll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
                _dragScroll.Tick += (_, _) =>
                {
                    double over = _dragAt.Y < 0 ? _dragAt.Y : _dragAt.Y - ViewH;
                    if (!_pressed || _layout == null || (_dragAt.Y >= 0 && _dragAt.Y <= ViewH)) { _dragScroll.Stop(); return; }
                    ScrollTo(_x, _y + Math.Clamp(over, -120, 120));
                    if (SpotAt(_dragAt) is { } s) _caret = s;
                };
            }
            if (!_dragScroll.IsEnabled) _dragScroll.Start();
        }
    }

    private void Up(Point p)
    {
        if (_drag != null) { DragEnd(p); return; }
        bool click = _pressed && !_dragged, selecting = _pressed;
        _pressed = false;
        _dragScroll?.Stop();
        if (selecting && IsTextTool && HasSelection) MarkSelection(_tool);
        if (click && _pick is { } mark) Select(mark);
        _pick = null;
        if (click && _downLink is { } link && LinkAt(p) == link) Follow(link.Page, link.Down, link.Uri);
        _downLink = null;
    }

    private void Hover(Point? p)
    {
        if (_tool == NoTool && p is { } over && FieldAt(over) is { } field)
        {
            _surface.Cursor = field.Type == Core.Pdf.PdfFieldType.Text || field.EditableCombo ? Cursors.IBeam : Cursors.Hand;
            ShowLink(field.Label.Length > 0 ? field.Label : null);
            return;
        }
        var link = p is { } at ? LinkAt(at) : null;
        bool text = false;
        if (link == null && p is { } point && _layout != null)
        {
            var (page, on) = PageUnder(point);
            text = _text.TryGetValue(page, out var t) && t.Boxes.Any(b => b.Width > 0 && b.Contains(on));
        }
        _surface.Cursor = link != null ? Cursors.Hand : text ? Cursors.IBeam : null;
        ShowLink(link == null ? p is { } spot ? CommentAt(spot) : null : link.Uri ?? $"Go to page {link.Page + 1}");
        if (p is { } where) HoverMark(where);
    }

    /// <summary>A link or outline entry: a page here, or a web or mail address in the browser (nothing else opens).</summary>
    private void Follow(int page, float down, string? address)
    {
        if (address == null) { if (page >= 0) GoTo(page, down); return; }
        if (PdfText.Allowed(address) is not { } uri) return;
        if (App.TestMode) { _opened = uri.AbsoluteUri; return; }
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception e) { Log.Warn("PDF link didn't open: " + e.Message); Note("Couldn't open the link"); }
    }

    private void GoTo(int page, float down)
    {
        if (_layout == null) return;
        var r = _layout[page = Math.Clamp(page, 0, _layout.Count - 1)];
        ScrollTo(_x, r.Top + (_rotate == 0 ? down * r.Height : 0) - PdfLayout.Gap);
    }

    private void TextArrived(int page, PdfPageText? text)
    {
        if (_layout == null) return;
        // only links that may be followed are kept, so nothing else ever shows as one
        _text[page] = text == null ? new(Array.Empty<int>(), Array.Empty<Rect>(), Array.Empty<PdfLink>())
            : text with { Links = text.Links.Where(l => l.Uri != null ? PdfText.Allowed(l.Uri) != null : l.Page >= 0 && l.Page < _layout.Count).ToArray() };
        MarksArrived(page);
        _surface.InvalidateVisual();
    }

    /// <summary>Asks for the text of the pages in view and forgets pages far from it.</summary>
    private void RequestText(int first, int last)
    {
        foreach (int page in _text.Keys.Where(p => p < first - 3 || p > last + 3).ToList()) _text.Remove(page);
        _client!.WantText(Enumerable.Range(first, last - first + 1).Where(p => !_text.ContainsKey(p) || _staleText.Contains(p)).ToList());
    }

    public void SelectAll()
    {
        if (_layout == null) return;
        _anchor = new(0, 0);
        _caret = new(_layout.Count - 1, int.MaxValue);
        _surface.InvalidateVisual();
    }

    /// <summary>Copies the selected text (gathered by the helper); false with nothing selected.</summary>
    public bool CopySelection()
    {
        if (_client == null || !HasSelection) return false;
        var (from, to) = Selection;
        if (to.Page - from.Page > 20) Note("Copying…", 60);
        _client.Copy(from.Page, from.Caret, to.Page, to.Caret);
        return true;
    }

    private void TextCopied(string text, bool cut)
    {
        if (text.Length == 0) { Note("No text there"); return; }
        if (App.TestMode) _copied = text;
        else FileOperations.CopyText(text);
        Note(cut ? "Copied (only the first 10 million characters)" : "Copied");
    }

    private void PaintMarks(DrawingContext dc, int page, Rect at)
    {
        var points = _sizes![page];
        void Fill(Brush brush, IEnumerable<Rect> areas)
        {
            var shape = new GeometryGroup { FillRule = FillRule.Nonzero };
            double s = at.Width / (_rotate % 2 == 0 ? points.W : points.H);
            foreach (var area in areas)
            {
                Point a = PdfLayout.Turned(area.TopLeft, points, _rotate), b = PdfLayout.Turned(area.BottomRight, points, _rotate);
                shape.Children.Add(new RectangleGeometry(new Rect(new Point(at.X + a.X * s, at.Y + a.Y * s), new Point(at.X + b.X * s, at.Y + b.Y * s))));
            }
            if (shape.Children.Count > 0) dc.DrawGeometry(brush, null, shape);
        }
        PaintFields(dc, page);
        PaintHits(page, Fill);
        if (!HasSelection || !_text.TryGetValue(page, out var t)) return;
        var (from, to) = Selection;
        if (page < from.Page || page > to.Page) return;
        Fill(SelectionBrush, PdfText.Areas(t.Boxes, page == from.Page ? from.Caret : 0, page == to.Page ? to.Caret : int.MaxValue));
    }

    private IEnumerable<(string Name, string Says, bool Enabled, Action Do)> MenuItems(Point at)
    {
        if (_markOpen && CanMark && MarkAt(at) is { } mark)
        {
            if (mark.Kind is PdfMarkKind.Note or PdfMarkKind.Text) yield return ("Edit text", "", true, () => { Select(mark); StartText(mark.Kind, mark.Page, PdfAnnots.Origin(mark.Area, mark.Turn), mark); });
            yield return ("Delete markup", KeyText("viewerdelete"), true, () => { Select(mark); DeleteSelected(); });
        }
        yield return ("Copy", KeyText("viewercopy"), HasSelection, () => CopySelection());
        yield return ("Select all", "Ctrl+A", true, SelectAll);
        if (LinkAt(at)?.Uri is { } uri)
            yield return ("Copy link address", "", true, () => CopyLink(at));
        if (_markOpen && CanMark && HasSelection)
        {
            yield return ("Highlight", "", true, () => MarkSelection(PdfMarkKind.Highlight));
            yield return ("Underline", "", true, () => MarkSelection(PdfMarkKind.Underline));
            yield return ("Strikethrough", "", true, () => MarkSelection(PdfMarkKind.Strikeout));
        }
        yield return ("Find…", KeyText("search"), true, OpenFind);
        if (!_readOnly) yield return ("Markup tools", KeyText("viewermarkup"), true, ToggleMarkup);
        if (_markOpen) yield return ("New signature…", "", CanMark, NewSignature);
        if (_form != null && Doc != null && !_readOnly)
        {
            yield return ("Save", KeyText("viewersave"), Dirty, () => Command("save"));
            yield return ("Undo", KeyText("undo"), Doc.CanUndo, () => Command("undo"));
            yield return ("Redo", KeyText("viewerredo"), Doc.CanRedo, () => Command("redo"));
        }
        yield return ("Print…", KeyText("viewerprint"), true, () => ShowPrint());
        yield return ("Document properties", KeyText("viewerinfo"), true, ToggleProperties);
    }

    /// <summary>The address of the link at a point of the pages' area goes to the clipboard; false with no link there.</summary>
    private bool CopyLink(Point at)
    {
        if (LinkAt(at)?.Uri is not { } uri) return false;
        if (App.TestMode) _copied = uri; else FileOperations.CopyText(uri);
        return true;
    }

    private static string KeyText(string id) => Core.Settings.Shortcuts.Get(id);

    /// <summary>--menu open pdf (test mode): the pages' menu for the middle of the view, open.</summary>
    internal void TestOpenMenu()
    {
        FillMenu(_surface.ContextMenu!, new Point(_surface.ActualWidth / 2, _surface.ActualHeight / 2));
        _surface.ContextMenu!.PlacementTarget = _surface;
        _surface.ContextMenu.IsOpen = true;
    }

    private void FillMenu(ContextMenu menu, Point at)
    {
        menu.Items.Clear();
        foreach (var (name, gesture, enabled, run) in MenuItems(at).ToList())
        {
            var item = new MenuItem { Header = name, InputGestureText = gesture, IsEnabled = enabled };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
    }
}
