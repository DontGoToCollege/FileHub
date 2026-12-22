using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FileHub.Core.Pdf;
using FileHub.Platform;
using FileHub.UI.Tools;

namespace FileHub.UI.Controls;

/// <summary>
/// Redaction, size reduction and typo fixing in the viewer. The boxes to redact are only the viewer's own (nothing changes
/// in the file): applying them saves a new file. They can be picked, deleted and undone like markup.
/// </summary>
public sealed partial class PdfView
{
    private readonly List<PdfRedaction> _boxes = new();
    private readonly Stack<PdfRedaction[]> _boxUndo = new(), _boxRedo = new();
    private bool _boxesLast;   // Ctrl+Z means the boxes: they were what changed last
    private int _box = -1;
    private PdfCopyWindow? _copyWindow;

    private void ClearBoxes()
    {
        _boxes.Clear(); _boxUndo.Clear(); _boxRedo.Clear();
        _box = -1; _boxesLast = false;
    }

    private void ChangeBoxes(Action change)
    {
        _boxUndo.Push(_boxes.ToArray());
        _boxRedo.Clear();
        change();
        _boxesLast = true;
        BoxesChanged();
    }

    private void BoxesChanged()
    {
        ShowMarkBar();
        ShowFormBar();
        _surface.InvalidateVisual();
    }

    private bool BoxUndo(bool redo)
    {
        var (from, to) = redo ? (_boxRedo, _boxUndo) : (_boxUndo, _boxRedo);
        if (!_boxesLast || from.Count == 0) return false;
        to.Push(_boxes.ToArray());
        _boxes.Clear();
        _boxes.AddRange(from.Pop());
        _box = -1;
        BoxesChanged();
        return true;
    }

    /// <summary>A press on a box picks it.</summary>
    private bool PickBox(Point p)
    {
        if (_layout == null) return false;
        int hit = _boxes.FindLastIndex(b => ToView(b.Page, b.Area).Contains(p));
        if (hit < 0) return false;
        Deselect();
        _anchor = _caret = default;
        _box = hit;
        ShowMarkBar();
        return true;
    }

    private void AddBox(int page, Point from, Point to)
    {
        var area = new Rect(from, to);
        if (area.Width < 3 || area.Height < 3) return;
        ChangeBoxes(() => { _boxes.Add(new(page, area)); _box = _boxes.Count - 1; });
    }

    private void DeleteBox()
    {
        if (_box < 0 || _box >= _boxes.Count) return;
        int at = _box;
        _box = -1;
        ChangeBoxes(() => _boxes.RemoveAt(at));
    }

    private void PaintBoxes(DrawingContext dc)
    {
        if (_layout == null) return;
        var fill = new SolidColorBrush(Color.FromArgb(200, 0, 0, 0));
        for (int i = 0; i < _boxes.Count; i++)
        {
            if (_boxes[i].Page >= _layout.Count) continue;
            var r = ToView(_boxes[i].Page, _boxes[i].Area);
            dc.DrawRectangle(fill, new Pen(Brushes.Red, 1), r);
            if (i == _box) dc.DrawRectangle(null, new Pen(Brushes.White, 2) { DashStyle = DashStyles.Dash }, r);
        }
    }

    // ------------------------------------------------------------------ the copies

    private void ApplyRedaction()
    {
        if (_boxes.Count == 0) return;
        int pages = _boxes.Select(b => b.Page).Distinct().Count();
        ShowCopyWindow("Redact", $"{(_boxes.Count == 1 ? "1 area" : $"{_boxes.Count} areas")} on {(pages == 1 ? "1 page" : $"{pages} pages")} will be painted out in a new file. " +
            "Each marked page becomes a picture, so no text on it can be selected or searched. Bookmarks and form filling are left out. The file you have open isn't changed.",
            new[] { ("PdfNoComments", "Remove comments and markup", true), ("PdfNoAttachments", "Remove attached files", true), ("PdfNoDetails", "Remove document details (title, author, dates)", true) },
            "Save redacted copy…", ticks => new(_boxes.ToArray()) { RemoveComments = ticks[0], RemoveAttachments = ticks[1], RemoveDetails = ticks[2] });
    }

    private void ReduceSize()
    {
        if (_path == null || _sizes == null) return;
        ShowCopyWindow("Reduce file size", "A smaller copy is saved as a new file: old versions kept inside this one are dropped and loose data is packed. The file you have open isn't changed.",
            new[] { ("PdfShrink", "Also shrink large photos (a little less sharp)", true) },
            "Save smaller copy…", ticks => new(Array.Empty<PdfRedaction>()) { ShrinkPictures = ticks[0] });
    }

    private void ShowCopyWindow(string title, string intro, (string, string, bool)[] choices, string button, Func<bool[], PdfCleanRequest> ask)
    {
        _copyWindow?.Close();
        if (_client == null || _path == null || _sizes == null) return;
        if (!_client.Editable) { Note("This file is too big to change", 4); return; }
        Commit();
        CloseEditor();
        var client = _client;
        string path = _path;
        var w = _copyWindow = new PdfCopyWindow(title, intro, choices, button, (ticks, target) => MakeCopy(client, path, ask(ticks), target));
        w.Owner = Window.GetWindow(this);
        w.Closed += (_, _) => { if (_copyWindow == w) _copyWindow = null; KeysBack?.Invoke(); };
        App.Present(w);
    }

    private async Task<(string Text, Action? Open)?> MakeCopy(PdfClient client, string path, PdfCleanRequest request, string? target)
    {
        bool redact = request.Areas.Count > 0;
        if (client != _client) return ("Another file is shown now: go back and start again.", null);
        target ??= Ask(redact ? " (redacted)" : " (smaller)", redact ? "Save redacted copy" : "Save smaller copy", fresh: true);
        if (target == null) return null;
        const string taken = "Choose a name that isn't taken yet: a copy never goes over a file.";
        if (await Task.Run(() => File.Exists(target) || Directory.Exists(target))) return (taken, null);
        Commit();
        CloseEditor();
        var shown = new TaskCompletionSource<(byte[]? Bytes, string Password)>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Snapshot((bytes, password) => shown.TrySetResult((bytes, password)));
        if (await Task.WhenAny(shown.Task, Task.Delay(60_000)) != shown.Task || shown.Task.Result.Bytes is not { } now)
            return ("This file can't be copied now (it changed on disk, or the viewer is busy).", null);
        string password = shown.Task.Result.Password;
        var result = await Task.Run(() => PdfClient.Clean(now, password, request));
        if (result.Error.Length > 0) return (result.Error, null);
        if (result.Bytes == null) return ("This file is already about as small as FileHub can make it: nothing was written.", null);
        string? failed = await Task.Run(() =>
        {
            string temp = target + ".filehub-new";
            try
            {
                File.WriteAllBytes(temp, result.Bytes);
                File.Move(temp, target);   // never over an existing file
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                try { File.Delete(temp); } catch { }
                return e.Message;
            }
        });
        if (failed != null) return ("Couldn't write the copy: " + failed, null);
        var say = new List<string> { redact ? $"Saved {Path.GetFileName(target)}." : $"Saved {Path.GetFileName(target)}: {Size(now.Length)} → {Size(result.Bytes.Length)}." };
        say.AddRange(result.Notes);
        if (redact)
        {
            if (result.Searched.Length == 0) say.Add("\nThere was no selectable text under the boxes, so there were no words to check for. Look through the copy yourself.");
            else if (result.Left.Length > 0)
                say.Add("\nWARNING: still in the new file:\n" + string.Join("\n", result.Left.Take(15)) + (result.Left.Length > 15 ? $"\n…and {result.Left.Length - 15} more" : "") +
                        "\nIf those must go too, mark them and redact again.");
            else
            {
                say.Add($"\nSearched the new file for {string.Join(", ", result.Searched.Take(8).Select(t => $"“{t}”"))}{(result.Searched.Length > 8 ? "…" : "")}: nothing found.");
                say.Add("Words that are part of a picture can't be searched.");
                if (client == _client) { ClearBoxes(); BoxesChanged(); }
            }
        }
        string made = target;
        return (string.Join("\n", say), () => SavedAs?.Invoke(made));
    }

    private static string Size(long bytes) => bytes >= 1_000_000 ? $"{bytes / 1048576.0:0.0} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    // ------------------------------------------------------------------ a typo

    private void RetypeAt(int page, Point at)
    {
        if (_client == null) return;
        var client = _client;
        client.RunAt(page, at, (text, area, why) => Dispatcher.BeginInvoke(() =>
        {
            if (client != _client || !CanMark) return;
            if (text == null) { Note(why, 4); return; }
            Commit();
            CloseEditor();
            var box = new TextBox
            {
                Name = "PdfMarkText", Text = text, Background = Brushes.White, Foreground = Brushes.Black, CaretBrush = Brushes.Black,
                BorderThickness = new Thickness(1.5), MinHeight = 0, Padding = new Thickness(2, 0, 2, 0), MaxLength = PdfAnnots.MaxText,
            };
            box.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");
            _draft = new Draft(PdfMarkKind.Retype, page, at, 0, null, 0, 0) { Area = area, Old = text };
            Host(box, "Fix the text");
            Note("Enter to keep, Esc to drop", 4);
            if (App.TestMode) return;
            Dispatcher.BeginInvoke(() => { if (_editor == box) { box.Focus(); box.CaretIndex = text.Length; } }, System.Windows.Threading.DispatcherPriority.Input);
        }));
    }

    private bool? RedactTest(string command, string arg)
    {
        switch (command)
        {
            case "redact": ApplyRedaction(); return _copyWindow != null;
            case "reduce": ReduceSize(); return _copyWindow != null;
            case "copyto": _copyWindow?.MakeTo(arg); return _copyWindow != null;
            case "copysays":
                Log.Info($"Test PDF copy: {(_copyWindow == null ? "no window" : _copyWindow.Working ? "working" : _copyWindow.Says)}; boxes {_boxes.Count}, picked {_box}");
                return true;
            default: return null;
        }
    }
}
