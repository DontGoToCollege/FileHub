using FileHub.UI.Common;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FileHub.Core.Pdf;

namespace FileHub.UI.Controls;

/// <summary>
/// Filling a form: the fields are tinted on the page, and the one being filled gets a real Windows control over it (text
/// box, tick box, drop-down or list, so typing, the clipboard, input methods and screen readers work as anywhere). What's
/// entered goes to the helper, which types it into the PDF; the page is then drawn again.
/// </summary>
public sealed partial class PdfView
{
    private PdfFormState? _form;
    private Dictionary<int, List<PdfWidget>> _widgets = new();
    private readonly Canvas _fieldLayer = new() { ClipToBounds = true };
    private FrameworkElement? _editor;
    private PdfWidget? _field;          // the one the editor is for
    private string _sent = "";          // what the editor's text was when it was last sent (or opened)
    private bool _placing;

    private static readonly Brush FieldTint = Frozen(0x24, 0x22, 0x66, 0xFF);

    /// <summary>The keys are a field's: the window's shortcuts leave them alone.</summary>
    public static bool IsFieldEditor(IInputElement? e)
    {
        for (var d = e as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is FrameworkElement { Tag: "PdfField" }) return true;
        return false;
    }

    private bool CanFill => !_readOnly && _form is { Conflict: false, Elsewhere: false } f && f.FormType != PdfForms.XfaDynamic;

    private void ClearForm()
    {
        CloseEditor();
        _form = null;
        _widgets = new();
    }

    private void FormArrived(PdfFormState state)
    {
        _form = state;
        _widgets = state.Info.Widgets.GroupBy(w => w.Page).ToDictionary(g => g.Key, g => g.ToList());
        if (state.Redraw) Redraw();
        if (_field != null)
        {
            var now = WidgetAt(_field.Page, _field.Index);
            if (now == null || !CanFill) CloseEditor();
            else
            {
                // the value can change under the editor (undo, a total, the field's length limit)
                bool stale = now.Value != _field.Value || now.Checked != _field.Checked || !now.Selected.SequenceEqual(_field.Selected);
                _field = now;
                if (stale) Fill(now);
            }
        }
        MarksChanged(state);
        ShowMarkBar();
        if (state.Refused.Length > 0) Note(state.Refused, 5);
        else if (state.Note.Length > 0) Note(state.Note, 6);
        ShowFormBar();
        _surface.InvalidateVisual();
    }

    private PdfWidget? WidgetAt(int page, int index) => _widgets.GetValueOrDefault(page)?.FirstOrDefault(w => w.Index == index);

    /// <summary>The field under a point of the view.</summary>
    private PdfWidget? FieldAt(Point view)
    {
        if (_layout == null || _widgets.Count == 0) return null;
        var (page, at) = PageUnder(view);
        return _widgets.GetValueOrDefault(page)?.LastOrDefault(w => !w.Hidden && w.Fillable && w.Area.Contains(at));
    }

    /// <summary>Where a field is in the view now.</summary>
    private Rect ViewRect(PdfWidget w)
    {
        var r = _layout![w.Page];
        var points = _sizes![w.Page];
        double s = r.Width / (_rotate % 2 == 0 ? points.W : points.H);
        Point a = PdfLayout.Turned(w.Area.TopLeft, points, _rotate), b = PdfLayout.Turned(w.Area.BottomRight, points, _rotate);
        var rect = new Rect(a, b);
        return new Rect(r.X - _x + rect.X * s, r.Y - _y + rect.Y * s, rect.Width * s, rect.Height * s);
    }

    private void PaintFields(DrawingContext dc, int page)
    {
        if (!CanFill || !_widgets.TryGetValue(page, out var list)) return;
        foreach (var w in list)
            if (w.Fillable && !(_field?.Page == page && _field.Index == w.Index)) dc.DrawRectangle(FieldTint, null, ViewRect(w));
    }

    // ------------------------------------------------------------------ the editor

    /// <summary>Puts the control for a field over it; a tick box is ticked at once when it was clicked.</summary>
    private void Activate(PdfWidget w, bool clicked)
    {
        Commit();
        CloseEditor();
        if (_client == null || _layout == null || !w.Fillable) return;
        if (!CanFill)
        {
            Note(_form?.Conflict == true ? "Save or discard your earlier changes first" : _form?.Elsewhere == true ? "This form is being filled in another FileHub view" : "This form can't be filled here", 4);
            return;
        }
        _field = w;
        Host(Make(w), w.Label.Length > 0 ? w.Label : w.Name);
        _surface.InvalidateVisual();
        if (clicked && w.Type is PdfFieldType.CheckBox or PdfFieldType.Radio) _client.Edit(new(PdfEditKind.Toggle, w.Page, w.Index) { Name = w.Name });
        if (App.TestMode) return;   // a test drives a window that must not take focus
        var editor = _editor;
        Dispatcher.BeginInvoke(() =>
        {
            if (_editor != editor) return;
            editor!.Focus();
            // clicked: typing adds to what's there; tabbed into: typing replaces it
            if (editor is TextBox t) { if (clicked) t.CaretIndex = t.Text.Length; else t.SelectAll(); }
            else if (clicked && editor is ComboBox { IsEditable: false } c) c.IsDropDownOpen = true;
            // the click that made the list also picks what's under it
            else if (clicked && editor is ListBox list)
                for (var d = list.InputHitTest(Mouse.GetPosition(list)) as DependencyObject; d != null; d = VisualTreeHelper.GetParent(d))
                    if (d is ListBoxItem item) { item.IsSelected = list.SelectionMode == SelectionMode.Single || !item.IsSelected; break; }
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>Puts a control over the page: a field's, or the box a note or added text is typed in.</summary>
    private void Host(FrameworkElement editor, string name)
    {
        _editor = editor;
        _editor.Tag = "PdfField";
        AutomationProperties.SetName(_editor, name);
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(_editor, true);
        _editor.PreviewKeyDown += EditorKey;
        // Save is greyed until something changed: typing counts at once, not only when the field is left
        _editor.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => _save.IsEnabled = true));
        var made = _editor;
        _editor.IsKeyboardFocusWithinChanged += (_, e) =>
        {
            // the keys went elsewhere in the window: what's there is taken. Not to the box's own right-click menu (Paste),
            // nor to another program (to copy something): the field waits for those
            if ((bool)e.NewValue) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_editor != made || made.IsKeyboardFocusWithin || made is ComboBox { IsDropDownOpen: true }) return;
                if (Keyboard.FocusedElement is MenuItem or System.Windows.Controls.ContextMenu || Window.GetWindow(made) is not { IsActive: true }) return;
                Commit();
                CloseEditor();
            });
        };
        _fieldLayer.Children.Add(_editor);
        PlaceEditor();
    }

    private FrameworkElement Make(PdfWidget w)
    {
        // on the page, which is white in every theme
        void Look(Control c)
        {
            c.Background = Brushes.White; c.Foreground = Brushes.Black;
            c.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");
            c.BorderThickness = new Thickness(1.5);
            c.MinHeight = 0; c.MinWidth = 0;
        }
        _sent = w.Value.Replace("\r\n", "\n").Replace('\r', '\n');
        switch (w.Type)
        {
            case PdfFieldType.CheckBox or PdfFieldType.Radio:
            {
                // drawn by the page underneath; this is its focus ring and what the keyboard presses
                var b = new Button { Name = "PdfCheck", Background = Brushes.Transparent, BorderThickness = new Thickness(1.5), MinHeight = 0, MinWidth = 0, Padding = default, Style = BareButton() };
                b.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");
                b.Click += (_, _) => { if (_field != null) _client?.Edit(new(PdfEditKind.Toggle, _field.Page, _field.Index) { Name = _field.Name }); };
                return b;
            }
            case PdfFieldType.Text when w.Password:
            {
                var p = new PasswordBox { Name = "PdfField", Password = w.Value, Padding = new Thickness(1, 0, 1, 0), VerticalContentAlignment = VerticalAlignment.Center };
                if (w.MaxLen > 0) p.MaxLength = w.MaxLen;
                Look(p);
                return p;
            }
            case PdfFieldType.Text:
            {
                var t = new TextBox
                {
                    Name = "PdfField", Text = _sent, Padding = new Thickness(1, 0, 1, 0), MaxLength = w.MaxLen,
                    AcceptsReturn = w.Multiline, TextWrapping = w.Multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    VerticalContentAlignment = w.Multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
                };
                Look(t);
                return t;
            }
            case PdfFieldType.Combo:
            {
                var c = new ComboBox { Name = "PdfField", ItemsSource = w.Options, IsEditable = w.EditableCombo, Padding = new Thickness(2, 0, 2, 0), VerticalContentAlignment = VerticalAlignment.Center };
                c.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");
                c.MinHeight = 0; c.MinWidth = 0;
                c.SelectedIndex = Array.IndexOf(w.Selected, true);
                if (w.EditableCombo) c.Text = w.Value;
                c.SelectionChanged += (_, _) =>
                {
                    if (_placing || c.SelectedIndex < 0 || _field == null) return;
                    _sent = (string)c.SelectedItem;
                    _client?.Edit(new(PdfEditKind.Choose, _field.Page, _field.Index, "", new[] { c.SelectedIndex }) { Name = _field.Name });
                };
                return c;
            }
            default:
            {
                var list = new ListBox { Name = "PdfField", ItemsSource = w.Options, SelectionMode = w.MultiSelect ? SelectionMode.Multiple : SelectionMode.Single };
                Look(list);
                Select(list, w);
                list.SelectionChanged += (_, _) =>
                {
                    if (_placing || _field == null) return;
                    var chosen = list.SelectedItems.Cast<object>().Select(o => list.Items.IndexOf(o)).ToArray();
                    _client?.Edit(new(PdfEditKind.Choose, _field.Page, _field.Index, "", chosen) { Name = _field.Name });
                };
                return list;
            }
        }
    }

    private static Style BareButton()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        return new Style(typeof(Button)) { Setters = { new Setter(Control.TemplateProperty, new ControlTemplate(typeof(Button)) { VisualTree = border }) } };
    }

    private static void Select(ListBox list, PdfWidget w)
    {
        if (!w.MultiSelect) { list.SelectedIndex = Array.IndexOf(w.Selected, true); return; }
        list.SelectedItems.Clear();
        for (int i = 0; i < w.Options.Length; i++) if (w.Selected[i]) list.SelectedItems.Add(list.Items[i]);
    }

    /// <summary>The editor shows the field's value as it now is.</summary>
    private void Fill(PdfWidget w)
    {
        _placing = true;
        string value = w.Value.Replace("\r\n", "\n").Replace('\r', '\n');
        switch (_editor)
        {
            case TextBox t: if (t.Text != value) { t.Text = value; t.CaretIndex = value.Length; } _sent = value; break;
            case PasswordBox p: p.Password = value; _sent = value; break;
            case ComboBox c: c.SelectedIndex = Array.IndexOf(w.Selected, true); if (c.IsEditable) c.Text = w.Value; _sent = value; break;
            case ListBox list: Select(list, w); break;
        }
        _placing = false;
    }

    private void PlaceEditor()
    {
        if (_draft != null) { PlaceDraft(); return; }
        if (_editor == null || _field == null || _layout == null) return;
        var r = ViewRect(_field);
        double zoom = _layout[_field.Page].Width / (_rotate % 2 == 0 ? _sizes![_field.Page].W : _sizes![_field.Page].H);
        if (_editor is Control c)
        {
            double size = _field.Multiline || _field.Type == PdfFieldType.List ? 11 * zoom : Math.Min(r.Height * 0.68, 12 * zoom);
            c.FontSize = Math.Clamp(size, 6, 72);
        }
        _editor.Width = Math.Max(10, r.Width);
        _editor.Height = Math.Max(10, r.Height);
        Canvas.SetLeft(_editor, r.X);
        Canvas.SetTop(_editor, r.Y);
    }

    /// <summary>Sends what has been typed, if it's new. True when something went.</summary>
    public bool Commit()
    {
        if (_draft != null) { CommitDraft(); CloseEditor(); return true; }
        if (_editor == null || _field == null || _client == null) return false;
        string? text = _editor switch { TextBox t => t.Text, PasswordBox p => p.Password, ComboBox { IsEditable: true } c => c.Text, _ => null };
        if (text == null) return false;
        text = text.Replace("\r\n", "\n");
        if (text == _sent) return false;
        _sent = text;
        _client.Edit(new(PdfEditKind.Text, _field.Page, _field.Index, text) { Name = _field.Name });
        return true;
    }

    private void CloseEditor()
    {
        if (_editor == null) return;
        var editor = _editor;
        _editor = null; _field = null; _draft = null;
        bool had = editor.IsKeyboardFocusWithin;
        _fieldLayer.Children.Remove(editor);
        if (had) KeysBack?.Invoke();
        _surface.InvalidateVisual();
    }

    private void EditorKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = KeyInput.Modifiers;
        if (_draft != null) { DraftKey(e, key, mods); return; }
        if (key == Key.Tab && mods is ModifierKeys.None or ModifierKeys.Shift) { e.Handled = true; TabOn(mods == ModifierKeys.Shift); }
        else if (key == Key.Escape && mods == ModifierKeys.None)
        {
            if (_editor is ComboBox { IsDropDownOpen: true }) return;
            e.Handled = true;
            CloseEditor();   // what was typed and not yet sent is dropped
        }
        else if (key == Key.Enter && mods == ModifierKeys.None && _editor is TextBox { AcceptsReturn: false } or PasswordBox or ComboBox { IsDropDownOpen: false } or ListBox)
        {
            e.Handled = true;
            Commit();
            CloseEditor();
        }
        // Ctrl+Z / Ctrl+Y: a box's own typing first; with none of that (a tick box, a list, a box just tabbed into) the form's
        else if (key is Key.Z or Key.Y && mods == ModifierKeys.Control && (e.OriginalSource is not (System.Windows.Controls.Primitives.TextBoxBase or PasswordBox)
            || e.OriginalSource is TextBox box && !(key == Key.Z ? box.CanUndo : box.CanRedo))) { e.Handled = true; Command(key == Key.Z ? "undo" : "redo"); }
        else if (key == Key.S && mods.HasFlag(ModifierKeys.Control)){ e.Handled = true; Command(mods.HasFlag(ModifierKeys.Shift) ? "saveas" : "save"); }
    }

    /// <summary>Tab and Shift+Tab: the next field in the file's order, scrolled into view.</summary>
    private void TabOn(bool back)
    {
        if (_form == null || _field == null || _layout == null) return;
        var next = PdfForms.Next(_form.Info.Widgets, _field.Page, _field.Index, back);
        Commit();
        if (next == null) { CloseEditor(); return; }
        var r = ViewRect(next);
        if (r.Top < 0 || r.Bottom > ViewH || r.Left < 0 || r.Right > ViewW)
            ScrollTo(r.Left < 0 || r.Right > ViewW ? _x + r.Left - 20 : _x, r.Top < 0 || r.Bottom > ViewH ? _y + r.Top - ViewH / 3 : _y);
        Activate(next, false);
    }
}
