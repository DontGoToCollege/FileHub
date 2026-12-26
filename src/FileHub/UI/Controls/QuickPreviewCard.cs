using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Core.Indexing;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.Platform;
using FileHub.UI.Common;

namespace FileHub.UI.Controls;

/// <summary>One file in the quick preview: its name, then the media pane (pictures, video, sound, PDFs, and the details of
/// everything else), or over it the start of a text file or an archive's list of contents.</summary>
public sealed class QuickPreviewCard : Grid
{
    /// <summary>What a file is shown as. MaybeText: an unknown type, its details unless it turns out to be text.</summary>
    public enum Shows { Details, Media, Text, MaybeText, Archive }

    public const int MaxText = 64 << 10;   // of a text file; the note says when there's more
    private const int SlowMs = 150;         // a text that takes longer shows the details meanwhile

    private static readonly HashSet<string> TextTypes = new(new IndexSettings().ContentExtensions.Concat(FileTypes.Groups["code"])
        .Except(new[] { "docx", "xlsx", "pptx", "pdf", "rtf", "zip", "cbz", "7z", "rar" }), StringComparer.OrdinalIgnoreCase);

    private sealed record Row(string Name, string Size, string Modified);
    private sealed record Content(string? Text = null, List<Row>? Rows = null, string? Note = null, bool Gone = false, bool Locked = false);

    public MediaPane Media { get; } = new();
    public FileItem? Item { get; private set; }
    private readonly TextBlock _name = new() { Name = "QuickPreviewName", FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _about = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _note = new() { Name = "QuickPreviewNote", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Button _view = new() { Name = "QuickPreviewView", Content = "View", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(16, 4, 16, 4), Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBox _text = new()
    {
        Name = "QuickPreviewText", IsReadOnly = true, IsUndoEnabled = false, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, BorderThickness = default,
        Padding = new Thickness(12, 4, 12, 4), VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed,
    };
    private readonly ListView _list = new() { Name = "QuickPreviewList", BorderThickness = default, Visibility = Visibility.Collapsed };
    private Shows _shows;
    private int _version;
    private bool _gone, _locked;
    private long _contentMs = -1;

    public QuickPreviewCard(bool second)
    {
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        _about.SetResourceReference(StyleProperty, "Caption");
        _note.SetResourceReference(StyleProperty, "Secondary");
        Children.Add(new StackPanel { Margin = new Thickness(16, 10, 48, 10), Children = { _name, _about, _note, _view } });
        _text.SetResourceReference(Control.BackgroundProperty, "CardBackgroundBrush");
        AutomationProperties.SetName(_text, "Start of the file");
        AutomationProperties.SetName(_list, "Contents of the archive");
        var columns = new GridView();
        void Column(string header, string of, double width) => columns.Columns.Add(new GridViewColumn { Header = header, DisplayMemberBinding = new Binding(of), Width = width });
        Column("Name", nameof(Row.Name), 300); Column("Size", nameof(Row.Size), 90); Column("Date modified", nameof(Row.Modified), 150);
        _list.View = columns;
        _list.SizeChanged += (_, e) => columns.Columns[0].Width = Math.Max(120, e.NewSize.Width - 280);
        foreach (var part in new FrameworkElement[] { Media, _text, _list }) { SetRow(part, 1); part.Margin = new Thickness(0, 0, 0, 8); Children.Add(part); }
        _view.Click += (_, _) => Wake();
        Media.AsPreview(quiet: second);
        Media.CantShow += () => { if (Item != null) { Media.ShowDetails(Item); Say("This file can't be shown. It may be damaged or unfinished."); } };
    }

    public static Shows ShownAs(FileItem i)
    {
        if (i.IsDirectory || i.IsVirtual || i.IsDevice || i.InArchive) return Shows.Details;
        if (MediaPane.IsMedia(i) || MediaPane.IsPdf(i)) return Shows.Media;
        if (ZipFolder.CanBrowse(i.FullPath)) return Shows.Archive;
        return ContentIndexer.WhatToRead(TextTypes, i.Extension, i.Size, i.Attributes, MaxText) switch
        { ContentIndexer.Reading.Listed => Shows.Text, ContentIndexer.Reading.Sniffed => Shows.MaybeText, _ => Shows.Details };
    }

    /// <summary>Shows a file: its name and what's stored about it at once, the rest as it's read. The same one again, unchanged, does nothing.</summary>
    public void Show(FileItem item)
    {
        if (!_gone && Item is { } was && was.FullPath == item.FullPath && was.ModifiedUtc == item.ModifiedUtc) { Item = item; return; }
        _version++;
        Item = item; _gone = false; _contentMs = -1;
        _name.Text = item.Name; _name.ToolTip = item.FullPath;
        _about.Text = string.Join(" · ", new[] { item.TypeName, item.IsDrive ? "" : item.SizeText, item.ModifiedText }.Where(s => s.Length > 0));
        Say(null);
        _view.Visibility = Visibility.Collapsed;
        _locked = false;
        _shows = ShownAs(item);
        Media.Show(item);   // also behind a text: its details, should it turn out not to be readable
        if (_shows is Shows.Details or Shows.Media) { ShowPart(Media); CheckGone(0); return; }
        if (DriveState.IsAsleep(item.FullPath))   // looking never wakes a drive
        {
            ShowPart(Media);
            _view.Content = "View"; _view.IsEnabled = true;
            _view.Visibility = Visibility.Visible;
            return;
        }
        Load();
    }

    /// <summary>The View button on a sleeping drive: a real action, so it wakes, then the file is read.</summary>
    private void Wake()
    {
        if (Item is not { } item) return;
        int v = _version;
        if (_locked)
        {
            try
            {
                FileJob.Run("Opening " + item.Name, new[] { item.FullPath }, job => ZipPassword.With(item.FullPath,
                    wrong => job.Ask(() => Tools.ZipPasswordWindow.Ask(Window.GetWindow(this) is { } w ? new System.Windows.Interop.WindowInteropHelper(w).Handle : IntPtr.Zero, item.FullPath, wrong)), password => ZipFolder.Entries(item.FullPath, password)));
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { if (v == _version) Say(WhyNot(e, archive: true)); return; }
            if (v == _version) { _view.Visibility = Visibility.Collapsed; Load(); }
            return;
        }
        _view.Content = "Waking the drive…"; _view.IsEnabled = false;
        DriveState.WhenAwake(new[] { item.FullPath }, Dispatcher, () => { if (v != _version) return; _view.Visibility = Visibility.Collapsed; Load(); });
    }

    private async void Load()
    {
        int v = _version;
        var (item, shows, clock) = (Item!, _shows, Stopwatch.StartNew());
        _text.Clear();
        ShowPart(shows == Shows.Text ? _text : Media);   // a text's place is kept, so stepping through them doesn't flash
        var read = Task.Run(() => Read(item.FullPath, shows));
        if (shows == Shows.Text && await Task.WhenAny(read, Task.Delay(SlowMs)) != read && v == _version) ShowPart(Media);
        var got = await read;
        await Dispatcher.Yield(DispatcherPriority.Input);   // the card is drawn first: a long text takes a moment to lay out
        if (v != _version) return;
        if (got.Gone) { Gone(); return; }
        Say(got.Note);
        if (got.Locked) { _view.Content = "Enter password…"; _view.IsEnabled = true; _view.Visibility = Visibility.Visible; }   // only a press asks: stepping through files never does
        _locked = got.Locked;
        if (got.Text is { } text)
        {
            _text.Text = text;
            _text.ScrollToHome();
            ShowPart(_text);
            if (item.Size > MaxText) Say($"The first {SizeRange.Format(MaxText)} of {item.SizeText}");
        }
        else if (got.Rows != null) { _list.ItemsSource = got.Rows; ShowPart(_list); }
        else ShowPart(Media);
        _ = Dispatcher.BeginInvoke(() => { if (v == _version) _contentMs = clock.ElapsedMilliseconds; }, DispatcherPriority.Loaded);   // once it's drawn
    }

    private static Content Read(string path, Shows shows)
    {
        try
        {
            if (!Path.Exists(path)) return new(Gone: true);
            if (shows == Shows.Archive)
            {
                var all = ZipFolder.Entries(path).ToList();   // a copy: a .7z's listing is shared
                all.Sort((a, b) => SearchEngine.CompareNames(a.Name, b.Name));
                int files = all.Count(e => !e.IsFolder);
                return new(Rows: all.Select(e => new Row(e.Name.Replace('/', '\\'), e.IsFolder ? "" : SizeRange.Format(e.Size), e.Modified == default ? "" : e.Modified.ToLocalTime().ToString("g"))).ToList(),
                    Note: $"{files:N0} file{(files == 1 ? "" : "s")}, {SizeRange.Format(all.Where(e => !e.IsFolder).Sum(e => e.Size))} unpacked");
            }
            string text = ContentIndexer.ReadText(path, MaxText, sniff: shows == Shows.MaybeText);
            return text.Length > 0 ? new(Text: text) : new(Note: new FileInfo(path).Length == 0 ? "This file is empty." : null);
        }
        catch (Exception e)
        {
            Log.Info($"Quick preview can't read {path}: {e.Message}");
            return new(Note: WhyNot(e, shows == Shows.Archive), Locked: e is ZipPasswordException);
        }
    }

    /// <summary>Why a file can't be read, in a plain sentence.</summary>
    public static string WhyNot(Exception e, bool archive) => e switch
    {
        ZipPasswordException => "This archive hides its file names behind a password.",
        UnauthorizedAccessException => "Windows doesn't let you read this file.",
        IOException { HResult: unchecked((int)0x80070020) or unchecked((int)0x80070021) } => "Another program is using this file.",
        _ => archive ? "This archive can't be read. It may be damaged, unfinished or locked with a password." : "This file can't be read.",
    };

    /// <summary>After a moment (a refresh or a rename clears the selection for one): if the file is no longer there, its
    /// details stay, with a line saying so. Never asked of a sleeping drive.</summary>
    public async void CheckGone(int afterMs)
    {
        if (Item is not { IsVirtual: false, IsDevice: false, InArchive: false } item || _gone) return;
        int v = _version;
        if (afterMs > 0) await Task.Delay(afterMs);
        if (v != _version || DriveState.IsAsleep(item.FullPath)) return;
        if (!await Task.Run(() => Path.Exists(item.FullPath)) && v == _version) Gone();
    }

    private void Gone()
    {
        _version++;
        _gone = true;
        ShowPart(Media);
        Media.ShowDetails(Item!);
        Say("This file is no longer here.");
    }

    private void Say(string? note)
    {
        _note.Text = note ?? "";
        _note.Visibility = note == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowPart(FrameworkElement part)
    {
        foreach (var p in new FrameworkElement[] { Media, _text, _list }) p.Visibility = p == part ? Visibility.Visible : Visibility.Collapsed;
        if (part != _list) _list.ItemsSource = null;
    }

    /// <summary>Nothing is shown any more: the file is let go of, and its video, sound or PDF helper ends.</summary>
    public void Clear()
    {
        _version++;
        Item = null; _gone = false;
        _text.Clear();
        ShowPart(Media);
        Media.DropMedia();
    }

    /// <summary>For --viewer-state.</summary>
    public Dictionary<string, object?> Info()
    {
        var info = new Dictionary<string, object?>
        {
            ["file"] = Item?.FullPath, ["as"] = _shows.ToString(), ["part"] = _text.IsVisible ? "text" : _list.IsVisible ? "list" : "media", ["about"] = _about.Text, ["note"] = _note.Text,
            ["viewButton"] = _view.IsVisible, ["textLength"] = _text.Text.Length, ["textStart"] = _text.Text[..Math.Min(40, _text.Text.Length)], ["rows"] = (_list.ItemsSource as List<Row>)?.Count, ["contentMs"] = _contentMs,
            ["details"] = (Media.Props.ItemsSource as IEnumerable<KeyValuePair<string, string>>)?.Select(p => p.Key + ": " + p.Value).ToList(),
        };
        foreach (var (k, value) in Media.ViewerInfo()) info[k] = value;
        return info;
    }
}
