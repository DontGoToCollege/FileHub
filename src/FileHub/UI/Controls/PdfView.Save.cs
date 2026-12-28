using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using FileHub.Core.Pdf;
using FileHub.Platform;

namespace FileHub.UI.Controls;

/// <summary>Saving a filled form from the PDF viewer: Save, Save as and a flattened copy, undo and redo, and the bar that
/// says what state the file is in.</summary>
public sealed partial class PdfView
{
    private readonly StackPanel _formBar = new() { Visibility = Visibility.Collapsed };
    private readonly List<Button> _formButtons = new();
    private Button _save = null!, _undo = null!, _redo = null!;
    private (PdfSaveResult Result, string Message)? _failed;
    private DateTime _ownWrite;
    private bool _discardAsked, _barClosed;

    /// <summary>A file was saved under another name.</summary>
    public event Action<string>? SavedAs;
    /// <summary>The shown file became unsaved (or a change to it is on its way).</summary>
    public event Action<string>? Unsaved;

    public string? Path_ => _path;
    public bool HasForm => _client != null && _form != null;
    private PdfDoc? Doc => _form?.Doc;
    private bool Dirty => Doc is { Dirty: true };

    /// <summary>The viewer holds something a reload of the file would lose, or the file's new date is our own save.</summary>
    public bool KeepsFile(DateTime modifiedUtc) => _path != null && (Dirty || _editor != null || _client?.Busy == true
        || _ownWrite != default && Math.Abs((modifiedUtc - _ownWrite).TotalSeconds) < 2);

    /// <summary>Unsaved, or about to be.</summary>
    public bool HasChanges => _path != null && (Dirty || _client?.Busy == true && _form != null);

    public bool UndoKey(bool redo)
    {
        string command = redo ? "redo" : "undo";
        if (_boxesLast && (redo ? _boxRedo : _boxUndo).Count > 0) { Command(command); return true; }
        if (_form == null || !_form.Info.Widgets.Any(w => w.Fillable) && Doc == null && !_markOpen) return false;
        Command(command);
        return true;
    }

    private void AddFormTools()
    {
        Button Tool(string name, string content, string tip, string says, Action click, bool glyph)
        {
            var b = new Button { Name = name, Content = content, ToolTip = tip, Focusable = false, Visibility = Visibility.Collapsed };
            b.SetResourceReference(StyleProperty, glyph ? "IconButton" : "CommandButton");
            AutomationProperties.SetName(b, says);
            b.Click += (_, _) => { KeysBack?.Invoke(); click(); };   // Ctrl+Z and Delete then mean the file shown
            Common.KeyDispatcher.SetTipKey(b, TipKeys.GetValueOrDefault(name, Common.KeyDispatcher.None));
            _bar.Children.Add(b);
            _formButtons.Add(b);
            return b;
        }
        _save = Tool("PdfSave", "\uE74E", "Save", "Save", () => Command("save"), true);
        Tool("PdfSaveAs", "\uE792", "Save as", "Save as", () => Command("saveas"), true);
        _undo = Tool("PdfUndo", "\uE7A7", "Undo", "Undo", () => Command("undo"), true);
        _redo = Tool("PdfRedo", "\uE7A6", "Redo", "Redo", () => Command("redo"), true);
        Tool("PdfFlatten", "Flattened copy", "Save a copy with the fields and markup made part of the pages", "Save a flattened copy", () => Command("flatten"), false);
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(_formBar, true);
    }

    private void ShowFormTools()
    {
        bool form = _form != null && _form.Info.Widgets.Any(w => w.Fillable) || Dirty || Doc != null || _markOpen && _form != null;
        foreach (var b in _formButtons) b.Visibility = form ? Visibility.Visible : Visibility.Collapsed;
        _save.IsEnabled = Dirty;
        _undo.IsEnabled = _boxesLast && _boxUndo.Count > 0 || Doc?.CanUndo == true && _form is { Conflict: false };
        _redo.IsEnabled = _boxesLast && _boxRedo.Count > 0 || Doc?.CanRedo == true && _form is { Conflict: false };
    }

    private void ClearSaving()
    {
        _failed = null; _discardAsked = _barClosed = false; _ownWrite = default;
        _formBar.Children.Clear();
        _formBar.Visibility = Visibility.Collapsed;
        foreach (var b in _formButtons) b.Visibility = Visibility.Collapsed;
    }

    private void ShowFormBar()
    {
        ShowFormTools();
        _formBar.Children.Clear();
        if (Dirty && _path != null) Unsaved?.Invoke(_path);
        void Line(string text, params (string Name, string Says, Action Do)[] buttons)
        {
            var row = new WrapPanel { Margin = new Thickness(8, 2, 8, 2), HorizontalAlignment = HorizontalAlignment.Center };
            var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 8, 2) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            row.Children.Add(label);
            foreach (var (name, says, run) in buttons)
            {
                var b = TextButton(name, says, run);
                b.Focusable = false; b.Padding = new Thickness(8, 1, 8, 1); b.Margin = new Thickness(2);
                row.Children.Add(b);
            }
            var back = new Border { Child = row, BorderThickness = new Thickness(0, 0, 0, 1) };
            back.SetResourceReference(Border.BackgroundProperty, "CardBackgroundBrush");
            back.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            _formBar.Children.Add(back);
        }
        var discard = ("PdfDiscard", _discardAsked ? "Click again to discard" : "Discard changes", (Action)(() => Command("discard")));
        var saveAs = ("PdfBarSaveAs", "Save as…", (Action)(() => Command("saveas")));
        if (_boxes.Count > 0)
            Line($"{(_boxes.Count == 1 ? "1 area" : $"{_boxes.Count} areas")} marked. Nothing is removed until you apply.",
                ("PdfApplyRedaction", "Apply redaction…", ApplyRedaction), ("PdfClearBoxes", "Clear", () => { ChangeBoxes(() => { _box = -1; _boxes.Clear(); }); KeysBack?.Invoke(); }));
        if (_form != null)
        {
            if (_form.Conflict) Line("This file changed on disk since your unsaved changes were made.", ("PdfBarSaveAs", "Save my version as…", () => Command("saveas")), discard);
            else if (_failed is { } failed)
            {
                var buttons = new List<(string, string, Action)> { saveAs };
                if (failed.Result == PdfSaveResult.Changed) { buttons.Add(("PdfReplace", "Replace it", () => Command("replace"))); buttons.Add(("PdfReload", "Reload (lose my changes)", () => Command("reload"))); }
                else if (failed.Result == PdfSaveResult.Locked) buttons.Add(("PdfRetrySave", "Try again", () => Command("save")));
                Line("Not saved: " + failed.Message.TrimEnd('.') + ". Your changes are kept.", buttons.ToArray());
            }
            else if (Dirty) Line(_form.Restored ? "Your unsaved changes from before are shown." : "Unsaved changes.", ("PdfBarSave", "Save", () => Command("save")), saveAs, discard);

            var about = new List<string>();
            if (_form.FormType == PdfForms.XfaDynamic) about.Add("This is an Adobe XFA form, which only Adobe's programs can fill.");
            else if (_form.FormType == PdfForms.XfaHybrid && Dirty) about.Add("Saving drops the form's extra Adobe (XFA) layer, so that other programs show what you filled in.");
            if (_form.Signatures > 0) about.Add(Doc is { Dirty: true, Current.Whole: true } ? "This file is signed and its pages changed, which breaks the signature: use Save as." : "This file is signed. Saving keeps the signed version inside it, but programs will report a change after signing.");
            if (_form.Info.OtherScripts) about.Add("Some of this form's automatic features (checks, dates, hidden parts) don't work here.");
            if (_form.Elsewhere) about.Add("It's being filled in another FileHub view; this one only reads.");
            if (about.Count > 0 && !_barClosed) Line(string.Join(" ", about), ("PdfBarClose", "OK", () => { _barClosed = true; ShowFormBar(); }));
        }
        _formBar.Visibility = _formBar.Children.Count > 0 && !_chromeHidden ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ commands

    /// <summary>Save, undo and the rest; false when there's nothing they apply to.</summary>
    private bool FormCommand(string cmd)
    {
        if (_client == null || _form == null) return false;
        if (cmd != "discard") _discardAsked = false;
        switch (cmd)
        {
            case "save":
                Commit();
                if (_boxes.Count > 0 && !HasChanges) { ApplyRedaction(); return true; }
                // a full rewrite over a signed file would break it: a new file is offered instead
                if (_form.Signatures > 0 && Doc is { Dirty: true, Current.Whole: true })
                {
                    Note("Changing pages breaks the signature: save as a new file", 5);
                    if (Ask(" (pages changed)", "Save as") is { } copy) SaveTo(copy, false);
                    return true;
                }
                if (_form.Conflict) { Note("This file changed on disk: use Save as", 4); return true; }
                if (!HasChanges) { Note("No changes to save"); return true; }
                SaveTo(_path!, false);
                return true;
            case "replace": if (_form.Conflict) return true; Commit(); SaveTo(_path!, true); return true;
            case "saveas": if (Ask(" (filled)", "Save as") is { } to) SaveTo(to, false); return true;
            case "flatten": if (Ask(" (flat)", "Save a flattened copy") is { } flat) FlattenTo(flat); return true;
            case "undo": if (BoxUndo(false)) return true; Commit(); CloseEditor(); _failed = null; _client.Undo(); return Doc != null || _client.Busy;
            case "redo": if (BoxUndo(true)) return true; Commit(); CloseEditor(); _failed = null; _client.Redo(); return Doc != null;
            case "discard":
                if (!_discardAsked) { _discardAsked = true; ShowFormBar(); return true; }
                _discardAsked = false; _failed = null;
                CloseEditor();
                _client.Discard();
                return true;
            case "reload":
                string path = _path!;
                CloseEditor();
                PdfDocs.Discard(path);
                _form = null;
                Open(path);
                return true;
        }
        return false;
    }

    /// <summary>Where to save to; null when cancelled. A test names the file itself (--viewer pdf saveas &lt;file&gt;).</summary>
    private string? Ask(string suffix, string title, bool fresh = false)
    {
        if (App.TestMode || _path == null) return null;
        Commit();
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = title, Filter = "PDF files|*.pdf", DefaultExt = ".pdf", AddExtension = true,
            FileName = System.IO.Path.GetFileNameWithoutExtension(_path) + suffix + ".pdf", InitialDirectory = System.IO.Path.GetDirectoryName(_path),
            OverwritePrompt = !fresh,   // fresh: a taken name is refused afterwards, so "replace it?" would mislead
        };
        for (int n = 2; fresh && File.Exists(System.IO.Path.Combine(dialog.InitialDirectory!, dialog.FileName)); n++)
            dialog.FileName = $"{System.IO.Path.GetFileNameWithoutExtension(_path)}{suffix} {n}.pdf";
        return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
    }

    private void SaveTo(string target, bool overwrite)
    {
        if (_client == null || _path == null) return;
        Commit();
        var client = _client;
        string path = _path;
        bool same = string.Equals(System.IO.Path.GetFullPath(target), System.IO.Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
        _failed = null;
        // saving is a real action: a sleeping drive is woken for it, off this thread
        if (DriveState.AsleepDrives(new[] { path, target }).Length > 0) Note("Waking the drive…", 30);
        DriveState.WhenAwake(new[] { path, target }, Dispatcher, () =>
        {
            Note("Saving…", 60);
            client.Save(target, overwrite, (result, message) =>
            {
                DateTime written = default;
                if (result == PdfSaveResult.Saved && same) try { written = File.GetLastWriteTimeUtc(target); } catch { }
                Dispatcher.BeginInvoke(() =>
                {
                    if (client != _client) return;   // another file is shown; unsaved ones have their bar there
                    if (result != PdfSaveResult.Saved)
                    {
                        _failed = (result, message);
                        Note("Not saved: " + message, 6);
                        ShowFormBar();
                        return;
                    }
                    if (same) { _ownWrite = written; Note("Saved"); ShowFormBar(); }
                    else { Note("Saved as " + target, 6); ShowFormBar(); SavedAs?.Invoke(target); }
                });
            });
        });
    }

    private void FlattenTo(string target)
    {
        if (_client == null || _path == null) return;
        Commit();
        var client = _client;
        DriveState.WhenAwake(new[] { target }, Dispatcher, () =>
        {
            Note("Saving a flattened copy…", 60);
            client.Flatten(target, (result, message) => Dispatcher.BeginInvoke(() =>
            {
                if (client != _client) return;
                Note(result == PdfSaveResult.Saved ? "Flattened copy saved as " + target : "Not saved: " + message, 6);
            }));
        });
    }

    /// <summary>For closing a tab or window: saves or drops the changes of the shown file, after any change on its way.</summary>
    public Task<(bool Ok, string Message)> Finish(bool save)
    {
        var done = new TaskCompletionSource<(bool, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_client == null || _path == null) done.SetResult((true, ""));
        else if (!save) { Commit(); CloseEditor(); _client.Discard(); _client.Current(_ => done.TrySetResult((true, ""))); }
        else
        {
            Commit();
            var client = _client;
            string path = _path;
            DriveState.WhenAwake(new[] { path }, Dispatcher, () => client.Save(path, false, (result, message) =>
            {
                done.TrySetResult((result == PdfSaveResult.Saved, message));
                if (result != PdfSaveResult.Saved) Dispatcher.BeginInvoke(() => { if (client == _client) { _failed = (result, message); ShowFormBar(); } });
            }));
        }
        return done.Task;
    }

    /// <summary>--viewer pdf field|type|press|choose|tab|save|…: what the mouse and keys do in a form.</summary>
    private bool? FormTest(string command, string arg)
    {
        if (RedactTest(command, arg) is { } redacted) return redacted;
        switch (command)
        {
            case "field":   // by name, or name#2 for its second widget
            {
                var parts = arg.Split('#');
                var all = _form?.Info.Widgets.Where(w => w.Name == parts[0]).ToList();
                if (all == null || all.Count == 0) return false;
                var w = all[parts.Length > 1 ? int.Parse(parts[1]) - 1 : 0];
                var r = ViewRect(w);
                if (r.Top < 0 || r.Bottom > ViewH) ScrollTo(_x, _y + r.Top - ViewH / 3);
                r = ViewRect(w);
                var at = new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
                Down(at, 1, false); Up(at);   // the same path as a click
                return _field?.Index == w.Index && _field.Page == w.Page;
            }
            case "type":
                if (_editor is TextBox t) t.Text = arg.Replace("\\n", "\n");
                else if (_editor is PasswordBox p) p.Password = arg;
                else if (_editor is ComboBox { IsEditable: true } e) e.Text = arg;
                else return false;
                return true;
            case "choose":
                var chosen = arg.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
                if (_editor is ComboBox c) c.SelectedIndex = chosen[0];
                else if (_editor is ListBox list)
                {
                    if (list.SelectionMode == SelectionMode.Single) list.SelectedIndex = chosen[0];
                    else { list.SelectedItems.Clear(); foreach (int i in chosen) list.SelectedItems.Add(list.Items[i]); }
                }
                else return false;
                return true;
            case "press": if (_editor is not Button press) return false; press.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, press)); return true;
            case "commit": Commit(); CloseEditor(); return true;
            case "escape": CloseEditor(); return true;
            case "tab" when _field != null: TabOn(arg == "back"); return true;   // else the sidebar's "tab"
            case "save" or "undo" or "redo" or "discard" or "replace" or "reload": return Command(command);
            case "saveas": if (arg.Length == 0) return false; SaveTo(arg, false); return true;
            case "markup": ToggleMarkup(); return true;
            case "pages":   // "open", then one of the window's own commands
            {
                var two = arg.Split(' ', 2);
                if (two[0] == "merge")   // what "Merge PDFs…" in the right-click menu opens: "a.pdf|b.pdf"
                {
                    var merge = _pagesWindow = UI.Tools.PdfPagesWindow.ForMerge(two[1].Split('|'));
                    merge.Closed += (_, _) => _pagesWindow = null;
                    App.Present(merge);
                    return true;
                }
                return two[0] == "open" ? ShowPagesWindow() : _pagesWindow?.Test(two[0], two.Length > 1 ? two[1] : "") == true;
            }
            case "tool": if (!Enum.TryParse<PdfMarkKind>(arg, true, out var tool)) return false; PickTool(tool); return true;
            case "color": PickColour(0xFF000000 | Convert.ToUInt32(arg, 16)); return true;
            case "picture": ArmPicture(PdfMarkKind.Picture, arg); return _toPlace != null;
            case "signature": return UI.Tools.SignatureWindow.TestMake(arg);
            case "delete": DeleteSelected(); return true;
            case "comments": ShowComments(); return true;
            case "comment": return _sidebar.PickComment(int.Parse(arg));
            case "flatten": if (arg.Length == 0) return false; FlattenTo(arg); return true;
            default: return null;
        }
    }

    private object FormInfo() => new
    {
        type = _form!.FormType, fields = _form.Info.Widgets.Count, dirty = Dirty, undo = Doc?.CanUndo, redo = Doc?.CanRedo,
        conflict = _form.Conflict, elsewhere = _form.Elsewhere, restored = _form.Restored,
        editor = _field == null ? null : $"{_field.Name} page {_field.Page + 1} {_editor?.GetType().Name} at {Canvas.GetLeft(_editor):0},{Canvas.GetTop(_editor):0} {_editor?.Width:0}x{_editor?.Height:0}",
        bar = _formBar.Visibility == Visibility.Visible ? string.Join(" | ", _formBar.Children.OfType<Border>().Select(b => string.Join(" ", ((WrapPanel)b.Child).Children.Cast<FrameworkElement>().Select(x => x is TextBlock tb ? tb.Text : "[" + ((Button)x).Content + "]")))) : null,
        values = _form.Info.Widgets.Count > 60 ? null : string.Join("; ", _form.Info.Widgets.Select(w => w.Type is PdfFieldType.CheckBox or PdfFieldType.Radio ? $"{w.Name}={(w.Checked ? "x" : "-")}" : $"{w.Name}={w.Value}")),
        filled = _form.Info.Widgets.Count(w => w.Type == PdfFieldType.Text && w.Value.Length > 0 || w.Checked),
    };
}
