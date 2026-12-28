using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FileHub.Core.Pdf;
using FileHub.Platform;
using FileHub.UI.Tools;

namespace FileHub.UI.Controls;

/// <summary>Marking up: the tool row and colours, typing a note or added text, placing a picture or the signature, and
/// the list of comments.</summary>
public sealed partial class PdfView
{
    private sealed record Draft(PdfMarkKind Kind, int Page, Point At, int Turn, PdfMark? Existing, uint Color, double Size)
    {
        public Rect Area { get; init; }          // Retype: where the run is, and what it says
        public string Old { get; init; } = "";
    }

    private const double TextPoints = 12;
    private readonly PdfToolbar _markBar = new();
    private Draft? _draft;
    private PdfPicture? _toPlace;
    private int _listing;
    private List<PdfMark> _listed = new();
    private static readonly Dictionary<PdfMarkKind, uint> Picked = new();   // the colour of each tool, for the session

    private static uint ColourOf(PdfMarkKind kind) => Picked.TryGetValue(kind, out var c) ? c
        : kind == PdfMarkKind.Highlight || kind == PdfMarkKind.Note ? 0xFFFFD400 : kind == PdfMarkKind.Text ? 0xFF000000 : 0xFFE03030;

    private void BuildMarkBar()
    {
        _markBar.Tool += PickTool;
        _markBar.Color += PickColour;
        _markBar.Delete += DeleteSelected;
        _markBar.Comments += () => ShowComments();
        _markBar.Reduce += ReduceSize;
        // while a note is being typed the box keeps the keys, so a colour applies to it
        _markBar.Used += () => { if (_draft == null) KeysBack?.Invoke(); };
        var change = new MenuItem { Header = "New signature…" };
        change.Click += (_, _) => NewSignature();
        _markBar.Sign.ContextMenu = FileHub.UI.Common.MenuKeys.For(new ContextMenu { Items = { change } }, FileHub.Core.Keys.Area.Pdf);
        _sidebar.CommentsWanted += ListComments;
        _sidebar.CommentPicked += GoToMark;
        _sidebar.IsVisibleChanged += (_, _) => ListComments();
    }

    private void ShowMarkBar()
    {
        bool shown = _markOpen && !_chromeHidden && !_userHidden && _sizes != null;
        _markBar.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        var kind = _selMark?.Kind ?? _tool;
        uint color = _selMark != null ? _selMark.Color : _tool == NoTool ? ColourOf(PdfMarkKind.Highlight) : ColourOf(_tool);
        // colours mean the selected mark, or the armed tool
        _markBar.Show(_tool, color, _sel != null || _box >= 0, _selMark?.Recolours ?? kind is not (PdfMarkKind.Picture or PdfMarkKind.Signature or PdfMarkKind.Redact or PdfMarkKind.Retype or NoTool) && _box < 0);
    }

    private void ToggleMarkup()
    {
        Commit();
        _markOpen = !_markOpen;
        if (!_markOpen) { _tool = NoTool; _drag = null; Deselect(); _surface.Cursor = null; }
        else if (!CanMark) Note(WhyNot(), 4);
        ShowFormTools();
        ShowMarkBar();
        _surface.InvalidateVisual();
    }

    private string WhyNot() => _form == null ? (_sizes == null ? "Still opening" : "This file is too big to change") :
        _form.Conflict ? "Save or discard your earlier changes first" : _form.Elsewhere ? "This file is being changed in another FileHub view" : "This form can't be changed here";

    private void OpenMarkup()
    {
        if (!_markOpen) ToggleMarkup();
    }

    /// <summary>A tool button. With text already selected, the highlight tools act on it at once; otherwise the tool is
    /// armed (again: put away).</summary>
    private void PickTool(PdfMarkKind kind)
    {
        Commit();
        CloseEditor();
        OpenMarkup();
        if (!CanMark) { Note(WhyNot(), 4); return; }
        if (kind is PdfMarkKind.Highlight or PdfMarkKind.Underline or PdfMarkKind.Strikeout && HasSelection) { MarkSelection(kind); return; }
        _toPlace = null;
        if (_tool == kind) { _tool = NoTool; _surface.Cursor = null; ShowMarkBar(); return; }
        _tool = NoTool;
        _anchor = _caret = default;
        Deselect();
        switch (kind)
        {
            case PdfMarkKind.Picture:
                if (App.TestMode) break;   // a test names the file (--viewer pdf picture <file>)
                var open = new Microsoft.Win32.OpenFileDialog { Title = "Add a picture", Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp|All files|*.*" };
                if (open.ShowDialog(Window.GetWindow(this)) == true) ArmPicture(kind, open.FileName);
                KeysBack?.Invoke();
                break;
            case PdfMarkKind.Signature:
                if (System.IO.File.Exists(SignatureWindow.File)) ArmPicture(kind, SignatureWindow.File);
                else NewSignature();
                break;
            default:
                _tool = kind;
                Note(kind switch
                {
                    PdfMarkKind.Highlight or PdfMarkKind.Underline or PdfMarkKind.Strikeout => "Drag over text",
                    PdfMarkKind.Pen => "Draw on the page (Esc when done)",
                    PdfMarkKind.Note or PdfMarkKind.Text => "Click where it goes",
                    PdfMarkKind.Redact => "Drag over what must go (Esc when done)",
                    PdfMarkKind.Retype => "Click the text with the typo",
                    _ => "Drag on the page",
                }, 3);
                break;
        }
        ShowMarkBar();
    }

    private void NewSignature()
    {
        var path = _path;
        SignatureWindow.Open(Window.GetWindow(this), () =>
        {
            if (_path != path) return;
            OpenMarkup();
            if (CanMark) ArmPicture(PdfMarkKind.Signature, SignatureWindow.File);
        });
    }

    private void ArmPicture(PdfMarkKind kind, string file)
    {
        try { _toPlace = PdfPicture.Load(file); }
        catch (Exception e) { Log.Warn($"PDF picture {file}: {e.Message}"); Note("Couldn't read that picture", 4); return; }
        _tool = kind;
        _surface.Cursor = Cursors.Cross;
        Note(kind == PdfMarkKind.Signature ? "Click where to sign" : "Click where the picture goes", 4);
        ShowMarkBar();
    }

    /// <summary>The armed picture or signature, centred on the click, at a sensible size for the page.</summary>
    private void PlaceArmed(PdfMarkKind kind, int page, Point at)
    {
        if (_toPlace is not { } p) return;
        _toPlace = null;
        var (pageW, pageH) = _sizes![page];
        var seen = _rotate % 2 == 0 ? new Size(pageW, pageH) : new Size(pageH, pageW);
        double width = kind == PdfMarkKind.Signature ? 150 : p.Width * 0.75, height = width * p.Height / p.Width;
        double s = Math.Min(1, Math.Min(seen.Width * (kind == PdfMarkKind.Signature ? 0.6 : 0.5) / width, (kind == PdfMarkKind.Signature ? 70 : seen.Height * 0.5) / height));
        SendMark(new(PdfMarkOp.Add, kind, page) { At = at, Turn = _rotate, Width = width * s, Height = height * s, Image = p.Data, ImageW = p.RawWidth, ImageH = p.RawHeight });
    }

    private void PickColour(uint color)
    {
        if (_selMark is { Recolours: true, Key.Length: > 0 } m && CanMark)
        {
            Picked[m.Kind] = color;
            if (m.Kind == PdfMarkKind.Text) SendText(new(m.Kind, m.Page, PdfAnnots.Origin(m.Area, m.Turn), m.Turn, m, color, TextSize(m)), m.Text);
            else SendMark(new(PdfMarkOp.Change, m.Kind, m.Page) { Index = m.Index, Key = m.Key, Color = color });
            _selMark = m with { Color = color, Key = "" };
        }
        else if (_tool != NoTool) Picked[_tool] = color;
        if (_editor is TextBox box && _draft != null)
        {
            _draft = _draft with { Color = color };
            if (_draft.Kind == PdfMarkKind.Text) box.Foreground = Paints(color);
        }
        ShowMarkBar();
    }

    private static SolidColorBrush Paints(uint argb) => new(Color.FromRgb((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));

    private void MarkSelection(PdfMarkKind kind)
    {
        if (!HasSelection || !CanMark) return;
        var (from, to) = Selection;
        SendMark(new(PdfMarkOp.Add, kind, from.Page) { From = from.Caret, ToPage = to.Page, To = to.Caret, Color = ColourOf(kind) });
        _anchor = _caret = default;
        _surface.InvalidateVisual();
    }

    // ------------------------------------------------------------------ typing a note or added text

    private static double TextSize(PdfMark m)
    {
        var seen = PdfAnnots.Seen(m.Area, m.Turn);
        return seen.Height / (PdfAnnots.LineSpacing * m.Text.Split('\n').Length);
    }

    private void StartText(PdfMarkKind kind, int page, Point at, PdfMark? existing)
    {
        Commit();
        CloseEditor();
        if (_client == null || !CanMark) return;
        var draft = new Draft(kind, page, at, existing?.Turn ?? _rotate, existing,
            existing is { Color: not 0 } ? existing.Color : ColourOf(kind), existing != null && kind == PdfMarkKind.Text ? TextSize(existing) : TextPoints);
        var box = new TextBox
        {
            Name = "PdfMarkText", Text = existing?.Text.ReplaceLineEndings("\n") ?? "", AcceptsReturn = true, MaxLength = PdfAnnots.MaxText,
            Background = Brushes.White, Foreground = kind == PdfMarkKind.Text ? Paints(draft.Color) : Brushes.Black, CaretBrush = Brushes.Black,
            BorderThickness = new Thickness(1.5), MinHeight = 0, Padding = new Thickness(2, 0, 2, 0),
            TextWrapping = kind == PdfMarkKind.Note ? TextWrapping.Wrap : TextWrapping.NoWrap,
        };
        box.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");
        _draft = draft;
        Host(box, kind == PdfMarkKind.Note ? "Note text" : "Text to add");
        Note("Enter to keep, Shift+Enter for a new line, Esc to drop", 4);
        if (App.TestMode) return;
        Dispatcher.BeginInvoke(() => { if (_editor == box) { box.Focus(); box.CaretIndex = box.Text.Length; } }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void PlaceDraft()
    {
        if (_draft is not { } d || _editor is not TextBox box || _layout == null) return;
        var at = ToView(d.Page, d.At);
        double s = PointsToView(d.Page);
        if (d.Kind == PdfMarkKind.Retype)
        {
            var run = ToView(d.Page, d.Area);
            box.FontSize = Math.Clamp(Math.Min(run.Width, run.Height) * 0.75, 9, 72);
            box.Width = double.NaN; box.Height = double.NaN; box.MinWidth = Math.Max(120, run.Width + 12);
            at = new(Math.Max(0, run.X - 3), Math.Max(0, run.Y - 2));
        }
        else if (d.Kind == PdfMarkKind.Note)
        {
            box.Width = Math.Min(220, Math.Max(120, ViewW - 8)); box.Height = 90; box.FontSize = 13;
            at = new(Math.Max(0, Math.Min(at.X, ViewW - box.Width)), Math.Max(0, Math.Min(at.Y, ViewH - box.Height)));
        }
        else
        {
            box.FontFamily = new FontFamily("Arial");
            box.FontSize = Math.Clamp(d.Size * s, 6, 200);
            box.Width = double.NaN; box.Height = double.NaN; box.MinWidth = Math.Min(120, Math.Max(40, ViewW - at.X));
            at = new(at.X - 3, at.Y);
        }
        Canvas.SetLeft(box, at.X);
        Canvas.SetTop(box, at.Y);
    }

    /// <summary>What's typed becomes the note or text (nothing typed: nothing, or the old one goes).</summary>
    private void CommitDraft()
    {
        if (_draft is not { } d || _editor is not TextBox box) return;
        _draft = null;
        string text = box.Text.ReplaceLineEndings("\n").TrimEnd();
        if (_client == null || !CanMark) return;
        if (d.Kind == PdfMarkKind.Retype)
        {
            if (text != d.Old) SendMark(new(PdfMarkOp.Change, PdfMarkKind.Retype, d.Page) { At = d.At, Key = d.Old, Text = text });
        }
        else if (d.Existing is { } old)
        {
            if (text == old.Text.ReplaceLineEndings("\n") && d.Color == old.Color) return;
            if (text.Trim().Length == 0) SendMark(new(PdfMarkOp.Delete, old.Kind, old.Page) { Index = old.Index, Key = old.Key });
            else if (d.Kind == PdfMarkKind.Text) SendText(d, text);
            else SendMark(new(PdfMarkOp.Change, old.Kind, old.Page) { Index = old.Index, Key = old.Key, Text = text, Color = d.Color == old.Color ? 0 : d.Color });
            Deselect();
        }
        else if (text.Trim().Length > 0)
        {
            if (d.Kind == PdfMarkKind.Text) SendText(d, text);
            else SendMark(new(PdfMarkOp.Add, d.Kind, d.Page) { At = d.At, Turn = d.Turn, Text = text, Color = d.Color });
        }
    }

    private void SendText(Draft d, string text)
    {
        var edit = new PdfMarkEdit(d.Existing == null ? PdfMarkOp.Add : PdfMarkOp.Replace, PdfMarkKind.Text, d.Page)
        {
            Index = d.Existing?.Index ?? -1, Key = d.Existing?.Key ?? "", At = d.At, Turn = d.Turn, Text = text, Color = d.Color, Size = d.Size,
        };
        if (!PdfAnnots.Plain(text))
        {
            var p = PdfPicture.OfText(text, d.Size, d.Color);
            edit = edit with { Image = p.Data, ImageW = p.RawWidth, ImageH = p.RawHeight, Width = p.Width, Height = p.Height };
        }
        SendMark(edit);
    }

    private void DraftKey(KeyEventArgs e, Key key, ModifierKeys mods)
    {
        if (key == Key.Escape && mods == ModifierKeys.None) { e.Handled = true; _draft = null; CloseEditor(); }
        else if (key == Key.Enter && mods == ModifierKeys.None || key == Key.Tab) { e.Handled = true; Commit(); }
        else if (key == Key.S && mods.HasFlag(ModifierKeys.Control)) { e.Handled = true; Command(mods.HasFlag(ModifierKeys.Shift) ? "saveas" : "save"); }
        else if (key is Key.Z or Key.Y && mods == ModifierKeys.Control && e.OriginalSource is TextBox box && !(key == Key.Z ? box.CanUndo : box.CanRedo))
        { e.Handled = true; Command(key == Key.Z ? "undo" : "redo"); }
    }

    // ------------------------------------------------------------------ comments

    private void ShowComments()
    {
        _sideOpen = true;
        ShowSidebar();
        _sidebar.ShowComments();
    }

    private void ClearComments()
    {
        _listed = new();
        _listing++;
        _sidebar.SetComments(_listed, false);
    }

    /// <summary>Reads every page's markup again, while the list is showing.</summary>
    private void ListComments()
    {
        if (_client == null || !_sidebar.CommentsShown || _sizes == null) return;
        _listed = new();
        _client.ListMarks(++_listing);
    }

    private void CommentsArrived(int generation, PdfMark[] marks, bool end)
    {
        if (generation != _listing) return;
        _listed.AddRange(marks);
        // a long file fills the list as it goes; a short one swaps in one go
        if (end || _listed.Count <= 200) _sidebar.SetComments(_listed, end);
    }

    private void GoToMark(PdfMark mark)
    {
        if (_layout == null || mark.Page >= _layout.Count) return;
        var r = ToView(mark.Page, mark.Area);
        if (r.Top < 0 || r.Bottom > ViewH || r.Left < 0 || r.Right > ViewW)
            ScrollTo(r.Left < 0 || r.Right > ViewW ? _x + r.Left - 20 : _x, _y + r.Top - ViewH / 3);
        if (!mark.Editable) return;
        OpenMarkup();
        _tool = NoTool;
        Select(mark);
    }
}
