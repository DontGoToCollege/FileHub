using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using FileHub.Core.Search;
using FileHub.Core.Shell;
using FileHub.UI.Common;

namespace FileHub.UI.Tools;

/// <summary>One copy in a set of duplicates.</summary>
public sealed class DupRow : ObservableObject
{
    private bool _delete;
    private System.Windows.Media.ImageSource? _thumb;
    private bool _asked;
    private double _scale = 1;
    /// <summary>The window's scale: the picture is asked for in physical pixels, again when it changes.</summary>
    public double Scale { get => _scale; set { if (_scale == value) return; _scale = value; _asked = false; OnPropertyChanged(nameof(Thumb)); } }

    /// <summary>A small picture of the file (thumbnail or icon), asked for when the row is first shown.</summary>
    public System.Windows.Media.ImageSource? Thumb
    {
        get
        {
            if (!_asked) { _asked = true; _thumb = App.Images.Request(Path, false, Sizing.Pixels(48, Scale), true, Modified.Ticks, img => { _thumb = img; OnPropertyChanged(nameof(Thumb)); }); }
            return _thumb;
        }
    }
    public string Path { get; init; } = "";
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public long Size { get; init; }
    public DateTime Modified { get; init; }
    public string ModifiedText => Modified.ToLocalTime().ToString("g");
    public string Group { get; init; } = "";
    public int GroupId { get; init; }
    public bool Delete { get => _delete; set { if (Set(ref _delete, value)) Ticked?.Invoke(); } }
    public event Action? Ticked;
}

/// <summary>
/// Finds files with the same contents: candidates come from the in-memory index (same size, no disk access), then the
/// first and last 64 KB are compared, then whole files (SHA-256). Biggest sets first, shown as they're confirmed.
/// Ticked copies go to the Recycle Bin (one Undo); a set always keeps at least one copy.
/// </summary>
public sealed class DuplicatesWindow : Window
{
    private static readonly (string Label, long Bytes)[] MinSizes = { ("any size", 1), ("100 KB", 100 << 10), ("1 MB", 1 << 20), ("10 MB", 10 << 20), ("100 MB", 100 << 20) };
    private readonly TextBox _folder = new() { MinWidth = 300 };
    private readonly ComboBox _mode = new() { Width = 150, ItemsSource = new[] { "Same contents", "Similar pictures" }, SelectedIndex = 0 };
    private readonly ComboBox _min = new() { Width = 110, ItemsSource = MinSizes.Select(m => m.Label).ToList(), SelectedIndex = 2 };
    private readonly Button _find = new() { Content = "Find", MinWidth = 80, Margin = new Thickness(8, 0, 0, 0), IsDefault = true };
    private readonly Button _stop = new() { Content = "Stop", MinWidth = 80, Margin = new Thickness(8, 0, 0, 0), IsEnabled = false };
    private readonly TextBlock _status = new() { Margin = new Thickness(0, 8, 0, 8), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _ticked = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ListView _list = new();
    private readonly ObservableCollection<DupRow> _rows = new();
    private CancellationTokenSource? _cts;

    public DuplicatesWindow(string? folder, bool similar = false)
    {
        _mode.SelectedIndex = similar ? 1 : 0;
        Title = "Find duplicates"; Width = 1000; Height = 700; MinWidth = 640; MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        FontFamily = (FontFamily)FindResource("UIFont"); FontSize = 13; UseLayoutRounding = true;
        _folder.Text = folder ?? "";
        _find.Name = "FindBtn"; _folder.Name = "LookIn";   // for --click / --set-text in test runs

        var top = new StackPanel { Orientation = Orientation.Horizontal };
        top.Children.Add(new TextBlock { Text = "Look in", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        top.Children.Add(_folder);
        top.Children.Add(new TextBlock { Text = "Find", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 8, 0) });
        top.Children.Add(_mode);
        top.Children.Add(new TextBlock { Text = "Files from", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 8, 0) });
        top.Children.Add(_min);
        top.Children.Add(_find); top.Children.Add(_stop);
        _status.Text = "Leave \"Look in\" empty to search every indexed drive.";

        var grid = new GridView();
        var tick = new FrameworkElementFactory(typeof(CheckBox));
        tick.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(nameof(DupRow.Delete)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        grid.Columns.Add(new GridViewColumn { Header = "Delete", Width = 56, CellTemplate = new DataTemplate { VisualTree = tick } });
        var pic = new FrameworkElementFactory(typeof(Image));
        pic.SetBinding(Image.SourceProperty, new Binding(nameof(DupRow.Thumb)));
        pic.SetValue(WidthProperty, 48.0); pic.SetValue(HeightProperty, 48.0);
        grid.Columns.Add(new GridViewColumn { Header = "", Width = 60, CellTemplate = new DataTemplate { VisualTree = pic } });
        grid.Columns.Add(new GridViewColumn { Header = "Name", Width = 280, DisplayMemberBinding = new Binding(nameof(DupRow.Name)) });
        grid.Columns.Add(new GridViewColumn { Header = "Folder", Width = 440, DisplayMemberBinding = new Binding(nameof(DupRow.Folder)) });
        grid.Columns.Add(new GridViewColumn { Header = "Modified", Width = 140, DisplayMemberBinding = new Binding(nameof(DupRow.ModifiedText)) });
        _list.View = grid;
        var view = new ListCollectionView(_rows);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DupRow.Group)));
        _list.ItemsSource = view;
        var header = new FrameworkElementFactory(typeof(TextBlock));
        header.SetBinding(TextBlock.TextProperty, new Binding("Name"));
        header.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        header.SetValue(TextBlock.MarginProperty, new Thickness(4, 10, 0, 2));
        _list.GroupStyle.Add(new GroupStyle { HeaderTemplate = new DataTemplate { VisualTree = header } });
        VirtualizingPanel.SetIsVirtualizingWhenGrouping(_list, true);
        _list.MouseDoubleClick += (_, _) => ShowSelected();

        var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        Button B(string text, Action a, Panel p) { var b = new Button { Content = text, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 3, 10, 3) }; b.Click += (_, _) => a(); p.Children.Add(b); return b; }
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        B("Tick all but the newest", () => TickAllBut(newest: true), left).Margin = new Thickness(0);
        B("Tick all but the oldest", () => TickAllBut(newest: false), left);
        B("Tick all but the largest", () => { foreach (var g in _rows.GroupBy(r => r.GroupId)) { var keep = g.MaxBy(r => r.Size); foreach (var r in g) r.Delete = r != keep; } }, left);
        B("Untick all", () => { foreach (var r in _rows) r.Delete = false; }, left);
        B("Show in folder", ShowSelected, left);
        right.Children.Add(_ticked);
        B("Move ticked to Recycle Bin", DeleteTicked, right);
        DockPanel.SetDock(right, Dock.Right); bottom.Children.Add(right); bottom.Children.Add(left);

        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
        DockPanel.SetDock(_status, Dock.Top); root.Children.Add(_status);
        DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom);
        root.Children.Add(_list);
        Content = root;

        _find.Click += (_, _) => _ = FindAsync();
        _stop.Click += (_, _) => _cts?.Cancel();
        Loaded += (_, _) => ThemeManager.ApplyToWindow(this);
        ScreenFit.Attach(this);
        Closed += (_, _) => _cts?.Cancel();
        UpdateTicked();
    }

    private async Task FindAsync()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        _rows.Clear(); _nextGroup = 0;
        string folder = _folder.Text.Trim().Trim('"');
        long min = MinSizes[Math.Max(0, _min.SelectedIndex)].Bytes;
        _find.IsEnabled = false; _stop.IsEnabled = true;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var progress = new Progress<string>(s => _status.Text = s);
        int sets = 0;
        try
        {
            bool similar = _mode.SelectedIndex == 1;
            _similar = similar;
            sets = await Task.Run(() => similar ? ScanSimilar(folder, min, progress, set => Dispatcher.BeginInvoke(() => AddSet(set)), cts.Token)
                                                : Scan(folder, min, progress, set => Dispatcher.BeginInvoke(() => AddSet(set)), cts.Token));
            _status.Text = $"{sets:N0} set{(sets == 1 ? "" : "s")} of {(_similar ? "similar pictures" : "duplicates")} found in {sw.Elapsed.TotalSeconds:F0} s." + (sets > 0 ? " Double-click a file to see it in its folder." : "");
        }
        catch (OperationCanceledException) { _status.Text = $"Stopped. {_rows.Select(r => r.GroupId).Distinct().Count():N0} sets found so far."; }
        catch (Exception e) { _status.Text = e.Message; }
        finally { if (_cts == cts) { _find.IsEnabled = true; _stop.IsEnabled = false; } }
    }

    /// <summary>Returns the number of sets found; each confirmed set goes to <paramref name="found"/> as it's confirmed.</summary>
    private static int Scan(string folder, long min, IProgress<string> progress, Action<List<(string Path, long Size, DateTime Modified)>> found, CancellationToken ct)
    {
        var index = App.Index.Index;
        int scope = -1;
        if (folder.Length > 0)
        {
            scope = index.FindDirectory(folder);
            if (scope < 0) throw new InvalidOperationException($"\"{folder}\" isn't in FileHub's index (an excluded drive, or not a folder).");
        }
        progress.Report("Looking for files of the same size in the index…");
        var bySize = new Dictionary<long, List<int>>();
        var entries = index.Entries;
        int count = Math.Min(index.Count, entries.Length);
        for (int id = 0; id < count; id++)
        {
            ref var e = ref entries[id];
            if (e.IsDeleted || e.IsDirectory || e.Size < min || (e.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) continue;
            if (scope >= 0 && !index.IsDescendantOf(id, scope)) continue;
            if (!bySize.TryGetValue(e.Size, out var l)) bySize[e.Size] = l = new List<int>(2);
            l.Add(id);
            if ((id & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
        }
        var groups = bySize.Where(kv => kv.Value.Count > 1).OrderByDescending(kv => kv.Key).ToList();
        int total = groups.Sum(g => g.Value.Count), done = 0, sets = 0;
        foreach (var (size, ids) in groups)
        {
            ct.ThrowIfCancellationRequested();
            progress.Report($"Comparing {done:N0} of {total:N0} files with a same-size twin ({SizeRange.Format(size)} now)… {sets:N0} sets so far");
            var files = new List<(string Path, long Size, DateTime Modified)>();
            foreach (int id in ids)
            {
                try { files.Add((index.PathOf(id), size, new DateTime(Math.Max(0, index[id].Modified), DateTimeKind.Utc))); } catch { }
            }
            done += ids.Count;
            // ends first (cheap), then whole files only where the ends agree
            foreach (var same in Split(files, f => Digest(f.Path, size, quick: true, ct)))
                foreach (var set in size <= 2 * QuickBytes ? new[] { same } : Split(same, f => Digest(f.Path, size, quick: false, ct)))
                {
                    sets++;
                    found(set);
                }
        }
        return sets;
    }

    private const int QuickBytes = 64 << 10;
    private const int MaxPictures = 40_000, MaxBits = 6;   // at most 6 of 64 bits apart counts as the same picture
    private bool _similar;

    /// <summary>
    /// Pictures that look the same (resized, re-saved, lightly edited copies), from the thumbnails FileHub already keeps:
    /// nothing is read from the pictures themselves. Pictures without a saved thumbnail yet are left out.
    /// </summary>
    private static int ScanSimilar(string folder, long min, IProgress<string> progress, Action<List<(string Path, long Size, DateTime Modified)>> found, CancellationToken ct)
    {
        var index = App.Index.Index;
        int scope = -1;
        if (folder.Length > 0)
        {
            scope = index.FindDirectory(folder);
            if (scope < 0) throw new InvalidOperationException($"\"{folder}\" isn't in FileHub's index (an excluded drive, or not a folder).");
        }
        progress.Report("Looking for pictures in the index…");
        var pics = new List<int>();
        var entries = index.Entries;
        int count = Math.Min(index.Count, entries.Length);
        Span<char> buf = stackalloc char[16];
        for (int id = 0; id < count; id++)
        {
            ref var e = ref entries[id];
            if (e.IsDeleted || e.IsDirectory || e.Size < min) continue;
            var ext = index.Extension(in e, buf);
            if (ext.Length == 0 || !FileTypes.IsIn("picture", ext.ToString())) continue;
            if (scope >= 0 && !index.IsDescendantOf(id, scope)) continue;
            pics.Add(id);
        }
        if (pics.Count > MaxPictures) throw new InvalidOperationException($"{pics.Count:N0} pictures there: pick a folder with fewer than {MaxPictures:N0} to compare.");
        var items = new List<(string Path, long Size, DateTime Modified, ulong Hash)>(pics.Count);
        int none = 0;
        for (int i = 0; i < pics.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (i % 250 == 0) progress.Report($"Reading saved thumbnails: {i:N0} of {pics.Count:N0}…");
            ref var e = ref index[pics[i]];
            string path = index.PathOf(pics[i]);
            if (App.Imaging.StoredThumb(path, e.Modified) is { } img && ShellImaging.DHash(img) is { } h)
                items.Add((path, e.Size, new DateTime(Math.Max(0, e.Modified), DateTimeKind.Utc), h));
            else none++;
        }
        progress.Report($"Comparing {items.Count:N0} pictures…");
        // every pair (popcount of the XOR): 40,000 pictures is 800 million checks, a few seconds
        var parent = Enumerable.Range(0, items.Count).ToArray();
        int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
        for (int a = 0; a < items.Count; a++)
        {
            if ((a & 1023) == 0) ct.ThrowIfCancellationRequested();
            ulong ha = items[a].Hash;
            for (int b = a + 1; b < items.Count; b++)
                if (System.Numerics.BitOperations.PopCount(ha ^ items[b].Hash) <= MaxBits) parent[Find(b)] = Find(a);
        }
        var sets = Enumerable.Range(0, items.Count).GroupBy(Find).Where(g => g.Count() > 1)
            .Select(g => g.Select(i => (items[i].Path, items[i].Size, items[i].Modified)).OrderByDescending(x => x.Size).ToList())
            .OrderByDescending(s => s.Count).ThenByDescending(s => s[0].Size).ToList();
        foreach (var s in sets) found(s);
        if (none > 0) progress.Report($"{none:N0} pictures have no saved thumbnail yet and were left out.");
        return sets.Count;
    }

    private static IEnumerable<List<T>> Split<T>(List<T> items, Func<T, string?> key)
        => items.Select(i => (i, k: key(i))).Where(x => x.k != null).GroupBy(x => x.k).Where(g => g.Count() > 1).Select(g => g.Select(x => x.i).ToList());

    /// <summary>SHA-256 of the file's first and last 64 KB (quick) or of all of it; null when it can't be read.</summary>
    private static string? Digest(string path, long size, bool quick, CancellationToken ct)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, quick ? FileOptions.RandomAccess : FileOptions.SequentialScan);
            if (fs.Length != size) return null;   // changed since it was indexed
            using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[quick ? QuickBytes : 1 << 20];
            if (quick)
            {
                h.AppendData(buf, 0, fs.ReadAtLeast(buf, (int)Math.Min(buf.Length, size), false));
                if (size > QuickBytes) { fs.Seek(Math.Max(QuickBytes, size - QuickBytes), SeekOrigin.Begin); h.AppendData(buf, 0, fs.ReadAtLeast(buf, buf.Length, false)); }
            }
            else
            {
                int n;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0) { ct.ThrowIfCancellationRequested(); h.AppendData(buf, 0, n); }
            }
            return Convert.ToHexString(h.GetHashAndReset());
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    private int _nextGroup;

    protected override void OnDpiChanged(System.Windows.DpiScale oldDpi, System.Windows.DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        foreach (var row in _rows) row.Scale = Sizing.ScaleOf(this);
    }

    private void AddSet(List<(string Path, long Size, DateTime Modified)> set)
    {
        int g = ++_nextGroup;
        long size = set[0].Size;
        string label = _similar
            ? $"{set.Count} similar pictures, largest {Path.GetFileName(set[0].Path)} ({SizeRange.Format(size)})  (set {g})"
            : $"{set.Count} copies of {Path.GetFileName(set[0].Path)} · {SizeRange.Format(size)} each · {SizeRange.Format(size * (set.Count - 1))} extra  (set {g})";
        foreach (var f in set)
        {
            var row = new DupRow { Path = f.Path, Size = f.Size, Modified = f.Modified, Group = label, GroupId = g, Scale = Sizing.ScaleOf(this) };
            row.Ticked += UpdateTicked;
            _rows.Add(row);
        }
    }

    private void TickAllBut(bool newest)
    {
        foreach (var g in _rows.GroupBy(r => r.GroupId))
        {
            var keep = newest ? g.MaxBy(r => r.Modified) : g.MinBy(r => r.Modified);
            foreach (var r in g) r.Delete = r != keep;
        }
    }

    private void UpdateTicked()
    {
        var t = _rows.Where(r => r.Delete).ToList();
        _ticked.Text = t.Count == 0 ? "" : $"{t.Count:N0} ticked · frees {SizeRange.Format(t.Sum(r => r.Size))}";
    }

    private void ShowSelected()
    {
        if (_list.SelectedItem is DupRow r) App.ShowExplorer(r.Folder, selectPath: r.Path);
    }

    private void DeleteTicked()
    {
        var ticked = _rows.Where(r => r.Delete).ToList();
        if (ticked.Count == 0) return;
        // never every copy of a set: that would delete the file outright, not a duplicate
        if (_rows.GroupBy(r => r.GroupId).FirstOrDefault(g => g.All(r => r.Delete)) is { } all)
        {
            MessageBox.Show(this, $"Every copy of {all.First().Name} is ticked. Untick the one to keep.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var paths = ticked.Select(r => r.Path).ToList();
        FileOperations.Delete(new WindowInteropHelper(this).Handle, paths);
        _ = Explorer.ExplorerTab.FilesTouched(paths);
        var gone = ticked.Where(r => !File.Exists(r.Path)).ToList();   // maybe only some of them
        if (gone.Count == 0) return;
        foreach (var r in gone) _rows.Remove(r);
        foreach (var lone in _rows.GroupBy(r => r.GroupId).Where(g => g.Count() < 2).SelectMany(g => g).ToList()) _rows.Remove(lone);
        UpdateTicked();
        _status.Text = $"Deleted {gone.Count:N0} files (Undo in FileHub Explorer's history).";
    }
}
