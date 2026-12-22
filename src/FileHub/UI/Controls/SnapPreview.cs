/// <summary>The snap drag's see-through drop shape: where the dragged tile would land (strong) and where its folder or the swapped tile would go (faint). It fades in and jumps, never animating its size.</summary>
using System.Windows;
using System.Windows.Controls;

namespace FileHub.UI.Controls;

internal sealed class SnapPreview : OverlayWindow
{
    private readonly Canvas _canvas = new() { Opacity = 0 };
    private readonly Grid _strong = Shape(0.45, 3), _faint = Shape(0.15, 1);
    private bool _on;

    public SnapPreview(Window owner) : base(owner, 1)
    {
        _canvas.Children.Add(_faint); _canvas.Children.Add(_strong);
        Content = _canvas;
    }

    /// <summary>The shape is up (not hidden or fading out).</summary>
    public bool On => _on;

    private static Grid Shape(double opacity, double line)
    {
        var fill = new Border { Opacity = opacity };
        fill.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        var edge = new Border { BorderThickness = new Thickness(line) };
        edge.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        return new Grid { Children = { fill, edge } };
    }

    /// <summary>Over <paramref name="area"/> (screen pixels), with the two shapes at places in it (DIP).</summary>
    public void ShowAt(Rect area, Rect strong, Rect faint)
    {
        static void Put(FrameworkElement e, Rect r) { Canvas.SetLeft(e, r.X); Canvas.SetTop(e, r.Y); e.Width = r.Width; e.Height = r.Height; }
        Put(_strong, strong); Put(_faint, faint);
        if (!IsVisible) Show();
        // twice: the first move onto a monitor with another scale lets WPF resize it
        for (int i = 0; i < 2; i++) Place((int)area.X, (int)area.Y, (int)area.Width, (int)area.Height);
        if (!_on) { _on = true; PictureView.Fade(_canvas, true); }
    }

    public void Away()
    {
        if (Gone || !_on) return;
        _on = false;
        _canvas.BeginAnimation(OpacityProperty, null); _canvas.Opacity = 0;
        Hide();
    }
}
