using System.Collections.Concurrent;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FileHub.Core.Indexing;
using FileHub.Core.Shell;
using FileHub.Platform;
using FileHub.UI.Common;

namespace FileHub.UI.Explorer;

/// <summary>Comparing the two panes' folders (Shift+F2): starting and ending it, and the bar under the panes.</summary>
public partial class ExplorerWindow
{
    private PaneCompare? _compare;

    /// <summary>Two panes side by side, so their folders can be compared.</summary>
    public bool TwoPanes => _shown.Count == 2;
    public bool Comparing => _compare != null;

    public void ToggleCompare()
    {
        if (_compare != null) { _compare.End(); return; }
        if (!TwoPanes) { Note("Open two panes first (Dual pane) to compare their folders."); return; }
        var (left, right) = (_shown[0].Pane, _shown[1].Pane);
        if (!PaneCompare.CanCompare(left.Tab) || !PaneCompare.CanCompare(right.Tab)) { Note("Only two folders on drives can be compared: not searches, zips, phones or This PC."); return; }
        if (string.Equals(left.Tab.Path, right.Tab.Path, StringComparison.OrdinalIgnoreCase)) { Note("Both panes show the same folder: open the other one first."); return; }
        _compare = new PaneCompare(left, right, Root, stillShown: () => !_gone && _shown.Any(t => t.Pane == left) && _shown.Any(t => t.Pane == right), ended: () => _compare = null);
    }
}

/// <summary>
/// One comparison of two panes' folders while it's on: marks the items in both lists, keeps the marks right as files change, and shows
/// the counts in a bar under the panes. Ends by itself when a pane goes to another folder, searches, or leaves the screen.
/// </summary>
public sealed class PaneCompare
{
    private readonly ExplorerPane _left, _right;
    private readonly string _leftRoot, _rightRoot;
    private readonly Grid _host;
    private readonly Func<bool> _stillShown;
    private readonly Action _ended;
    private readonly RowDefinition _row = new() { Height = GridLength.Auto };
    private readonly Border _bar;
    private readonly TextBlock _text = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 12, 0) };
    private readonly Button _select, _contents;
    private readonly DispatcherTimer _soon;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<string, FolderCompare.Pair> _read = new(StringComparer.OrdinalIgnoreCase);   // files whose contents were compared
    private FolderCompare? _last;
    private bool _over, _running, _again, _reading;
    private FileJob? _job;

    public static bool CanCompare(ExplorerTab t) => !t.IsVirtual && !t.IsSearch && !NetworkPlaces.IsServer(t.Path) && !ZipFolder.IsAt(t.Path, out _, out _);

    public PaneCompare(ExplorerPane left, ExplorerPane right, Grid host, Func<bool> stillShown, Action ended)
    {
        (_left, _right, _host, _stillShown, _ended) = (left, right, host, stillShown, ended);
        (_leftRoot, _rightRoot) = (left.Tab.Path, right.Tab.Path);
        Button Make(string name, string text, string tip, Action click)
        {
            var b = new Button { Name = name, Content = text, ToolTip = tip, Margin = new Thickness(6, 0, 0, 0), IsEnabled = false };
            UI.Common.KeyDispatcher.SetTipKey(b, name == "CompareClose" ? "compare" : UI.Common.KeyDispatcher.None);
            b.Click += (_, _) => click();
            return b;
        }
        _select = Make("CompareSelect", "Select what's different", "In each pane, selects what the other one lacks, has older or has different: ready to copy", SelectDifferent);
        _contents = Make("CompareContents", "Compare the contents too", "Reads the files that look the same (same date and size) on both sides", CompareContents);
        var close = Make("CompareClose", "Close", $"Stop comparing ({Core.Settings.Shortcuts.Get("compare")})", End);
        close.IsEnabled = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { _select, _contents, close } };
        DockPanel.SetDock(buttons, Dock.Right);
        _text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        _text.Text = "Comparing…";
        _bar = new Border { Padding = new Thickness(12, 6, 12, 6), BorderThickness = new Thickness(0, 1, 0, 0), Child = new DockPanel { Children = { buttons, _text } } };
        _bar.SetResourceReference(Border.BackgroundProperty, "CardBackgroundBrush");
        _bar.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
        Grid.SetRow(_bar, host.RowDefinitions.Count);
        host.RowDefinitions.Add(_row);
        host.Children.Add(_bar);

        _soon = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, (_, _) => { _soon!.Stop(); _ = Run(); }, host.Dispatcher);
        _soon.Stop();
        foreach (var p in new[] { left, right }) { p.Tab.Navigated += Moved; p.Tab.PropertyChanged += TabChanged; p.IsVisibleChanged += PaneShown; }
        App.Index.FileChanged += IndexChanged;
        if (Window.GetWindow(host) is { } window) window.Closed += (_, _) => End();
        _ = Run();
    }

    public void End()
    {
        if (_over) return;
        _over = true;
        _stop.Cancel(); _soon.Stop(); _job?.Cancel();
        foreach (var p in new[] { _left, _right }) { p.Tab.Navigated -= Moved; p.Tab.PropertyChanged -= TabChanged; p.IsVisibleChanged -= PaneShown; Mark(p, null); }
        App.Index.FileChanged -= IndexChanged;
        _host.Children.Remove(_bar);
        _host.RowDefinitions.Remove(_row);
        _ended();
    }

    // ------------------------------------------------------------------ what ends or renews it

    private void Moved()
    {
        if (!Same(_left.Tab.Path, _leftRoot) || !Same(_right.Tab.Path, _rightRoot)) End();
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private void PaneShown(object sender, DependencyPropertyChangedEventArgs e) => _host.Dispatcher.BeginInvoke(() =>   // once the window is done moving its panes about
    {
        if (_over) return;
        if (!_stillShown()) End();
        else _bar.Visibility = _left.IsVisible && _right.IsVisible ? Visibility.Visible : Visibility.Collapsed;   // a picture filling the window hides the other pane
    });

    private void TabChanged(object? sender, PropertyChangedEventArgs e)
    {
        var tab = (ExplorerTab)sender!;
        if (e.PropertyName == nameof(ExplorerTab.IsSearch) && tab.IsSearch) End();
        // new rows (a changed file, another sort) wear what's known until the folders are compared again, once the list is read
        else if (e.PropertyName == nameof(ExplorerTab.Items) && _last != null) Mark(tab == _left.Tab ? _left : _right, tab == _left.Tab ? _last.Left : _last.Right);
        else if (e.PropertyName == nameof(ExplorerTab.IsLoading) && !tab.IsLoading) { if (_last == null) _ = Run(); else Soon(); }
    }

    /// <summary>A file changed at any depth; the index knows it by now (any thread).</summary>
    private void IndexChanged(string path, bool folder)
    {
        if (!Under(path, _leftRoot) && !Under(path, _rightRoot) || Interlocked.Exchange(ref _told, 1) == 1) return;   // thousands of files: told once
        _host.Dispatcher.BeginInvoke(() => { Volatile.Write(ref _told, 0); Soon(); }, DispatcherPriority.Background);
    }
    private int _told;

    private static bool Under(string path, string root) => path.StartsWith(root, StringComparison.OrdinalIgnoreCase) && (root[^1] == '\\' || path.Length > root.Length && path[root.Length] == '\\');

    private void Soon() { if (!_over) { _soon.Stop(); _soon.Start(); } }

    // ------------------------------------------------------------------ comparing

    private async Task Run()
    {
        if (_running) { _again = true; return; }
        _running = true;
        try { do { _again = false; await Once(); } while (_again && !_over); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("Comparing folders", ex); if (!_over) _text.Text = "Comparing failed: " + ex.Message; }
        finally { _running = false; }
    }

    private static CompareSide Side(string root)
    {
        bool asleep = DriveState.IsAsleep(root);
        // paused, or not told of changes, the index may be out of date: then only a sleeping drive is read from it
        bool current = App.Index.State == IndexState.Ready && !App.IndexingPaused && App.RealTimeIndexing;
        var excludes = App.Settings.Index.Excludes.ToList();
        return new(root, current || asleep ? App.Index.Index : null, asleep, p => IndexBuilder.IsExcluded(p, System.IO.Path.GetFileName(p), excludes) || IndexBuilder.InExcluded(p, excludes, App.Settings.Index.Roots));
    }

    private async Task Once()
    {
        if (_last == null && (_left.Tab.IsLoading || _right.Tab.IsLoading)) return;   // TabChanged starts it once both lists are there
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var shown = Rows(_left).Concat(Rows(_right)).Select(i => FolderCompare.Key(i.Name, i.IsDirectory)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        FolderCompare c = null!;
        bool listed = await Task.Run(() => (c = new FolderCompare(Side(_leftRoot), Side(_rightRoot), _read, _stop.Token)).Items(shown));
        if (_over) return;
        if (!listed) { _text.Text = "These folders can't be compared: one can't be read, or is asleep and not in the index."; return; }
        long items = sw.ElapsedMilliseconds;
        // big folders take a while to look into: what's known already shows meanwhile (the first time; later the old marks stay)
        var known = _last == null ? (new Dictionary<string, CompareMark>(c.Left, c.Left.Comparer), new Dictionary<string, CompareMark>(c.Right, c.Right.Comparer)) : default;
        var folders = Task.Run(c.Folders);
        if (_last == null && await Task.WhenAny(folders, Task.Delay(80)) != folders && !_over) { Mark(_left, known.Item1); Mark(_right, known.Item2); _text.Text = "Looking inside the folders…"; }
        await folders;
        if (_over) return;
        _last = c;
        Mark(_left, c.Left); Mark(_right, c.Right);
        Describe();
        if (sw.ElapsedMilliseconds > 100 || App.TestMode) Log.Info($"Folders compared: {c.Left.Count:N0} and {c.Right.Count:N0} items in {sw.ElapsedMilliseconds} ms (the lists {items}): {_text.Text}");
        if (App.TestMode && shown.Count <= 40)
            foreach (var p in new[] { _left, _right }) Log.Info($"Test marks {(p == _left ? "left" : "right")}: " + string.Join(", ", Rows(p).Select(i => $"{i.Name}={i.Mark?.Kind}").Order(StringComparer.Ordinal)));
    }

    private static IEnumerable<FileItem> Rows(ExplorerPane p) => p.FileList.Items ?? [];

    private static void Mark(ExplorerPane p, Dictionary<string, CompareMark>? marks)
    {
        foreach (var i in Rows(p)) i.Mark = marks?.GetValueOrDefault(FolderCompare.Key(i.Name, i.IsDirectory));
    }

    private void Describe()
    {
        int L(CompareKind k) => Rows(_left).Count(i => i.Mark?.Kind == k);
        int R(CompareKind k) => Rows(_right).Count(i => i.Mark?.Kind == k);
        var parts = new List<string>();
        void Add(int n, string what) { if (n > 0) parts.Add($"{n:N0} {what}"); }
        Add(L(CompareKind.OnlyHere), "only on the left"); Add(R(CompareKind.OnlyHere), "only on the right");
        Add(L(CompareKind.Newer), "newer on the left"); Add(R(CompareKind.Newer), "newer on the right");
        Add(L(CompareKind.OtherSize), "another size"); Add(L(CompareKind.Contents), "other contents");
        Add(L(CompareKind.Inside), L(CompareKind.Inside) == 1 ? "folder different inside" : "folders different inside");
        Add(L(CompareKind.Unread), "couldn't be read");
        int same = L(CompareKind.Same), unread = _last?.Unread.Count ?? 0;
        bool different = parts.Count > (L(CompareKind.Unread) > 0 ? 1 : 0);
        if (parts.Count == 0) parts.Add(same == 0 ? "Both folders are empty" : "No differences");
        if (same > 0) parts.Add($"{same:N0} the same" + (unread > 0 ? " by date and size" : !_read.IsEmpty ? ", contents too" : ""));
        _text.Text = string.Join(" · ", parts);
        _text.ToolTip = $"Left: {_leftRoot}\nRight: {_rightRoot}\n{string.Join("\n", parts)}";
        _select.IsEnabled = different;
        _contents.IsEnabled = unread > 0 && !_reading;
    }

    // ------------------------------------------------------------------ the bar's buttons

    private void SelectDifferent()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        foreach (var p in new[] { _left, _right })
            p.FileList.SelectWhere(i => i.Mark?.Kind is CompareKind.OnlyHere or CompareKind.Newer or CompareKind.OtherSize or CompareKind.Inside or CompareKind.Contents);
        (Window.GetWindow(_host) as ExplorerWindow)?.ActivePane?.FocusList();   // the keys (Ctrl+C) go to the list, not the button
        if (sw.ElapsedMilliseconds > 100 || App.TestMode) Log.Info($"Different items selected: {_left.FileList.SelectedItems.Count:N0} and {_right.FileList.SelectedItems.Count:N0} in {sw.ElapsedMilliseconds} ms");
    }

    private void CompareContents()
    {
        if (_reading || _last is not { Unread.Count: > 0 }) return;
        _reading = true; _contents.IsEnabled = false;
        // the one thing here that may wake a drive: it has to be read
        string waking = DriveState.WhenAwake([_leftRoot, _rightRoot], _host.Dispatcher, ReadContents);
        if (waking.Length > 0 && _reading) _text.Text = $"Waking {waking} to compare the contents…";
    }

    private void ReadContents()
    {
        if (_over) return;
        var pairs = _last!.Unread.ToList();
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            FileJob.Run($"Comparing the contents of {pairs.Count:N0} {(pairs.Count == 1 ? "file" : "files")}", [_leftRoot, _rightRoot], job =>
            {
                _job = job;
                if (_over) job.Cancel();
                int atOnce = FileJob.FilesAtOnce([_leftRoot, _rightRoot]);
                FolderCompare.Read(job, _leftRoot, _rightRoot, pairs, atOnce, _read);
                Log.Info($"Contents compared: {pairs.Count:N0} files, {job.DoneBytes:N0} bytes, {atOnce} at a time, {sw.ElapsedMilliseconds} ms");
                return true;
            });
        }
        catch (OperationCanceledException) { }   // what was read counts; the rest can be read later
        catch (Exception ex) { Log.Warn("Comparing contents: " + ex.Message); }
        finally { _job = null; _reading = false; }
        if (!_over) _ = Run();
    }
}
