using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FileHub.Core.Indexing;
using FileHub.Core.Keys;
using FileHub.Core.Search;
using FileHub.UI.Common;

namespace FileHub.UI.Tools;

/// <summary>
/// What takes the space under a folder, as nested blocks sized by bytes (a squarified treemap), straight from the
/// index's sizes: no disk access. Click a folder block to go into it; right-click for Open / Show in folder.
/// </summary>
public sealed class SpaceMapWindow : Window, IKeySurface
{
    static SpaceMapWindow() => KeyDispatcher.Install();

    public IReadOnlyList<string> KeyStack() => new[] { "spacemap" };

    // arrows pick a block, Enter opens it, Apps is its menu; Back and Up as the buttons
    public KeyResult RunKey(KeyAction action, string gesture, bool repeat)
    {
        switch (action.Id)
        {
            case "spacemove": _map.Step(gesture is "Left" or "Up" ? -1 : 1); break;
            case "spaceopen" or "spacemenu":
                if (_map.Marked is not { } c || action.Id == "spaceopen" && Keyboard.FocusedElement is System.Windows.Controls.Primitives.ButtonBase) return KeyResult.NotHere;
                if (action.Id == "spaceopen" && c.IsDir) Show(c.Path);
                else ShowMenu(c, at: true);
                break;
            case "spaceup": GoUp(); break;
            case "spaceback": GoBack(); break;
            default: return KeyResult.NotHere;
        }
        return KeyResult.Used;
    }

    private void GoBack() { if (_back.Count > 0) Show(_back.Pop(), false); }
    private void GoUp() { if (Path.GetDirectoryName(_root.TrimEnd('\\')) is { } p) Show(p.Length == 2 ? p + "\\" : p); }

    private readonly TreemapView _map = new();
    private readonly TextBlock _where = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _hover = new() { Margin = new Thickness(0, 8, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _up = new() { Content = "Up", MinWidth = 60, Margin = new Thickness(0, 0, 10, 0) };
    private readonly Stack<string> _back = new();
    private string _root;

    public SpaceMapWindow(string folder)
    {
        _root = folder;
        Title = "Space map"; Width = 1100; Height = 760; MinWidth = 500; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        FontFamily = (FontFamily)FindResource("UIFont"); FontSize = 13; UseLayoutRounding = true;

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var back = new Button { Content = "Back", MinWidth = 60, Margin = new Thickness(0, 0, 6, 0) };
        back.Click += (_, _) => GoBack();
        _up.Click += (_, _) => GoUp();
        DockPanel.SetDock(back, Dock.Left); top.Children.Add(back);
        DockPanel.SetDock(_up, Dock.Left); top.Children.Add(_up);
        var legend = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (label, brush) in TreemapView.Legend)
        {
            legend.Children.Add(new Border { Width = 10, Height = 10, Background = brush, Margin = new Thickness(10, 0, 4, 0) });
            legend.Children.Add(new TextBlock { Text = label, Opacity = 0.8 });
        }
        DockPanel.SetDock(legend, Dock.Right); top.Children.Add(legend);
        top.Children.Add(_where);

        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
        DockPanel.SetDock(_hover, Dock.Bottom); root.Children.Add(_hover);
        root.Children.Add(new Border { Child = _map, ClipToBounds = true });
        Content = root;

        _map.Hovered += c => _hover.Text = c == null ? "" : $"{c.Path}   ·   {SizeRange.Format(c.Size)}" + (c.IsDir ? "   ·   click to open" : "");
        _map.Clicked += c => { if (c.IsDir) Show(c.Path); };
        _map.MouseRightButtonUp += (_, e) => { if (_map.CellAt(e.GetPosition(_map)) is { } c) ShowMenu(c); e.Handled = true; };
        Loaded += (_, _) => { ThemeManager.ApplyToWindow(this); Show(_root, false); };
        ScreenFit.Attach(this);
    }

    private void ShowMenu(TreemapView.Cell c, bool at = false)
    {
        var menu = new ContextMenu();
        if (at) { menu.PlacementTarget = _map; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Relative; menu.HorizontalOffset = c.Rect.X + 3; menu.VerticalOffset = c.Rect.Y + 17; }
        void Add(string text, Action a) { var mi = new MenuItem { Header = text }; mi.Click += (_, _) => a(); menu.Items.Add(mi); }
        if (c.IsDir) Add("Space map of this folder", () => Show(c.Path));
        Add(c.IsDir ? "Open in FileHub" : "Open", () => { if (c.IsDir) App.ShowExplorer(c.Path); else Core.Shell.ShellUtil.Open(c.Path, IntPtr.Zero); });
        Add("Show in folder", () => App.ShowExplorer(Path.GetDirectoryName(c.Path.TrimEnd('\\')), selectPath: c.Path));
        menu.IsOpen = true;
    }

    private async void Show(string folder, bool record = true)
    {
        var index = App.Index.Index;
        int id = index.FindDirectory(folder);
        if (id < 0) { _where.Text = $"{folder} isn't in FileHub's index."; return; }
        if (record && !string.Equals(folder, _root, StringComparison.OrdinalIgnoreCase)) _back.Push(_root);
        _root = folder;
        _where.Text = $"{folder}   ·   {SizeRange.Format(index.FolderSize(id))}   ·   reading…";
        _up.IsEnabled = Path.GetDirectoryName(folder.TrimEnd('\\')) != null;
        var node = await Task.Run(() => TreemapView.Build(index, id, 4));
        if (!string.Equals(folder, _root, StringComparison.OrdinalIgnoreCase)) return;   // a newer click won
        _where.Text = $"{folder}   ·   {SizeRange.Format(node.Size)}";
        _map.Show(node, index.PathOf(id));
        if (App.TestMode) Platform.Log.Info("Test space map: " + folder);
    }
}

/// <summary>Draws the nested blocks itself (thousands of them), so no element per block.</summary>
public sealed class TreemapView : FrameworkElement
{
    public sealed class Node
    {
        public int Id; public string Name = ""; public long Size; public bool IsDir; public string Ext = "";
        public List<Node>? Children;
    }

    public sealed class Cell
    {
        public Rect Rect; public string Path = ""; public long Size; public bool IsDir; public int Depth; public Brush Fill = Brushes.Gray; public string Label = "";
    }

    private static Brush B(string hex) { var b = (Brush)new BrushConverter().ConvertFromString(hex)!; b.Freeze(); return b; }
    private static readonly Brush FolderBrush = B("#3A4250"), OtherBrush = B("#8B8D98"), SmallBrush = B("#5A5F6B");
    private static readonly Pen Edge = new(B("#1E222A"), 1);
    private static readonly Dictionary<string, Brush> GroupBrushes = new()
    {
        ["video"] = B("#8E4EC6"), ["picture"] = B("#30A46C"), ["audio"] = B("#F76B15"), ["document"] = B("#3E8EED"),
        ["archive"] = B("#A07553"), ["code"] = B("#12A594"), ["executable"] = B("#E5484D"),
    };
    public static IEnumerable<(string, Brush)> Legend => GroupBrushes.Select(kv => (CultureInfo.CurrentCulture.TextInfo.ToTitleCase(kv.Key), kv.Value)).Append(("Other", OtherBrush));

    private Node? _root;
    private List<Cell> _cells = new();
    private Cell? _hot;

    public event Action<Cell?>? Hovered;
    public event Action<Cell>? Clicked;

    private string _rootPath = "";
    /// <summary>The path too: an id is only good in the index it came from, and that one can be replaced while the map is open.</summary>
    public void Show(Node root, string path) { _root = root; _rootPath = path; Relayout(); }

    private bool _byKeys;
    /// <summary>The block the keys are on.</summary>
    public Cell? Marked => _byKeys ? _hot : null;

    /// <summary>To the next or the previous of the folder's own blocks, largest first.</summary>
    public void Step(int by)
    {
        var own = _cells.Where(c => c.Depth == 0).ToList();
        if (own.Count == 0) return;
        int i = _hot == null ? -1 : own.IndexOf(_hot);
        _hot = own[i < 0 ? 0 : (i + by + own.Count) % own.Count];
        _byKeys = true;
        Hovered?.Invoke(_hot);
        InvalidateVisual();
        if (App.TestMode) Platform.Log.Info("Test space map on: " + _hot.Label);
    }

    public TreemapView() { SizeChanged += (_, _) => Relayout(); Cursor = Cursors.Hand; }

    /// <summary>The folder's tree <paramref name="depth"/> levels down, one pass over the index per level.</summary>
    public static Node Build(FileIndex index, int rootId, int depth)
    {
        var root = new Node { Id = rootId, Name = index.NameOf(rootId), Size = index.FolderSize(rootId), IsDir = true };
        var level = new Dictionary<int, Node> { [rootId] = root };
        Span<char> buf = stackalloc char[256];
        for (int d = 0; d < depth && level.Count > 0; d++)
        {
            var next = new Dictionary<int, Node>();
            var entries = index.Entries;
            int count = Math.Min(index.Count, entries.Length);
            for (int i = 0; i < count; i++)
            {
                ref var e = ref entries[i];
                if (e.IsDeleted || !level.TryGetValue(e.Parent, out var parent)) continue;
                var n = new Node { Id = i, IsDir = e.IsDirectory, Size = e.IsDirectory ? index.FolderSize(i) : e.Size, Name = index.Name(in e, buf).ToString() };
                if (n.Size <= 0) continue;
                if (!n.IsDir) n.Ext = FileTypes.ExtensionOf(n.Name);
                (parent.Children ??= new()).Add(n);
                if (n.IsDir) next[i] = n;
            }
            level = next;
        }
        return root;
    }

    private void Relayout()
    {
        _cells = new List<Cell>();
        _hot = null;
        _byKeys = false;
        if (_root?.Children != null && ActualWidth > 4 && ActualHeight > 4)
        {
            Lay(_root.Children, _rootPath, new Rect(0, 0, ActualWidth, ActualHeight), 0);
        }
        InvalidateVisual();
    }

    private void Lay(List<Node> children, string parentPath, Rect r, int depth)
    {
        double total = children.Sum(c => (double)c.Size);
        if (total <= 0 || r.Width < 2 || r.Height < 2) return;
        double scale = r.Width * r.Height / total;
        var items = children.OrderByDescending(c => c.Size).Select(c => (Node: c, Area: c.Size * scale)).ToList();
        // blocks under 6 px² become one grey "smaller items" block
        int keep = items.FindIndex(x => x.Area < 36);
        if (keep >= 0 && items.Count - keep > 1)
        {
            long rest = items.Skip(keep).Sum(x => x.Node.Size);
            items = items.Take(keep).Append((new Node { Id = -1, Name = $"{items.Count - keep:N0} smaller items", Size = rest }, rest * scale)).ToList();
        }
        foreach (var (node, rect) in Squarify(items, r))
        {
            string path = node.Id < 0 ? parentPath : Path.Combine(parentPath, node.Name);
            var cell = new Cell
            {
                Rect = rect, Path = path, Size = node.Size, IsDir = node.IsDir, Depth = depth, Label = node.Name,
                Fill = node.Id < 0 ? SmallBrush : node.IsDir ? FolderBrush : GroupBrushes.FirstOrDefault(g => FileTypes.IsIn(g.Key, node.Ext)).Value ?? OtherBrush,
            };
            _cells.Add(cell);
            if (node.IsDir && node.Children != null && rect.Width > 30 && rect.Height > 30)
                Lay(node.Children, path, new Rect(rect.X + 2, rect.Y + 17, rect.Width - 4, rect.Height - 19), depth + 1);
        }
    }

    /// <summary>Bruls-Huizing-van Wijk squarified layout: rows along the short side, added to while the worst aspect ratio improves.</summary>
    private static IEnumerable<(Node, Rect)> Squarify(List<(Node Node, double Area)> items, Rect r)
    {
        int i = 0;
        while (i < items.Count && r.Width > 0.5 && r.Height > 0.5)
        {
            double side = Math.Min(r.Width, r.Height), sum = 0, worst = double.MaxValue;
            int j = i;
            while (j < items.Count)
            {
                double s = sum + items[j].Area;
                double w = Math.Max(side * side * items[i].Area / (s * s), s * s / (side * side * items[j].Area));
                if (j > i && w > worst) break;
                worst = w; sum = s; j++;
            }
            bool column = r.Width >= r.Height;
            double thick = sum / side, pos = column ? r.Y : r.X;
            for (int k = i; k < j; k++)
            {
                double len = items[k].Area / thick;
                yield return (items[k].Node, column ? new Rect(r.X, pos, thick, len) : new Rect(pos, r.Y, len, thick));
                pos += len;
            }
            r = column ? new Rect(r.X + thick, r.Y, Math.Max(0, r.Width - thick), r.Height) : new Rect(r.X, r.Y + thick, r.Width, Math.Max(0, r.Height - thick));
            i = j;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));   // hit-testable everywhere
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        foreach (var c in _cells)
        {
            dc.DrawRectangle(c == _hot ? Brighter(c.Fill) : c.Fill, Edge, c.Rect);
            if (c.Rect.Width < 46 || c.Rect.Height < 16) continue;
            var text = new FormattedText(c.IsDir ? $"{c.Label}  {SizeRange.Format(c.Size)}" : c.Label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, 11, Brushes.White, dpi)
            { MaxTextWidth = Math.Max(1, c.Rect.Width - 6), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            dc.DrawText(text, new Point(c.Rect.X + 3, c.Rect.Y + 2));
        }
        if (Marked is { } m) dc.DrawRectangle(null, new Pen(Brushes.White, 3), m.Rect);   // over the blocks inside it
    }

    private static Brush Brighter(Brush b) => b is SolidColorBrush s
        ? new SolidColorBrush(Color.FromRgb((byte)Math.Min(255, s.Color.R + 40), (byte)Math.Min(255, s.Color.G + 40), (byte)Math.Min(255, s.Color.B + 40))) : b;

    /// <summary>The deepest block under the point.</summary>
    public Cell? CellAt(Point p) => _cells.LastOrDefault(c => c.Rect.Contains(p));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var c = CellAt(e.GetPosition(this));
        if (c == _hot) return;
        _byKeys = false;
        _hot = c; Hovered?.Invoke(c); InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e) { _hot = null; Hovered?.Invoke(null); InvalidateVisual(); }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        // a click inside a folder's block means that folder, unless it landed on a file drawn in it
        var c = CellAt(e.GetPosition(this));
        if (c != null) Clicked?.Invoke(c.IsDir ? c : _cells.LastOrDefault(x => x.IsDir && x.Rect.Contains(e.GetPosition(this)) && x.Depth < c.Depth) ?? c);
    }
}
