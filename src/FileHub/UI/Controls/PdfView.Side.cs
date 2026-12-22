using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace FileHub.UI.Controls;

/// <summary>The PDF viewer's sidebar in place (open or not and how wide, remembered for the session), and what the viewer's
/// text, search and sidebar report to tests (--viewer pdf …, --viewer-state).</summary>
public sealed partial class PdfView
{
    private static bool _sideOpen;
    private static double _sideWidth = 150;
    private readonly PdfSidebar _sidebar = new();
    private Grid _side = null!;
    // never Auto: an Auto column in the star row is measured with no height limit first, and the thumbnail list then makes
    // every one of a long file's rows (seconds frozen)
    private readonly ColumnDefinition _sideColumn = new() { Width = new GridLength(0) };
    private bool _triedPassword;

    private Grid BuildSidebar()
    {
        var grip = new Thumb { Width = 5, HorizontalAlignment = HorizontalAlignment.Right, Cursor = Cursors.SizeWE, Opacity = 0 };
        grip.DragDelta += (_, e) =>
        {
            _sideWidth = Math.Clamp(_side.ActualWidth + e.HorizontalChange, 100, Math.Max(100, Math.Min(400, ActualWidth / 2)));
            _sideColumn.Width = new GridLength(_sideWidth);
        };
        var edge = new Border { BorderThickness = new Thickness(0, 0, 1, 0), Child = _sidebar };
        edge.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        edge.SetResourceReference(Border.BackgroundProperty, "CardBackgroundBrush");
        _sidebar.Chosen += (page, down, address) => Follow(page, down, address);
        _sidebar.ThumbsWanted += jobs => _client?.WantThumbs(jobs);
        _sidebar.OutlineWanted += () => _client?.WantOutline();
        _sidebar.IsVisibleChanged += (_, _) => _sidebar.Ask();
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(_side = new Grid { Visibility = Visibility.Collapsed, Children = { edge, grip } }, true);
        return _side;
    }

    private void ToggleSidebar()
    {
        _sideOpen = !_sideOpen;
        ShowSidebar();
        if (!_sideOpen) KeysBack?.Invoke();
    }

    private void ShowSidebar()
    {
        bool shown = _sideOpen && !_chromeHidden && _sizes != null;
        _side.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        // a narrow side pane keeps most of its width for the page
        _sideColumn.Width = new GridLength(shown ? Math.Min(_sideWidth, Math.Max(120, ActualWidth * 0.4)) : 0);
        if (!shown || _layout == null) { _client?.WantThumbs(Array.Empty<Core.Pdf.PdfJob>()); return; }
        _sidebar.SetPages(_sizes!, _rotate, Dpi);
        _sidebar.SetCurrent(_layout.Current(_y, ViewH));
    }

    /// <summary>The thumbnails or outline have the keys: arrows and Enter are theirs, not the viewer's.</summary>
    public bool SidebarHasKeys => _sidebar.IsKeyboardFocusWithin;

    private void AddTextInfo(Dictionary<string, object?> info)
    {
        if (HasSelection)
        {
            var (from, to) = Selection;
            info["selection"] = $"{from.Page + 1}:{from.Caret} - {to.Page + 1}:{to.Caret}";
        }
        if (_form != null) info["form"] = FormInfo();
        if (_markOpen || _listed.Count > 0) info["markup"] = new
        {
            open = _markOpen, tool = _tool == NoTool ? null : _tool.ToString(), selected = _selMark == null ? null : $"{_selMark.Kind} page {_selMark.Page + 1} #{_selMark.Index} at {_selMark.Area.X:0},{_selMark.Area.Y:0} {_selMark.Area.Width:0}x{_selMark.Area.Height:0}",
            marks = string.Join("; ", _text.OrderBy(t => t.Key).SelectMany(t => t.Value.Marks).Take(40).Select(m => $"p{m.Page + 1} {m.Kind} {m.Area.X:0},{m.Area.Y:0} {m.Area.Width:0}x{m.Area.Height:0} {m.Color & 0xFFFFFF:X6} {m.Text}".TrimEnd())),
            comments = _sidebar.CommentsShown ? _listed.Count : (int?)null, typing = _draft?.Kind.ToString(), undo = Doc?.CanUndo,
        };
        info["textPages"] = _text.Count; info["copied"] = _copied; info["opened"] = _opened; info["note"] = _note.Visibility == Visibility.Visible ? _noteText.Text : null;
        if (IsFinding) info["find"] = new { text = _findText, count = _findCount.Text, hits = _hitCount, page = _hit?.Page + 1, searched = _searched, done = _findDone, firstHitMs = _firstHitMs, ms = _findMs };
        if (_side.Visibility == Visibility.Visible) info["sidebar"] = new { outline = _sidebar.OutlineShown, thumbs = _sidebar.Thumbs, rows = _sidebar.Rows, entries = _sidebar.Marks, width = _side.ActualWidth };
        if (_propertiesCard.Visibility == Visibility.Visible) info["properties"] = string.Join("; ", Properties().Select(p => p.Label + ": " + p.Value));
        if (_passwordRow.Visibility == Visibility.Visible) info["passwordBox"] = true;
    }

    // ------------------------------------------------------------------ tests (no real input)

    /// <summary>--viewer pdf &lt;command&gt; [argument]: what the find box, sidebar, password box and menu do.</summary>
    public bool Test(string command, string arg)
    {
        if (FormTest(command, arg) is { } done) return done;
        switch (command)
        {
            case "find": OpenFind(); _findBox.Text = arg; break;
            case "findnext": Step(1); break;
            case "findprev": Step(-1); break;
            case "findclose": CloseFind(); break;
            case "selectall": SelectAll(); break;
            case "copy": return CopySelection();
            case "sidebar": ToggleSidebar(); break;
            case "tab": _sidebar.ShowTab(arg == "outline"); break;
            case "outline": _sidebar.Pick(true, int.Parse(arg)); break;
            case "thumb": _sidebar.Pick(false, int.Parse(arg) - 1); break;
            case "password": _password.Password = arg; Unlock(); break;
            case "properties": ToggleProperties(); break;
            case "print": return ShowPrint();
            case "printto": if (!ShowPrint()) return false; if (_printWindow is { } to) to.Output = arg; else _printTo = arg; break;
            case "printset": return arg.Split('=', 2) is [var key, var value] && _printWindow?.Set(key, value) == true;
            case "menu":   // built but not opened (a popup would take the focus); "menu x y" as fractions of the pages' area
                var f = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var at = f.Length == 2 ? new Point(double.Parse(f[0], System.Globalization.CultureInfo.InvariantCulture) * ViewW, double.Parse(f[1], System.Globalization.CultureInfo.InvariantCulture) * ViewH) : default;
                Platform.Log.Info("Test PDF menu: " + string.Join(" | ", MenuItems(at).Select(m => m.Name + (m.Enabled ? "" : " (off)"))));
                break;
            default: return false;
        }
        return true;
    }

    /// <summary>--viewer pointer / drag over the pages, at fractions of their area: the same handlers as the mouse.</summary>
    public void TestPointer(string act, double fx, double fy)
    {
        var p = new Point(fx * ViewW, fy * ViewH);
        switch (act)
        {
            case "move": Move(p, _pressed); break;
            case "down": Down(p, 1, false); break;
            case "dbl": Down(p, 2, false); Up(p); break;
            case "triple": Down(p, 3, false); Up(p); break;
            case "shift": Down(p, 1, true); Up(p); break;
            case "up": Up(p); break;
            case "leave": Hover(null); break;
        }
    }
}
