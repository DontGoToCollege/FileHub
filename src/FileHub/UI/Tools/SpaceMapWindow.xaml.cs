using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using FileHub.Core.Indexing;
using FileHub.Core.Keys;
using FileHub.Core.Search;
using FileHub.Platform;
using FileHub.UI.Common;
using FileHub.UI.Explorer;

namespace FileHub.UI.Tools;

/// <summary>
/// What takes the space under a folder: a nested treemap coloured by type, the folder's children by size beside it, and
/// the drives to pick from. Sizes come from the index only, so no drive is read or woken.
/// </summary>
public partial class SpaceMapWindow : Window, IKeySurface
{
    public sealed class Row : ObservableObject
    {
        public required string Name { get; init; }
        public long Size { get; init; }
        public bool IsDir { get; init; }
        public double Share { get; init; }
        public string Glyph => IsDir ? "\uE8B7" : "\uE7C3";
        public Brush Swatch { get; init; } = Brushes.Gray;
        public string SizeText => SizeRange.Format(Size);
        public string Percent => Share >= 0.0995 ? $"{Share * 100:0}%" : Share >= 0.001 ? $"{Share * 100:0.0}%" : "<0.1%";
        public GridLength Fill => new(Share, GridUnitType.Star);
        public GridLength Rest => new(Math.Max(0, 1 - Share), GridUnitType.Star);
        private bool _hot;
        public bool Hot { get => _hot; set => Set(ref _hot, value); }
    }

    private sealed record Crumb(string Name, string Path, bool Known, Visibility Separator);

    private sealed class DriveCard : ObservableObject
    {
        public DriveCard(FileItem item, bool indexed)
        {
            Item = item; _indexed = indexed;
            // a slow drive fills in after the window is up
            item.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Detail));
        }
        private readonly bool _indexed;
        public FileItem Item { get; }
        public string Detail => _indexed ? Item.SpaceText : "Not in the index";
        private bool _current;
        public bool Current { get => _current; set => Set(ref _current, value); }
    }

    static SpaceMapWindow() => KeyDispatcher.Install();

    private string _root;
    private readonly Stack<string> _back = new();
    private readonly Dictionary<string, Treemap.Cell> _cellByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Row> _rowByName = new(StringComparer.OrdinalIgnoreCase);
    private Treemap.Cell? _smallCell;
    private Row? _hotRow;
    private string _shownRoot = "";
    private WeakReference<FileIndex>? _shownIndex;   // weak: a replaced index must be let go
    private bool _rendering, _again;

    public SpaceMapWindow(string folder)
    {
        _root = Normal(folder);
        InitializeComponent();
        ListColumn.Width = new GridLength(Sizing.SpaceMapList(Width));
        foreach (var (name, kind) in Treemap.Kinds.Select((k, i) => (k.Name, i)))
        {
            Legend.Children.Add(new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2), Background = Treemap.BrushOf(kind), Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
            Legend.Children.Add(new TextBlock { Text = name, Opacity = 0.8, Margin = new Thickness(0, 0, 14, 0) });
        }
        BackButton.Click += (_, _) => GoBack();
        UpButton.Click += (_, _) => GoUp();
        GoButton.Click += (_, _) => EditPath();
        PathBox.KeyDown += PathBox_KeyDown;
        PathBox.LostKeyboardFocus += (_, e) => { if (e.NewFocus is not System.Windows.Controls.ContextMenu) ClosePath(); };   // its own right-click menu: stays

        Map.Hovered += Hover;
        Map.Clicked += c => { if ((c.IsDir ? c : c.Parent) is { } f) Go(f.PathFrom(_shownRoot)); };
        Map.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (Map.CellAt(e.GetPosition(Map)) is { } c) ShowMenu(c.PathFrom(_shownRoot), c.IsDir || c.IsSmall);
        };
        Map.SizeChanged += (_, _) => Render();

        List.SelectionChanged += (_, _) => Map.Select(List.SelectedItem is Row r ? CellFor(r) : null);
        List.MouseDoubleClick += (_, e) => { if ((e.OriginalSource as FrameworkElement)?.DataContext is Row { IsDir: true } r) Go(PathOf(r)); };   // not the scrollbar
        List.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            if ((e.OriginalSource as FrameworkElement)?.DataContext is Row r) { List.SelectedItem = r; ShowMenu(PathOf(r), r.IsDir); }
        };
        List.MouseMove += (_, e) => { if ((e.OriginalSource as FrameworkElement)?.DataContext is Row r) Map.Highlight(CellFor(r)); };
        List.MouseLeave += (_, _) => Map.Highlight(null);

        Loaded += (_, _) => { ThemeManager.ApplyToWindow(this); Go(_root, false); LoadDrives(); };
        ThemeManager.Changed += Render;
        Closed += (_, _) => ThemeManager.Changed -= Render;
        ScreenFit.Attach(this);
    }

    // the picture is made in physical pixels: another scaling needs another one
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi) { base.OnDpiChanged(oldDpi, newDpi); Render(); }

    // ------------------------------------------------------------------ keys

    public IReadOnlyList<string> KeyStack() => PathBox.IsKeyboardFocused ? new[] { "text", "spacemap" } : new[] { "spacemap" };

    // arrows pick a child, Enter opens it, Apps is its menu; Back, Up and Go to as the buttons
    public KeyResult RunKey(KeyAction action, string gesture, bool repeat)
    {
        switch (action.Id)
        {
            case "spacemove": Step(gesture is "Left" or "Up" ? -1 : 1); break;
            case "spaceopen" or "spacemenu":
                if (List.SelectedItem is not Row r || action.Id == "spaceopen" && Keyboard.FocusedElement is ButtonBase) return KeyResult.NotHere;
                if (action.Id == "spaceopen" && r.IsDir) Go(PathOf(r));
                else ShowMenu(PathOf(r), r.IsDir, at: CellFor(r));
                break;
            case "spaceup": GoUp(); break;
            case "spaceback": GoBack(); break;
            case "spaceaddress": EditPath(); break;
            default: return KeyResult.NotHere;
        }
        return KeyResult.Used;
    }

    private void Step(int by)
    {
        int n = List.Items.Count, i = List.SelectedIndex;
        if (n == 0) return;
        List.SelectedIndex = i < 0 ? 0 : (i + by + n) % n;
        List.ScrollIntoView(List.SelectedItem);
        if (List.SelectedItem is not Row r) return;
        Describe(PathOf(r), r.Size, r.IsDir);
        if (App.TestMode) Log.Info("Test space map on: " + r.Name);
    }

    // ------------------------------------------------------------------ moving around

    private static string Normal(string folder)
    {
        folder = folder.TrimEnd('\\');
        return folder.Length == 2 && folder[1] == ':' ? folder + "\\" : folder;
    }

    private string PathOf(Row r) => Path.Combine(_shownRoot, r.Name);

    private void GoBack() { if (_back.Count > 0) Go(_back.Pop(), false); }
    private void GoUp() { if (Path.GetDirectoryName(_root) is { Length: > 0 } p) Go(p); }

    private bool Go(string folder, bool record = true)
    {
        folder = Normal(folder);
        var index = App.Index.Index;
        bool known = index.FindDirectory(folder) >= 0;
        if (!known) HoverText.Text = $"{folder} isn't in FileHub's index.";
        // the first folder is named even when it isn't there, so Up and the drives still work from it
        if (!known && record) return false;
        if (record && !folder.Equals(_root, StringComparison.OrdinalIgnoreCase)) _back.Push(_root);
        _root = folder;
        var crumbs = new List<Crumb>();
        for (string? p = folder; !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
        {
            string name = Path.GetFileName(p);
            crumbs.Insert(0, new Crumb(name.Length > 0 ? name : p, p, index.FindDirectory(p) >= 0, Visibility.Visible));
        }
        if (crumbs.Count > 0) crumbs[0] = crumbs[0] with { Separator = Visibility.Collapsed };
        Crumbs.ItemsSource = crumbs;
        CrumbScroll.UpdateLayout();
        CrumbScroll.ScrollToRightEnd();
        BackButton.IsEnabled = _back.Count > 0;
        UpButton.IsEnabled = !string.IsNullOrEmpty(Path.GetDirectoryName(folder));
        MarkDrive();
        Render();
        return known;
    }

    private void Crumb_Click(object sender, RoutedEventArgs e) { if ((sender as FrameworkElement)?.DataContext is Crumb c) Go(c.Path); }
    private void Drive_Click(object sender, RoutedEventArgs e) { if ((sender as FrameworkElement)?.DataContext is DriveCard d) Go(d.Item.FullPath); }

    private void EditPath()
    {
        PathBox.Text = _root;
        CrumbScroll.Visibility = Visibility.Hidden;
        PathBox.Visibility = Visibility.Visible;
        PathBox.UpdateLayout();
        PathBox.SelectAll();
        Keyboard.Focus(PathBox);
    }

    private void ClosePath()
    {
        PathBox.Visibility = Visibility.Collapsed;
        CrumbScroll.Visibility = Visibility.Visible;
    }

    private void PathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        if (e.Key == Key.Escape || Go(PathBox.Text.Trim().Trim('"'))) { ClosePath(); Focus(); }
    }

    private async void LoadDrives()
    {
        var items = await Task.Run(() => { var l = new List<FileItem>(); ExplorerTab.AddDrives(l, false); return l; });
        var index = App.Index.Index;
        Drives.ItemsSource = items.Select(i => new DriveCard(i, index.FindDirectory(i.FullPath) >= 0)).ToList();
        MarkDrive();
    }

    private void MarkDrive()
    {
        foreach (var d in Drives.ItemsSource as IEnumerable<DriveCard> ?? [])
            d.Current = _root.StartsWith(d.Item.FullPath, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ drawing

    /// <summary>Makes the map and the list off the UI thread; asked again meanwhile, goes once more for the latest.</summary>
    private async void Render()
    {
        if (!IsLoaded) return;
        if (_rendering) { _again = true; return; }
        _rendering = true;
        try { do { _again = false; await RenderOnce(); } while (_again); }
        catch (Exception e) { Log.Warn($"Space map of {_root}: {e}"); }
        finally { _rendering = false; }
    }

    private async Task RenderOnce()
    {
        string root = _root;
        var index = App.Index.Index;
        var size = new Size(Map.ActualWidth, Map.ActualHeight);
        if (size.Width < 4 || size.Height < 4) return;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        bool dark = ThemeManager.IsDark, list = root != _shownRoot || !(_shownIndex != null && _shownIndex.TryGetTarget(out var was) && was == index);
        if (list) TotalText.Text = "reading…";
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var made = await Task.Run(() =>
        {
            int id = index.FindDirectory(root);
            if (id < 0) return default;
            var cells = Treemap.Layout(index, id, size);
            var image = Treemap.Paint(cells, size, scale, dark);
            List<Row>? rows = null;
            long total = index.FolderSize(id);
            if (list)
            {
                var (children, sum) = Treemap.ChildrenOf(index, id);
                rows = children.Select(c => new Row
                {
                    Name = c.Name, Size = c.Size, IsDir = c.IsDir, Share = (double)c.Size / sum,
                    Swatch = Treemap.BrushOf(c.IsDir ? Treemap.FolderKind : Treemap.KindOf(c.Name)),
                }).ToList();
            }
            return (Cells: cells, Image: image, Rows: rows, Total: total);
        });
        if (root != _root) { _again = true; return; }   // a newer click won
        if (made.Cells == null) { _shownRoot = ""; TotalText.Text = ""; List.ItemsSource = null; Map.Show(new(), null, size); return; }

        string? selected = list ? null : (List.SelectedItem as Row)?.Name;
        _shownRoot = root; _shownIndex = new(index);
        _cellByName.Clear(); _smallCell = null;
        foreach (var c in made.Cells.Where(c => c.Parent == null))
            if (c.IsSmall) _smallCell = c;
            else _cellByName.TryAdd(c.Name, c);
        Map.Show(made.Cells, made.Image, size);
        if (made.Rows != null)
        {
            _rowByName.Clear(); _hotRow = null;
            foreach (var r in made.Rows) _rowByName.TryAdd(r.Name, r);
            List.ItemsSource = made.Rows;
            if (made.Rows.Count > 0) List.ScrollIntoView(made.Rows[0]);
            TotalText.Text = SizeRange.Format(made.Total);
            HoverText.Text = made.Rows.Count == 0 ? "Nothing here takes any space." : " ";
        }
        else if (selected != null && _rowByName.TryGetValue(selected, out var row)) Map.Select(CellFor(row));
        if (App.TestMode && list)
        {
            Log.Info("Test space map: " + root);
            Log.Info($"Test space map made in {clock.ElapsedMilliseconds} ms: {made.Cells.Count} blocks, {made.Rows?.Count} rows");
        }
    }

    /// <summary>A child's own block, or the "smaller items" one it is part of.</summary>
    private Treemap.Cell? CellFor(Row r) => _cellByName.GetValueOrDefault(r.Name) ?? _smallCell;

    private void Describe(string path, long size, bool isDir) =>
        HoverText.Text = $"{path}   ·   {SizeRange.Format(size)}" + (isDir ? "   ·   click or Enter to open" : "");

    private void Hover(Treemap.Cell? c)
    {
        if (_hotRow != null) _hotRow.Hot = false;
        _hotRow = c is { Top: { IsSmall: false } top } ? _rowByName.GetValueOrDefault(top.Name) : null;
        if (_hotRow != null) _hotRow.Hot = true;
        if (c == null) HoverText.Text = " ";
        else if (c.IsSmall) HoverText.Text = $"{c.Name} in {c.PathFrom(_shownRoot)}   ·   {SizeRange.Format(c.Size)}";
        else Describe(c.PathFrom(_shownRoot), c.Size, c.IsDir);
    }

    // ------------------------------------------------------------------ menu

    /// <param name="at">By keys: the block to open the menu at (else at the mouse).</param>
    private void ShowMenu(string path, bool isDir, Treemap.Cell? at = null)
    {
        var menu = new ContextMenu();
        if (at != null) { menu.PlacementTarget = Map; menu.Placement = PlacementMode.Relative; menu.HorizontalOffset = at.Rect.X + 3; menu.VerticalOffset = at.Rect.Y + Treemap.Header; }
        void Add(string text, Action a) { var mi = new MenuItem { Header = text }; mi.Click += (_, _) => a(); menu.Items.Add(mi); }
        if (isDir && !path.Equals(_root, StringComparison.OrdinalIgnoreCase)) Add("Space map of this folder", () => Go(path));
        Add(isDir ? "Open in FileHub" : "Open", () =>
        {
            if (isDir) App.ShowExplorer(path);
            else
            {
                Core.Shell.FileOpenLog.Begin(path);   // before the wake, so it's logged as it was
                DriveState.WhenAwake(new[] { path }, Dispatcher, () => Core.Shell.ShellUtil.Open(path, IntPtr.Zero));   // a real action: it may wake the drive
            }
        });
        Add("Show in folder", () => App.ShowExplorer(Path.GetDirectoryName(path), selectPath: path));
        menu.IsOpen = true;
    }
}
