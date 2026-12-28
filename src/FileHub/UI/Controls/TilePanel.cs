/// <summary>Arranges an Explorer window's panes from TileLayout and owns the dividers between them. A pane that stays shown is never taken out of the tree, only given another rectangle.</summary>
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace FileHub.UI.Controls;

public sealed class TilePanel : Panel
{
    private const double Grip = 4;   // seamless: how far into each tile the divider still gets the mouse
    private bool _seamless;
    private readonly TileLayout _layout = new();
    private readonly List<UIElement> _tiles = new();
    private readonly List<GridSplitter> _bars = new();
    private List<DividerPlace> _places = new();
    private Size _size;
    private UIElement? _only;
    private double[] _beforeDrag = Array.Empty<double>();

    /// <summary>No lines between the tiles (frameless, fullscreen): they touch, and each divider lies unseen over the
    /// seam, the only sign of it the resize cursor.</summary>
    public bool Seamless
    {
        get => _seamless;
        set { if (value == _seamless) return; _seamless = value; InvalidateMeasure(); InvalidateArrange(); }
    }

    private double Gap => _seamless ? 0 : 5;   // the divider's width

    /// <summary>The point (the panel's coordinates) is on a seam: a video there lets the mouse through to the divider.</summary>
    public bool OnSeam(Point at) => _seamless && _only == null && _places.Any(p => Hit(p).Contains(at));

    private Rect Hit(DividerPlace p)
    {
        var r = p.Bounds;
        if (_seamless) r.Inflate(p.Vertical ? Grip : 0, p.Vertical ? 0 : Grip);
        return r;
    }

    /// <summary>The smallest a divider leaves a tile; empty (the dual pane) lets it close one up.</summary>
    public Size MinTile { get; set; }

    public IReadOnlyList<UIElement> Shown => _tiles;

    /// <summary>The tiles' shape: split, move and remove through it, then Show the tiles in its reading order.</summary>
    public TileLayout Layout => _layout;

    /// <summary>The tiles' places now, in their order.</summary>
    public Rect[] Rects() => _layout.Arrange(_size, Gap, Scale);

    /// <summary>TileLayout.Trial and RoomFor at the panel's size; <paramref name="lone"/>: as if one tile filled it.</summary>
    public (Rect Moved, Rect Kept)? Trial(int from, int to, TileSide side, bool lone = false) => (lone ? new TileLayout() : _layout).Trial(from, to, side, _size, Gap, Scale);
    public (int At, TileSide Side)? RoomFor(int at, TileSide? side, bool lone = false) => (lone ? new TileLayout() : _layout).RoomFor(at, side, _size, Gap, Scale);

    /// <summary>One tile over the whole panel, the others and the dividers hidden (Full window); null: all of them.</summary>
    public UIElement? Only { get => _only; set { _only = value; Apply(); } }

    /// <summary>The tiles in their order. The same number keeps the shape and the dividers where they are; another number
    /// (one the Layout wasn't told about) puts them side by side at even sizes.</summary>
    public void Show(IReadOnlyList<UIElement> tiles)
    {
        foreach (var gone in _tiles.Except(tiles).ToList()) Release(gone);
        foreach (var t in tiles) if (!Children.Contains(t)) Children.Add(t);
        _tiles.Clear(); _tiles.AddRange(tiles);
        if (tiles.Count != _layout.Count) _layout.Reset(_tiles.Count);
        if (_bars.Count != Math.Max(0, _tiles.Count - 1)) MakeBars();
        Apply();
    }

    /// <summary>Takes a tile out at once (its tab is moving to another window); its place stays for the next Show.</summary>
    public void Release(UIElement tile)
    {
        if (!Children.Contains(tile)) return;
        Children.Remove(tile);
        tile.Visibility = Visibility.Visible;
    }

    private void Apply()
    {
        for (int i = 0; i < _tiles.Count; i++)
        {
            var t = _tiles[i];
            t.Visibility = _only == null || t == _only ? Visibility.Visible : Visibility.Collapsed;
            // Tab goes through them in their order on screen, not the order they arrived in
            KeyboardNavigation.SetTabNavigation(t, KeyboardNavigationMode.Local);
            KeyboardNavigation.SetTabIndex(t, 2 * i);
        }
        foreach (var bar in _bars) bar.Visibility = _only == null ? Visibility.Visible : Visibility.Collapsed;
        InvalidateMeasure();
        InvalidateArrange();
    }

    // real GridSplitters, for their look, cursor and focus; outside a Grid they resize nothing themselves
    private void MakeBars()
    {
        foreach (var bar in _bars) Children.Remove(bar);
        _bars.Clear();
        _places = _layout.Dividers(_size, Gap, 1);
        for (int i = 0; i < _places.Count; i++)
        {
            int n = i;
            var bar = new GridSplitter
            {
                HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                ResizeDirection = _places[i].Vertical ? GridResizeDirection.Columns : GridResizeDirection.Rows,
            };
            KeyboardNavigation.SetTabIndex(bar, 2 * i + 1);
            SetZIndex(bar, 1);   // over the tiles: a seamless divider reaches into them
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(bar, true);   // frameless: not the caption at the top
            bar.DragStarted += (_, _) => _beforeDrag = _layout.Save();
            bar.DragDelta += (_, e) => Nudge(n, Math.Round(_places[n].Vertical ? e.HorizontalChange : e.VerticalChange));
            bar.KeyDown += (s, e) => BarKey((GridSplitter)s, n, e);
            _bars.Add(bar);
            Children.Add(bar);
        }
    }

    private void BarKey(GridSplitter bar, int n, KeyEventArgs e)
    {
        bool v = _places[n].Vertical;
        if (e.Key == Key.Escape && bar.IsDragging) { _layout.Restore(_beforeDrag); bar.CancelDrag(); InvalidateMeasure(); InvalidateArrange(); }
        else if (e.Key == (v ? Key.Left : Key.Up)) Nudge(n, -10);
        else if (e.Key == (v ? Key.Right : Key.Down)) Nudge(n, 10);
        else return;
        e.Handled = true;
    }

    // from where the divider is laid out now, so two moves before the next layout don't add up twice
    private void Nudge(int n, double by)
    {
        var p = _places[n];
        _layout.Move(p, (p.Vertical ? p.Bounds.X : p.Bounds.Y) + by, _size, Gap, Scale, MinTile);
        InvalidateMeasure();
        InvalidateArrange();
    }

    private double Scale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    protected override Size MeasureOverride(Size available)
    {
        var size = new Size(double.IsInfinity(available.Width) ? 0 : available.Width, double.IsInfinity(available.Height) ? 0 : available.Height);
        var rects = _layout.Arrange(size, Gap, Scale);
        // the Layout changes just before Show, and the window can be laid out in between: only what both have
        for (int i = 0; i < Math.Min(_tiles.Count, rects.Length); i++)
            if (Children.Contains(_tiles[i])) _tiles[i].Measure(_tiles[i] == _only ? size : rects[i].Size);
        var places = _layout.Dividers(size, Gap, Scale);
        for (int i = 0; i < Math.Min(_bars.Count, places.Count); i++) _bars[i].Measure(Hit(places[i]).Size);
        return size;
    }

    protected override Size ArrangeOverride(Size final)
    {
        _size = final;
        var rects = _layout.Arrange(final, Gap, Scale);
        for (int i = 0; i < Math.Min(_tiles.Count, rects.Length); i++)
            if (Children.Contains(_tiles[i])) _tiles[i].Arrange(_tiles[i] == _only ? new Rect(final) : rects[i]);
        _places = _layout.Dividers(final, Gap, Scale);
        for (int i = 0; i < Math.Min(_bars.Count, _places.Count); i++)
        {
            _bars[i].ResizeDirection = _places[i].Vertical ? GridResizeDirection.Columns : GridResizeDirection.Rows;   // the cursor turns with the window
            _bars[i].Arrange(Hit(_places[i]));
        }
        return final;
    }
}
