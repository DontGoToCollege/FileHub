using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileHub.Core.Search;

namespace FileHub.UI.Tools;

/// <summary>Shows a <see cref="Treemap"/>'s picture with its names, and outlines the hovered and selected blocks (no element
/// per block: there are thousands).</summary>
public sealed class TreemapView : FrameworkElement
{
    private List<Treemap.Cell> _cells = new();
    private BitmapSource? _image;
    private Size _of;
    private Treemap.Cell? _hot, _selected;
    private readonly DrawingVisual _marks = new();   // apart from OnRender: a hover redraws two outlines, not every name

    public event Action<Treemap.Cell?>? Hovered;
    public event Action<Treemap.Cell>? Clicked;

    public TreemapView() { AddVisualChild(_marks); Cursor = Cursors.Hand; ClipToBounds = true; }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _marks;

    public void Show(List<Treemap.Cell> cells, BitmapSource? image, Size of)
    {
        _cells = cells; _image = image; _of = of; _hot = _selected = null;
        InvalidateVisual();
        DrawMarks();
    }

    public void Select(Treemap.Cell? cell) { _selected = cell; DrawMarks(); }
    public void Highlight(Treemap.Cell? cell) { _hot = cell; DrawMarks(); }

    // the picture stretches over the view until the one made for its new size arrives
    private Transform Fit() => new ScaleTransform(_of.Width > 0 ? ActualWidth / _of.Width : 1, _of.Height > 0 ? ActualHeight / _of.Height : 1);

    /// <summary>The deepest block under the point.</summary>
    public Treemap.Cell? CellAt(Point p)
    {
        var at = Fit().Inverse?.Transform(p) ?? p;
        return _cells.LastOrDefault(c => c.Rect.Contains(at));
    }

    private void DrawMarks()
    {
        using var dc = _marks.RenderOpen();
        dc.PushTransform(Fit());
        void Outline(Treemap.Cell? c, double width)
        {
            if (c == null) return;
            dc.DrawRectangle(null, new Pen(Brushes.Black, width + 2), c.Rect);
            dc.DrawRectangle(null, new Pen(Brushes.White, width), c.Rect);
        }
        if (_hot != _selected) Outline(_hot, 1);
        Outline(_selected, 2.5);
        dc.Pop();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));   // hit-testable everywhere
        if (_image == null) return;
        dc.DrawImage(_image, new Rect(0, 0, ActualWidth, ActualHeight));
        dc.PushTransform(Fit());
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var onFrame = TryFindResource("TextBrush") as Brush ?? Brushes.White;
        var shadow = new SolidColorBrush(Color.FromArgb(170, 0, 0, 0));
        void Write(string text, double x, double y, double width, Brush brush) => dc.DrawText(
            new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, 11, brush, dpi)
            { MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis }, new Point(x, y));
        void OnCushion(string text, Rect r, double y)
        {
            Write(text, r.X + 5, y + 1, r.Width - 8, shadow);
            Write(text, r.X + 4, y, r.Width - 8, Brushes.White);
        }
        foreach (var c in _cells)
        {
            var r = c.Rect;
            if (c.HasHeader) Write($"{c.Name}  {SizeRange.Format(c.Size)}", r.X + 4, r.Y + 1, r.Width - 8, onFrame);
            else if (!c.Expanded && r.Width >= 56 && r.Height >= 20)
            {
                OnCushion(c.Name, r, r.Y + 3);
                if (r.Height >= 38) OnCushion(SizeRange.Format(c.Size), r, r.Y + 18);
            }
        }
        dc.Pop();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info) { base.OnRenderSizeChanged(info); InvalidateVisual(); DrawMarks(); }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var c = CellAt(e.GetPosition(this));
        if (c == _hot) return;
        Highlight(c); Hovered?.Invoke(c);
    }

    protected override void OnMouseLeave(MouseEventArgs e) { Highlight(null); Hovered?.Invoke(null); }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { if (CellAt(e.GetPosition(this)) is { } c) Clicked?.Invoke(c); }
}
