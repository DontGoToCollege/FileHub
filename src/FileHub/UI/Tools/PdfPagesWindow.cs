using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileHub.Core.Pdf;
using FileHub.Core.Settings;
using FileHub.Platform;
using FileHub.Core.Keys;
using FileHub.UI.Common;

namespace FileHub.UI.Tools;

/// <summary>The PDF page manager: every page in a grid to drag into order, turn, remove, add to, extract or split. It only
/// arranges; the file is made by a helper (<see cref="PdfClient.Build"/>), then applied to the viewer's document as one
/// change that can be undone, or saved as new files.</summary>
public sealed class PdfPagesWindow : Window, IKeySurface
{
    private sealed record Source(string File, string Original, string Name, PdfClient Client, (float W, float H)[] Sizes);

    private const double BoxW = 120, BoxH = 150;

    private readonly string _temp = Path.Combine(Path.GetTempPath(), "filehub-pages-" + Path.GetRandomFileName().Replace(".", ""));
    private readonly List<Source> _sources = new();
    private readonly Dictionary<(int Source, int Page, int Turn), ImageSource> _thumbs = new();
    private readonly Stack<List<PdfPageItem>> _undo = new(), _redo = new();
    private List<PdfPageItem> _first = new(), _saved = new();   // as opened; as last saved to a new file
    private readonly Func<byte[], byte[], string, Task<string>>? _apply;   // (hash of the version used, new bytes, fingerprint) → "" or why not
    private byte[] _basedOn = Array.Empty<byte>();
    private string _password = "";
    private bool _busy = true, _closeAsked, _done;
    private string _note = "";
    private readonly List<string> _warnings = new();

    private readonly ListBox _list = new() { Name = "PdfPagesList", SelectionMode = SelectionMode.Extended, BorderThickness = default, Background = Brushes.Transparent };
    private readonly Canvas _overlay = new() { IsHitTestVisible = false };
    private readonly Border _marker = new() { Width = 3, Visibility = Visibility.Collapsed };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 4, 10, 4) };
    private readonly TextBox _split = new() { Name = "PagesSplitBox", Width = 120, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0), Text = "1" };
    private Button _left = null!, _right = null!, _delete = null!, _insert = null!, _picture = null!, _blank = null!, _extract = null!,
        _undoButton = null!, _redoButton = null!, _splitButton = null!, _applyButton = null!, _saveAs = null!;

    private Point _press;
    private int _pressed = -1, _anchor = -1, _drop = -1;
    private bool _dragging, _collapse;
    private bool _requested;

    private PdfPagesWindow(string name, Func<byte[], byte[], string, Task<string>>? apply)
    {
        _apply = apply;
        Title = "Pages - " + name;
        Width = 820; Height = 640; MinWidth = 560; MinHeight = 360; ShowInTaskbar = false;
        ScreenFit.Attach(this);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");

        Button Tool(Panel on, string id, string text, string? tip, Action click)
        {
            var b = new Button { Name = id, Content = text, ToolTip = tip, Focusable = false, Margin = new Thickness(3), Padding = new Thickness(10, 3, 10, 3) };
            AutomationProperties.SetName(b, text);
            Common.KeyDispatcher.SetTipKey(b, id switch { "PagesLeft" => "viewerrotateleft", "PagesRight" => "viewerrotate", "PagesDelete" => "viewerdelete",
                "PagesUndo" => "undo", "PagesRedo" => "viewerredo", "PagesSaveAs" => "viewersaveas", "PagesCancel" => "=Esc", _ => Common.KeyDispatcher.None });
            b.Click += (_, _) => click();
            on.Children.Add(b);
            return b;
        }
        var top = new WrapPanel { Margin = new Thickness(6, 6, 6, 2) };
        _left = Tool(top, "PagesLeft", "Rotate left", "Rotate left", () => Turn(3));
        _right = Tool(top, "PagesRight", "Rotate right", "Rotate right", () => Turn(1));
        _delete = Tool(top, "PagesDelete", "Delete", "Delete", DeletePicked);
        _insert = Tool(top, "PagesInsert", "Insert PDF…", "Add another PDF's pages after the selected page", () => Choose("PDF files|*.pdf", files => _ = Add(files, After())));
        _picture = Tool(top, "PagesPicture", "Insert picture…", "Add a picture as a page", () => Choose("Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.webp", AddPictures));
        _blank = Tool(top, "PagesBlank", "Blank page", "Add an empty page", AddBlank);
        _extract = Tool(top, "PagesExtract", "Extract…", "Save the selected pages as a new file", () => { if (Ask(" (pages)") is { } to) _ = Extract(to); });
        _undoButton = Tool(top, "PagesUndo", "Undo", "Undo", () => Step(_undo, _redo));
        _redoButton = Tool(top, "PagesRedo", "Redo", "Redo", () => Step(_redo, _undo));

        var bottom = new DockPanel { Margin = new Thickness(6, 2, 6, 6), LastChildFill = false };
        var ends = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(ends, Dock.Right);
        _applyButton = Tool(ends, "PagesApply", "Apply", "Put these pages into the open file (then Save)", () => _ = Apply());
        _applyButton.Visibility = apply == null ? Visibility.Collapsed : Visibility.Visible;
        _saveAs = Tool(ends, "PagesSaveAs", "Save as…", "Save these pages as a new file", () => { if (Ask(apply == null ? " (merged)" : " (pages changed)") is { } to) _ = SaveAs(to); });
        Tool(ends, "PagesCancel", "Close", "Close without changing the file", Close);
        var split = new StackPanel { Orientation = Orientation.Horizontal };
        split.Children.Add(new TextBlock { Text = "Split every, or ranges:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) });
        AutomationProperties.SetName(_split, "Pages per file, or page ranges");
        _split.ToolTip = "A number is a new file every that many pages; ranges such as 1-3, 4-8 are a file each";
        split.Children.Add(_split);
        _splitButton = Tool(split, "PagesSplit", "Split…", "Save the pages as several files", () => { if (Ask("") is { } to) _ = Split(to); });
        bottom.Children.Add(ends);
        bottom.Children.Add(split);

        _list.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.Name = "PagesList";
        AutomationProperties.SetName(_list, "Pages");
        _marker.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        _overlay.Children.Add(_marker);
        var middle = new Grid { ClipToBounds = true };
        middle.Children.Add(_list);
        middle.Children.Add(_overlay);

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(bottom, Dock.Bottom); DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(top); root.Children.Add(bottom); root.Children.Add(_status); root.Children.Add(middle);
        Content = root;

        _list.SelectionChanged += (_, _) => Buttons();
        _list.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => RequestThumbs()));
        _list.PreviewMouseLeftButtonDown += MouseDownOnList;
        _list.PreviewMouseMove += MouseMoveOnList;
        _list.PreviewMouseLeftButtonUp += MouseUpOnList;
        _list.LostMouseCapture += (_, _) => { if (Mouse.Captured != _list) EndDrag(); };
        SizeChanged += (_, _) => RequestThumbs();
        Closed += (_, _) =>
        {
            foreach (var s in _sources) s.Client.Dispose();
            var folder = _temp;
            Task.Delay(1000).ContinueWith(_ => { try { Directory.Delete(folder, true); } catch { } });
        };
        Buttons();
    }

    // ------------------------------------------------------------------ opening

    /// <summary>For the file in the viewer: <paramref name="bytes"/> is the version on screen.</summary>
    public static PdfPagesWindow ForViewer(string path, byte[] bytes, string password, Func<byte[], byte[], string, Task<string>> apply)
    {
        var w = new PdfPagesWindow(Path.GetFileName(path), apply) { _password = password, _basedOn = SHA256.HashData(bytes) };
        _ = w.Load(new[] { path }, bytes);
        return w;
    }

    /// <summary>Several files put together into a new one.</summary>
    public static PdfPagesWindow ForMerge(IReadOnlyList<string> files)
    {
        var w = new PdfPagesWindow("Merge PDFs", null);
        _ = w.Load(files, null);
        return w;
    }

    private async Task Load(IReadOnlyList<string> files, byte[]? first)
    {
        _busy = true; Note("Opening…");
        var pages = new List<PdfPageItem>();
        foreach (var file in files)
        {
            var added = await Read(file, pages.Count == 0 && _sources.Count == 0 ? first : null);
            if (added != null) pages.AddRange(added);
            else if (_sources.Count == 0) { _busy = false; Buttons(); return; }   // nothing to start from
        }
        _first = _saved = pages;
        _busy = false;
        Show(pages, Array.Empty<int>());
        Note("");
    }

    /// <summary>Copies a file aside (so it can't change under us), opens it for its pictures and gives its pages; null when
    /// it can't be used (the status line says why).</summary>
    private async Task<List<PdfPageItem>?> Read(string original, byte[]? bytes)
    {
        int index = _sources.Count;
        string name = Path.GetFileName(original), file = Path.Combine(_temp, index + ".pdf");
        bool isFirst = index == 0;
        try
        {
            await DriveWake(original);
            await Task.Run(() =>
            {
                Directory.CreateDirectory(_temp);
                File.WriteAllBytes(file, bytes ?? File.ReadAllBytes(original));
            });
        }
        catch (Exception e) { Warn($"{name} can't be read: {e.Message}"); return null; }

        var client = new PdfClient(file, isFirst && _password.Length > 0 ? _password : null);
        var opened = new TaskCompletionSource<(float, float)[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var form = new TaskCompletionSource<PdfFormState?>(TaskCreationOptions.RunContinuationsAsynchronously);
        string why = "";
        client.Opened = sizes => opened.TrySetResult(sizes);
        client.Failed = (problem, _) =>
        {
            why = problem == PdfProblem.Password ? "it needs a password" : "it's damaged, or not a PDF";
            opened.TrySetResult(null); form.TrySetResult(null);
        };
        client.FormChanged = state => form.TrySetResult(state);
        client.Rendered = (job, bitmap) => Dispatcher.BeginInvoke(() => Arrived(index, job, bitmap));
        client.Start();
        var sizes = await opened.Task;
        var state = sizes != null && client.Editable ? await Task.WhenAny(form.Task, Task.Delay(60_000)) == form.Task ? await form.Task : null : null;
        if (sizes == null || state == null)
        {
            client.Dispose();
            Warn($"{name} can't be used: {(why.Length > 0 ? why : "it's too big to change")}.");
            return null;
        }
        if (state.FormType == PdfForms.XfaDynamic)
        {
            client.Dispose();
            Warn($"{name} is an Adobe XFA form: its pages can't be changed.");
            return null;
        }
        _sources.Add(new(file, original, name, client, sizes));
        if (isFirst && state.Signatures > 0) Warn("This file is signed: changing its pages breaks the signature. Save the result as a new file.");
        if (!isFirst && state.FormType != 0) Warn($"{name} has a form: its fields become plain text in the result (only the first file's stay fillable).");
        if (PdfDocs.IsDirty(original) && (_apply == null || !isFirst)) Warn($"{name} has unsaved changes: its saved version is used.");
        return Enumerable.Range(0, sizes.Length).Select(p => new PdfPageItem(index, p)).ToList();
    }

    private Task DriveWake(string path)
    {
        var awake = new TaskCompletionSource();
        DriveState.WhenAwake(new[] { path }, Dispatcher, () => awake.TrySetResult());
        return awake.Task;
    }

    // ------------------------------------------------------------------ the arrangement

    private List<PdfPageItem> Pages => _list.Items.Cast<ListBoxItem>().Select(i => (PdfPageItem)i.Tag).ToList();
    private List<int> Picked => Enumerable.Range(0, _list.Items.Count).Where(i => ((ListBoxItem)_list.Items[i]!).IsSelected).ToList();
    private bool Changed => !Pages.SequenceEqual(_first);
    private int After() => Picked is { Count: > 0 } p ? p[^1] + 1 : _list.Items.Count;

    private void Change(List<PdfPageItem> pages, IReadOnlyList<int> picked)
    {
        if (_busy || pages.Count == 0 || pages.SequenceEqual(Pages)) return;
        _undo.Push(Pages);
        _redo.Clear();
        _closeAsked = false;
        Show(pages, picked);
        Note("");
    }

    private void Step(Stack<List<PdfPageItem>> from, Stack<List<PdfPageItem>> to)
    {
        if (_busy || from.Count == 0) return;
        to.Push(Pages);
        _closeAsked = false;
        Show(from.Pop(), Array.Empty<int>());
        Note("");
    }

    private void Turn(int quarters)
    {
        var picked = Picked;
        if (picked.Count == 0) return;
        var pages = Pages;
        foreach (int i in picked) pages[i] = pages[i] with { Turn = (pages[i].Turn + quarters) & 3 };
        Change(pages, picked);
    }

    private void DeletePicked()
    {
        var picked = Picked;
        if (picked.Count == 0) return;
        if (picked.Count == _list.Items.Count) { Note("A PDF needs at least one page."); return; }
        var pages = Pages.Where((_, i) => !picked.Contains(i)).ToList();
        Change(pages, new[] { Math.Min(picked[0], pages.Count - 1) });
    }

    private void MoveTo(int at)
    {
        var picked = Picked;
        if (picked.Count == 0 || at < 0) return;
        int start = at - picked.Count(i => i < at);
        Change(PdfPages.Move(Pages, picked, at), Enumerable.Range(start, picked.Count).ToArray());
    }

    private void Insert(IReadOnlyList<PdfPageItem> added, int at)
    {
        var pages = Pages;
        at = Math.Clamp(at, 0, pages.Count);
        pages.InsertRange(at, added);
        Change(pages, Enumerable.Range(at, added.Count).ToArray());
    }

    private async Task Add(IReadOnlyList<string> files, int at)
    {
        if (_busy) return;
        _busy = true; Note("Opening…");
        var added = new List<PdfPageItem>();
        foreach (var file in files)
            if (await Read(file, null) is { } pages) added.AddRange(pages);
        _busy = false;
        if (added.Count > 0) Insert(added, at); else Note("");
        Buttons();
    }

    /// <summary>The size of the page something new goes after (as it will be shown).</summary>
    private (float W, float H) SizeAt(int at)
    {
        var pages = Pages;
        if (pages.Count == 0) return (612, 792);
        var item = pages[Math.Clamp(at - 1, 0, pages.Count - 1)];
        return SizeOf(item);
    }

    private (float W, float H) SizeOf(PdfPageItem item)
    {
        var (w, h) = item.Source < 0 ? (item.W, item.H) : _sources[item.Source].Sizes[item.Page];
        return item.Turn % 2 != 0 ? (h, w) : (w, h);
    }

    private void AddBlank()
    {
        if (_busy) return;
        int at = After();
        var (w, h) = SizeAt(at);
        Insert(new[] { new PdfPageItem(-1, 0, 0, w, h) }, at);
    }

    private void AddPictures(string[] files)
    {
        if (_busy) return;
        int at = After();
        var (w, h) = SizeAt(at);
        var added = new List<PdfPageItem>();
        foreach (var file in files)
        {
            try
            {
                var p = PdfPicture.Load(file);
                added.Add(new PdfPageItem(-1, 0, 0, w, h, new PdfPagePicture(p.Data, p.RawWidth, p.RawHeight, p.Width, p.Height)));
            }
            catch (Exception e) { Note($"{Path.GetFileName(file)} can't be added: {e.Message}"); return; }
        }
        Insert(added, at);
    }

    // ------------------------------------------------------------------ showing

    private void Show(IReadOnlyList<PdfPageItem> pages, IReadOnlyList<int> picked)
    {
        var chosen = picked.ToHashSet();
        _list.Items.Clear();
        for (int i = 0; i < pages.Count; i++)
        {
            var item = pages[i];
            var (w, h) = SizeOf(item);
            double fit = Math.Min(BoxW / w, BoxH / h);
            var image = new Image { Stretch = Stretch.Fill, Source = Picture(item) };
            var sheet = new Border { Width = w * fit, Height = h * fit, Background = Brushes.White, BorderThickness = new Thickness(1), Child = image };
            sheet.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            string label = (i + 1) + (item.Source > 0 ? " · " + _sources[item.Source].Name : item.Source < 0 ? item.Picture == null ? " · blank" : " · picture" : "");
            var holder = new Grid { Width = BoxW, Height = BoxH };
            holder.Children.Add(sheet);
            var cell = new StackPanel
            {
                Children = { holder, new TextBlock { Text = label, MaxWidth = BoxW, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center } },
            };
            var entry = new ListBoxItem { Content = cell, Tag = item, Padding = new Thickness(6), Margin = new Thickness(2), IsSelected = chosen.Contains(i), ToolTip = item.Source > 0 ? _sources[item.Source].Name : null };
            AutomationProperties.SetName(entry, "Page " + label);
            _list.Items.Add(entry);
        }
        if (picked.Count > 0)
        {
            var at = (ListBoxItem)_list.Items[picked[0]]!;
            _anchor = picked[0];
            Dispatcher.BeginInvoke(() => { at.BringIntoView(); if (IsActive) at.Focus(); }, DispatcherPriority.Loaded);
        }
        Buttons();
        RequestThumbs();
    }

    private ImageSource? Picture(PdfPageItem item)
    {
        if (item.Source >= 0) return _thumbs.GetValueOrDefault((item.Source, item.Page, item.Turn));
        if (item.Picture is not { } p) return null;
        BitmapSource source;
        if (p.RawWidth > 0) source = BitmapSource.Create(p.RawWidth, p.RawHeight, 96, 96, PixelFormats.Bgra32, null, p.Data, p.RawWidth * 4);
        else
        {
            var jpeg = new BitmapImage();
            jpeg.BeginInit();
            jpeg.StreamSource = new MemoryStream(p.Data);
            jpeg.DecodePixelWidth = 240;
            jpeg.CacheOption = BitmapCacheOption.OnLoad;
            jpeg.EndInit();
            source = jpeg;
        }
        // the sheet already has the turned page's shape; the picture sits on it as it will on the page
        var (w, h) = (item.W, item.H);
        var draw = new DrawingGroup();
        using (var dc = draw.Open())
        {
            double fit = Math.Min(w / p.Width, h / p.Height);
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
            dc.DrawImage(source, new Rect((w - p.Width * fit) / 2, (h - p.Height * fit) / 2, p.Width * fit, p.Height * fit));
        }
        var shot = new DrawingVisual();
        using (var dc = shot.RenderOpen())
        {
            double scale = Math.Min(BoxW / w, BoxH / h) * 1.5;
            dc.PushTransform(new ScaleTransform(scale, scale));
            dc.DrawDrawing(draw);
        }
        double s = Math.Min(BoxW / w, BoxH / h) * 1.5;
        var flat = new RenderTargetBitmap(Math.Max(1, (int)(w * s)), Math.Max(1, (int)(h * s)), 96, 96, PixelFormats.Pbgra32);
        flat.Render(shot);
        return item.Turn % 4 == 0 ? flat : new TransformedBitmap(flat, new RotateTransform(item.Turn % 4 * 90));
    }

    private PdfJob Job(PdfPageItem item)
    {
        var (w, h) = SizeOf(item);
        double s = Math.Min(BoxW / w, BoxH / h) * VisualTreeHelper.GetDpi(this).DpiScaleX;
        int pw = Math.Max(1, (int)(w * s)), ph = Math.Max(1, (int)(h * s));
        return new PdfJob(item.Page, pw, ph, 0, 0, pw, ph, item.Turn, true);
    }

    /// <summary>Asks for the pictures of the pages in view (and just outside) that don't have one yet.</summary>
    private void RequestThumbs()
    {
        if (_requested) return;
        _requested = true;
        Dispatcher.BeginInvoke(() =>
        {
            _requested = false;
            var wanted = _sources.Select(_ => new List<PdfJob>()).ToList();
            double height = _list.ActualHeight;
            foreach (ListBoxItem entry in _list.Items)
            {
                var item = (PdfPageItem)entry.Tag;
                if (item.Source < 0 || _thumbs.ContainsKey((item.Source, item.Page, item.Turn)) || !entry.IsArrangeValid) continue;
                double y = entry.TransformToAncestor(_list).Transform(default).Y;
                if (y > -height && y < height * 2) wanted[item.Source].Add(Job(item));
            }
            for (int i = 0; i < _sources.Count; i++) _sources[i].Client.WantThumbs(wanted[i]);
        }, DispatcherPriority.Background);
    }

    private void Arrived(int source, PdfJob job, BitmapSource? bitmap)
    {
        if (bitmap == null) return;
        _thumbs[(source, job.Page, job.Rotate)] = bitmap;
        foreach (ListBoxItem entry in _list.Items)
            if (entry.Tag is PdfPageItem i && i.Source == source && i.Page == job.Page && i.Turn == job.Rotate
                && entry.Content is StackPanel { Children: [Grid { Children: [Border { Child: Image image }] }, ..] })
                image.Source = bitmap;
    }

    private void Buttons()
    {
        int count = _list.Items.Count, picked = _list.SelectedItems.Count;
        bool ready = !_busy && count > 0;
        _left.IsEnabled = _right.IsEnabled = _extract.IsEnabled = ready && picked > 0;
        _delete.IsEnabled = ready && picked > 0 && picked < count;
        _insert.IsEnabled = _picture.IsEnabled = _blank.IsEnabled = _saveAs.IsEnabled = ready;
        _undoButton.IsEnabled = ready && _undo.Count > 0;
        _redoButton.IsEnabled = ready && _redo.Count > 0;
        _splitButton.IsEnabled = ready && count > 1;
        _applyButton.IsEnabled = ready && Changed;   // hidden when merging
    }

    private void Warn(string text) { _warnings.Add(text); Note(""); }

    private void Note(string text)
    {
        _note = text;
        _status.Text = string.Join("  ", _warnings.Append(text).Where(t => t.Length > 0));
        Buttons();
    }

    // ------------------------------------------------------------------ results

    private async Task<(byte[]? Bytes, string Expected, string Error)> Make(IReadOnlyList<PdfPageItem> pages)
    {
        var sources = _sources.Select(s => s.File).ToList();
        string password = _password;
        return await Task.Run(() => PdfClient.Build(sources, pages, password));
    }

    private async Task<bool> Write(IReadOnlyList<PdfPageItem> pages, string target)
    {
        string full = Path.GetFullPath(target);
        if (_sources.Any(s => string.Equals(Path.GetFullPath(s.Original), full, StringComparison.OrdinalIgnoreCase)))
        { Note("Choose a new name: that's one of the files these pages come from."); return false; }
        var (bytes, expected, error) = await Make(pages);
        if (bytes == null) { Note(error); return false; }
        await DriveWake(target);
        string password = _password;
        var (result, message) = await Task.Run(() => PdfSave.Write(target, bytes, null,
            temp =>
            {
                try { return PdfClient.Check(temp, password, expected) == expected ? null : "The written copy didn't read back the same"; }
                catch (Exception e) { return "The written copy couldn't be checked: " + e.Message; }
            },
            now => PdfDrafts.Backup(target, now, true)));
        if (result != PdfSaveResult.Saved) Note("Not saved: " + message);
        return result == PdfSaveResult.Saved;
    }

    private async Task Run(Func<Task> work)
    {
        if (_busy) return;
        _busy = true; Note("Working…");
        try { await work(); }
        catch (Exception e) { Log.Warn("PDF pages: " + e); Note("That didn't work: " + e.Message); }
        finally { _busy = false; Buttons(); }
    }

    private Task SaveAs(string target) => Run(async () =>
    {
        if (!await Write(Pages, target)) return;
        _saved = Pages;   // saved somewhere: closing loses nothing
        Note("Saved as " + target);
    });

    private Task Extract(string target) => Run(async () =>
    {
        var picked = Picked;
        var pages = Pages;
        if (await Write(picked.Select(i => pages[i]).ToList(), target)) Note($"{picked.Count} page(s) saved as {target}");
    });

    private Task Split(string target) => Run(async () =>
    {
        var pages = Pages;
        if (PdfPages.Split(_split.Text, pages.Count) is not { } parts) { Note("Type how many pages go in each file (fewer than all), or ranges such as 1-3, 4-8."); return; }
        string stem = Path.Combine(Path.GetDirectoryName(target)!, Path.GetFileNameWithoutExtension(target));
        var names = parts.Select((_, i) => $"{stem} {i + 1}.pdf").ToList();
        if (names.FirstOrDefault(File.Exists) is { } there) { Note($"{Path.GetFileName(there)} is already there: choose another name."); return; }
        for (int i = 0; i < parts.Count; i++)
        {
            Note($"Saving file {i + 1} of {parts.Count}…");
            if (!await Write(parts[i].Select(p => pages[p]).ToList(), names[i])) return;
        }
        Note($"Saved {parts.Count} files: {Path.GetFileName(names[0])} … {Path.GetFileName(names[^1])}");
    });

    private Task Apply() => Run(async () =>
    {
        if (_apply == null || !Changed) return;
        var (bytes, expected, error) = await Make(Pages);
        if (bytes == null) { Note(error); return; }
        var refused = await _apply(_basedOn, bytes, expected);
        if (refused.Length > 0) { Note(refused); return; }
        _done = true;
        Close();
    });

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_done || _closeAsked || !Changed || Pages.SequenceEqual(_saved)) return;
        _closeAsked = e.Cancel = true;
        Note("Close again to drop this arrangement, or " + (_apply != null ? "Apply" : "Save as") + " to keep it.");
    }

    // ------------------------------------------------------------------ dialogs, keys, mouse

    private string? Ask(string suffix)
    {
        if (App.TestMode || _sources.Count == 0) return null;
        var from = _sources[0].Original;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "PDF files|*.pdf", DefaultExt = ".pdf", AddExtension = true,
            FileName = Path.GetFileNameWithoutExtension(from) + suffix + ".pdf", InitialDirectory = Path.GetDirectoryName(from),
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private void Choose(string filter, Action<string[]> then)
    {
        if (App.TestMode || _busy) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = filter, Multiselect = true };
        if (dialog.ShowDialog(this) == true) then(dialog.FileNames);
    }

    static PdfPagesWindow() => KeyDispatcher.Install();

    public IReadOnlyList<string> KeyStack() => Keyboard.FocusedElement is TextBox ? new[] { "pdfpages", "text" } : new[] { "pdfpages" };

    public Area? KeyArea() => Area.Pages;

    public KeyResult RunKey(KeyAction action, string gesture, bool repeat)
    {
        if (action.Id == "pagesclose") { if (_dragging) EndDrag(); else Close(); return KeyResult.Used; }   // from a box too
        if (Keyboard.FocusedElement is TextBox) return KeyResult.NotHere;
        switch (action.Id)
        {
            case "pagesdelete": DeletePicked(); break;
            case "pagesundo": Step(_undo, _redo); break;
            case "pagesredo": Step(_redo, _undo); break;
            case "pagesselectall": _list.SelectAll(); break;
            case "pagesrotate": Turn(1); break;
            case "pagesrotateleft": Turn(3); break;
            case "pagessaveas": if (!_saveAs.IsEnabled) return KeyResult.NotHere; _saveAs.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); break;
            default: return KeyResult.NotHere;
        }
        return KeyResult.Used;
    }

    private int IndexAt(object source)
    {
        for (var d = source as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is ListBoxItem item) return _list.Items.IndexOf(item);
        return -1;
    }

    private void Pick(int index, bool toggle, bool range)
    {
        var entry = (ListBoxItem)_list.Items[index]!;
        if (range && _anchor >= 0 && _anchor < _list.Items.Count)
        {
            if (!toggle) _list.UnselectAll();
            for (int i = Math.Min(_anchor, index); i <= Math.Max(_anchor, index); i++) ((ListBoxItem)_list.Items[i]!).IsSelected = true;
        }
        else
        {
            if (toggle) entry.IsSelected = !entry.IsSelected;
            else { _list.UnselectAll(); entry.IsSelected = true; }
            _anchor = index;
        }
    }

    // selection is done here, not by the list: pressing on one of several selected pages must keep them all to be dragged
    private void MouseDownOnList(object sender, MouseButtonEventArgs e)
    {
        int index = IndexAt(e.OriginalSource);
        if (index < 0)   // the scroll bar, or between pages
        {
            if (Keyboard.FocusedElement is TextBox) _list.Focus();   // the keys mean the pages again
            return;
        }
        e.Handled = true;
        var entry = (ListBoxItem)_list.Items[index]!;
        entry.Focus();
        bool toggle = Keyboard.Modifiers.HasFlag(ModifierKeys.Control), range = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        _collapse = !toggle && !range && entry.IsSelected;
        if (!_collapse) Pick(index, toggle, range);
        if (!entry.IsSelected) return;
        _press = e.GetPosition(_list);
        _pressed = index;
        _list.CaptureMouse();
    }

    private void MouseMoveOnList(object sender, MouseEventArgs e)
    {
        if (_pressed < 0 || e.LeftButton != MouseButtonState.Pressed) return;
        e.Handled = true;
        var p = e.GetPosition(_list);
        if (!_dragging && Math.Abs(p.X - _press.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(p.Y - _press.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        if (_busy) return;
        _dragging = true;
        if (Scroller(_list) is { } scroll)
        {
            if (p.Y < 30) scroll.ScrollToVerticalOffset(scroll.VerticalOffset - 20);
            else if (p.Y > _list.ActualHeight - 30) scroll.ScrollToVerticalOffset(scroll.VerticalOffset + 20);
        }
        if (p.X < 0 || p.X > _list.ActualWidth || p.Y < -40 || p.Y > _list.ActualHeight + 40)   // let go out there: nothing moves
        {
            _drop = -1;
            _marker.Visibility = Visibility.Collapsed;
            return;
        }
        _drop = DropAt(p);
        ShowMarker(_drop);
    }

    private void MouseUpOnList(object sender, MouseButtonEventArgs e)
    {
        if (_pressed < 0) return;
        e.Handled = true;
        int pressed = _pressed, drop = _drop;
        bool dragged = _dragging, collapse = _collapse;
        EndDrag();
        if (dragged) MoveTo(drop);
        else if (collapse && pressed < _list.Items.Count) Pick(pressed, false, false);
    }

    private void EndDrag()
    {
        if (_pressed < 0) return;
        _pressed = _drop = -1;
        _dragging = _collapse = false;
        _marker.Visibility = Visibility.Collapsed;
        if (Mouse.Captured == _list) _list.ReleaseMouseCapture();
    }

    private Rect Bounds(int i)
    {
        var entry = (ListBoxItem)_list.Items[i]!;
        return new Rect(entry.TransformToAncestor(_list).Transform(default), entry.RenderSize);
    }

    /// <summary>Before which page a drop at <paramref name="p"/> goes (Count: after the last).</summary>
    private int DropAt(Point p)
    {
        for (int i = 0; i < _list.Items.Count; i++)
        {
            var b = Bounds(i);
            if (p.Y < b.Top || p.Y < b.Bottom && p.X < b.X + b.Width / 2) return i;
        }
        return _list.Items.Count;
    }

    private void ShowMarker(int at)
    {
        if (_list.Items.Count == 0) return;
        var b = Bounds(Math.Min(at, _list.Items.Count - 1));
        Canvas.SetLeft(_marker, Math.Max(0, (at < _list.Items.Count ? b.Left : b.Right) - 2));
        Canvas.SetTop(_marker, b.Top);
        _marker.Height = b.Height;
        _marker.Visibility = Visibility.Visible;
    }

    private static ScrollViewer? Scroller(DependencyObject d)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var child = VisualTreeHelper.GetChild(d, i);
            if ((child as ScrollViewer ?? Scroller(child)) is { } found) return found;
        }
        return null;
    }

    // ------------------------------------------------------------------ tests

    /// <summary>--viewer pdf pages "&lt;command&gt; [argument]": pages are numbered from 1.</summary>
    public bool Test(string command, string arg)
    {
        if (_busy) return false;
        switch (command)
        {
            case "select":
                _list.UnselectAll();
                foreach (var n in arg.Split(',', StringSplitOptions.RemoveEmptyEntries)) ((ListBoxItem)_list.Items[int.Parse(n) - 1]!).IsSelected = true;
                break;
            case "drop": MoveTo(int.Parse(arg)); break;   // before the page at this place (0 … count), as a drag does
            case "dropat":   // where the mouse would drop it: "x,y" in the list
                var xy = arg.Split(',');
                int at = DropAt(new Point(double.Parse(xy[0]), double.Parse(xy[1])));
                ShowMarker(at); Note("drop " + at);
                break;
            case "blank": AddBlank(); break;
            case "insert": _ = Add(new[] { arg }, After()); break;
            case "picture": AddPictures(new[] { arg }); break;
            case "apply": _ = Apply(); break;
            case "saveas": _ = SaveAs(arg); break;
            case "extract": _ = Extract(arg); break;
            case "split": var two = arg.Split('|'); _split.Text = two[0]; _ = Split(two[1]); break;
            case "close": Close(); break;
            default: return false;
        }
        return true;
    }

    public object Info() => new
    {
        pages = string.Join(" ", Pages.Select(p => (p.Source < 0 ? p.Picture == null ? "blank" : "picture" : p.Source == 0 ? (p.Page + 1).ToString() : $"f{p.Source}:{p.Page + 1}") + (p.Turn == 0 ? "" : "r" + p.Turn * 90))),
        selected = string.Join(",", Picked.Select(i => i + 1)),
        enabled = string.Join(" ", new[] { _left, _delete, _extract, _undoButton, _redoButton, _splitButton, _applyButton, _saveAs }.Where(b => b.IsEnabled).Select(b => b.Name)),
        status = _status.Text, busy = _busy, thumbs = _thumbs.Count,
    };
}
