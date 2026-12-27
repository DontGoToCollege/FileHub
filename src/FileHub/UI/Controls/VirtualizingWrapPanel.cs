using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using FileHub.UI.Common;

namespace FileHub.UI.Controls;

/// <summary>
/// Uniform-size virtualizing wrap panel (icon / tile views). Only the visible rows are realized,
/// so folders with 100k items stay snappy in icon mode.
/// </summary>
public sealed class VirtualizingWrapPanel : VirtualizingPanel, IScrollInfo
{
    // inherited from the ListView (set there, not bound on the panel): a binding on a panel made from an ItemsPanelTemplate
    // attaches only after its first layout pass, so a new window measured at the 110 px defaults and made ~6x the tiles
    // (84 instead of 15 at Extra large), thrown away a moment later
    public static readonly DependencyProperty ItemWidthProperty = DependencyProperty.RegisterAttached(nameof(ItemWidth), typeof(double), typeof(VirtualizingWrapPanel),
        new FrameworkPropertyMetadata(110.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange | FrameworkPropertyMetadataOptions.Inherits));
    public static readonly DependencyProperty ItemHeightProperty = DependencyProperty.RegisterAttached(nameof(ItemHeight), typeof(double), typeof(VirtualizingWrapPanel),
        new FrameworkPropertyMetadata(110.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange | FrameworkPropertyMetadataOptions.Inherits));
    public static double GetItemWidth(DependencyObject d) => (double)d.GetValue(ItemWidthProperty);
    public static void SetItemWidth(DependencyObject d, double v) => d.SetValue(ItemWidthProperty, v);
    public static double GetItemHeight(DependencyObject d) => (double)d.GetValue(ItemHeightProperty);
    public static void SetItemHeight(DependencyObject d, double v) => d.SetValue(ItemHeightProperty, v);

    // Extra large: the tile follows the panel's width (Sizing.ExtraLarge), and the picture's shown size goes back to the
    // ListView for the tiles to inherit, so a resize scales the pictures already loaded
    public static readonly DependencyProperty FitWidthProperty = DependencyProperty.RegisterAttached("FitWidth", typeof(bool), typeof(VirtualizingWrapPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.Inherits));
    public static readonly DependencyProperty PictureSizeProperty = DependencyProperty.RegisterAttached("PictureSize", typeof(double), typeof(VirtualizingWrapPanel),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.Inherits));
    public static double GetPictureSize(DependencyObject d) => (double)d.GetValue(PictureSizeProperty);
    public static void SetPictureSize(DependencyObject d, double v) => d.SetValue(PictureSizeProperty, v);

    /// <summary>Raised after each measure: other tiles may be on screen now (FileListControl sharpens them).</summary>
    public static readonly RoutedEvent RealizedEvent = EventManager.RegisterRoutedEvent("Realized", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(VirtualizingWrapPanel));

    public double ItemWidth { get => (double)GetValue(ItemWidthProperty); set => SetValue(ItemWidthProperty, value); }
    /// <summary>Empty space left of the first column (the grid is centred).</summary>
    public double LeftMargin { get; private set; }
    public double ItemHeight { get => (double)GetValue(ItemHeightProperty); set => SetValue(ItemHeightProperty, value); }

    private Size _extent, _viewport;
    private Point _offset;
    private int _perRow = 1;
    private double _iw = 110, _ih = 110;   // the tile as laid out
    // the first item on screen (and how far into its row), kept there while resizing re-flows the rows; -1 once scrolled
    private int _anchor = -1;
    private double _anchorPart;

    /// <summary>A group header (FileListControl's grouped view) takes a full-width row of this height and starts a new row.</summary>
    public const double HeaderHeight = 32;

    // per-item position (top, and left within the grid; -1 = a header), rebuilt when the items, width or tile size change
    private double[] _top = [], _left = [];
    private bool _layoutDirty = true;
    private int _layoutCount = -1, _layoutPerRow;
    private double _layoutIw, _layoutIh, _layoutHeight;

    // ---------------------------------------------------------------- layout

    private ItemCollection? Items => ItemsControl.GetItemsOwner(this)?.Items;
    private int ItemCount => Items?.Count ?? 0;

    private void EnsureLayout(int count, int perRow, double iw, double ih)
    {
        if (!_layoutDirty && count == _layoutCount && perRow == _layoutPerRow && iw == _layoutIw && ih == _layoutIh) return;
        var items = Items;
        if (_top.Length < count) { _top = new double[count]; _left = new double[count]; }
        double y = 0; int col = 0;
        for (int i = 0; i < count; i++)
        {
            if (items![i] is GroupHeader)
            {
                if (col > 0) { y += ih; col = 0; }
                _top[i] = y; _left[i] = -1; y += HeaderHeight;
            }
            else
            {
                _top[i] = y; _left[i] = col * iw;
                if (++col == perRow) { col = 0; y += ih; }
            }
        }
        _layoutHeight = y + (col > 0 ? ih : 0);
        _layoutDirty = false; _layoutCount = count; _layoutPerRow = perRow; _layoutIw = iw; _layoutIh = ih;
    }

    /// <summary>The first index whose top is at or below y (binary search: tops never go up).</summary>
    private int FirstAtOrBelow(double y)
    {
        int lo = 0, hi = _layoutCount;
        while (lo < hi) { int mid = (lo + hi) >> 1; if (_top[mid] < y) lo = mid + 1; else hi = mid; }
        return lo;
    }

    public int RowStep(int i, int dir) => i < 0 || i >= _layoutCount ? -1 : RowStep(_top.AsSpan(0, _layoutCount), _left, i, dir);

    /// <summary>The item in the next row (dir +1) or the one before (-1), in the same column or else the row's last;
    /// headers are passed over. -1: there's no such row.</summary>
    public static int RowStep(ReadOnlySpan<double> top, ReadOnlySpan<double> left, int i, int dir)
    {
        int best = -1;
        for (int j = i + dir; j >= 0 && j < top.Length; j += dir)
        {
            if (top[j] == top[i] || left[j] < 0) { if (best >= 0) break; continue; }
            if (best >= 0 && top[j] != top[best]) break;
            if (best < 0 || Math.Abs(left[j] - left[i]) < Math.Abs(left[best] - left[i])) best = j;
        }
        return best;
    }

    private bool IsHeader(int i) => _left[i] < 0;

    protected override Size MeasureOverride(Size availableSize)
    {
        var children = InternalChildren; // forces generator hookup
        int count = ItemCount;
        double width = double.IsInfinity(availableSize.Width) ? Math.Max(ItemWidth, 800) : availableSize.Width;
        double iw = Math.Max(1, ItemWidth), ih = Math.Max(1, ItemHeight);
        if ((bool)GetValue(FitWidthProperty) && width > 0 && ItemsControl.GetItemsOwner(this) is { } owner)
        {
            var (tile, picture) = Sizing.ExtraLarge(width);
            iw = tile; ih = Math.Max(1, ih - Sizing.ExtraLargePicture + picture);
            if (GetPictureSize(owner) != picture) SetPictureSize(owner, picture);
        }
        _iw = iw; _ih = ih;
        _perRow = Math.Max(1, (int)(width / iw));
        bool reflow = !_layoutDirty && count == _layoutCount && (_perRow != _layoutPerRow || iw != _layoutIw || ih != _layoutIh) && _offset.Y > 0;
        if (reflow && _anchor < 0)
        {
            _anchor = Math.Max(0, FirstAtOrBelow(_offset.Y + 0.5) - 1);
            while (_anchor > 0 && _top[_anchor - 1] == _top[_anchor]) _anchor--;
            _anchorPart = Math.Clamp((_offset.Y - _top[_anchor]) / (IsHeader(_anchor) ? HeaderHeight : _layoutIh), 0, 1);
        }
        EnsureLayout(count, _perRow, iw, ih);
        bool moved = false;
        if (reflow && _anchor >= 0 && _anchor < count)
        {
            _offset.Y = Math.Max(0, _top[_anchor] + _anchorPart * (IsHeader(_anchor) ? HeaderHeight : ih));
            moved = true;
        }
        var extent = new Size(width, _layoutHeight);
        var viewport = new Size(width, double.IsInfinity(availableSize.Height) ? extent.Height : availableSize.Height);
        bool changed = moved || extent != _extent || viewport != _viewport;
        _extent = extent; _viewport = viewport;
        double maxY = Math.Max(0, _extent.Height - _viewport.Height);
        if (_offset.Y > maxY) { _offset.Y = maxY; changed = true; }
        if (changed) ScrollOwner?.InvalidateScrollInfo();

        if (count == 0)
        {
            if (children.Count > 0) { RemoveInternalChildRange(0, children.Count); }
            RaiseEvent(new RoutedEventArgs(RealizedEvent));
            return new Size(width, Math.Min(viewport.Height, extent.Height));
        }

        int first = Math.Min(count - 1, FirstAtOrBelow(_offset.Y - Math.Max(ih, HeaderHeight) + 0.5));
        int last = Math.Max(first, Math.Min(count - 1, FirstAtOrBelow(_offset.Y + _viewport.Height) - 1));

        var generator = ItemContainerGenerator;
        var startPos = generator.GeneratorPositionFromIndex(first);
        int childIndex = startPos.Offset == 0 ? startPos.Index : startPos.Index + 1;
        using (generator.StartAt(startPos, GeneratorDirection.Forward, true))
        {
            for (int i = first; i <= last; i++, childIndex++)
            {
                if (generator.GenerateNext(out bool newlyRealized) is not UIElement child) break;
                if (newlyRealized)
                {
                    if (childIndex >= children.Count) AddInternalChild(child); else InsertInternalChild(childIndex, child);
                    generator.PrepareItemContainer(child);
                }
                child.Measure(IsHeader(i) ? new Size(width, HeaderHeight) : new Size(iw, ih));
            }
        }
        CleanUp(first, last);
        RaiseEvent(new RoutedEventArgs(RealizedEvent));
        return new Size(width, Math.Min(viewport.Height, extent.Height));
    }

    private void CleanUp(int first, int last)
    {
        var generator = ItemContainerGenerator;
        for (int i = InternalChildren.Count - 1; i >= 0; i--)
        {
            var pos = new GeneratorPosition(i, 0);
            int idx = generator.IndexFromGeneratorPosition(pos);
            if (idx < first || idx > last)
            {
                generator.Remove(pos, 1);
                RemoveInternalChildRange(i, 1);
            }
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var generator = ItemContainerGenerator;
        double iw = _iw, ih = _ih;
        int perRow = Math.Max(1, (int)(finalSize.Width / iw));
        EnsureLayout(ItemCount, perRow, iw, ih);
        // the room a row doesn't use is split left and right, so the grid sits in the middle (owner's call, 0.3.90)
        LeftMargin = Math.Floor(Math.Max(0, finalSize.Width - perRow * iw) / 2);
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            int idx = generator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (idx < 0 || idx >= _layoutCount) continue;
            InternalChildren[i].Arrange(IsHeader(idx)
                ? new Rect(LeftMargin, _top[idx] - _offset.Y, Math.Max(iw, finalSize.Width - 2 * LeftMargin), HeaderHeight)
                : new Rect(LeftMargin + _left[idx], _top[idx] - _offset.Y, iw, ih));
        }
        return finalSize;
    }

    /// <summary>Indices of the tiles and headers a rectangle in content coordinates touches (drag-select).</summary>
    public IEnumerable<int> ItemsIn(Rect r)
    {
        double iw = _iw, ih = _ih;
        for (int i = FirstAtOrBelow(r.Top - Math.Max(ih, HeaderHeight)); i < _layoutCount && _top[i] < r.Bottom; i++)
        {
            var box = IsHeader(i) ? new Rect(LeftMargin, _top[i], Math.Max(iw, ActualWidth - 2 * LeftMargin), HeaderHeight) : new Rect(LeftMargin + _left[i], _top[i], iw, ih);
            if (box.IntersectsWith(r)) yield return i;
        }
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        _layoutDirty = true;
        _anchor = -1;
        switch (args.Action)
        {
            case System.Collections.Specialized.NotifyCollectionChangedAction.Remove:
            case System.Collections.Specialized.NotifyCollectionChangedAction.Replace:
            case System.Collections.Specialized.NotifyCollectionChangedAction.Move:
                if (args.Position.Index >= 0 && args.Position.Index < InternalChildren.Count)
                    RemoveInternalChildRange(args.Position.Index, Math.Min(args.ItemUICount, InternalChildren.Count - args.Position.Index));
                break;
            case System.Collections.Specialized.NotifyCollectionChangedAction.Reset:
                _offset.Y = 0;
                break;
        }
        InvalidateMeasure();
    }

    protected override void BringIndexIntoView(int index)
    {
        if (index < 0 || index >= _layoutCount) return;
        double top = _top[index], bottom = top + (IsHeader(index) ? HeaderHeight : _ih);
        if (top < _offset.Y) SetVerticalOffset(top);
        else if (bottom > _offset.Y + _viewport.Height) SetVerticalOffset(bottom - _viewport.Height);
        UpdateLayout();
    }

    // ---------------------------------------------------------------- IScrollInfo

    public ScrollViewer? ScrollOwner { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => _offset.X;
    public double VerticalOffset => _offset.Y;

    private double LineSize => Math.Max(24, _ih / 3);
    public void LineUp() => SetVerticalOffset(_offset.Y - LineSize);
    public void LineDown() => SetVerticalOffset(_offset.Y + LineSize);
    public void PageUp() => SetVerticalOffset(_offset.Y - _viewport.Height);
    public void PageDown() => SetVerticalOffset(_offset.Y + _viewport.Height);
    public void MouseWheelUp() => SetVerticalOffset(_offset.Y - Math.Max(48, _ih * 0.9));
    public void MouseWheelDown() => SetVerticalOffset(_offset.Y + Math.Max(48, _ih * 0.9));
    public void LineLeft() { }
    public void LineRight() { }
    public void PageLeft() { }
    public void PageRight() { }
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }
    public void SetHorizontalOffset(double offset) { }

    public void SetVerticalOffset(double offset)
    {
        double max = Math.Max(0, _extent.Height - _viewport.Height);
        offset = Math.Clamp(offset, 0, max);
        if (Math.Abs(offset - _offset.Y) < 0.01) return;
        _offset.Y = offset;
        _anchor = -1;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        if (visual == null) return rectangle;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            if (child == visual || (visual is DependencyObject d && child.IsAncestorOf(d)))
            {
                int idx = ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
                if (idx >= 0) BringIndexIntoView(idx);
                break;
            }
        }
        return rectangle;
    }
}
