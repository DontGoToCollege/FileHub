using System.Windows;

namespace FileHub.UI.Controls;

/// <summary>
/// The video's edge arrow (EdgeSwipe). WPF can't draw over mpv's window (airspace), so the arrow is a tiny see-through
/// window of its own (OverlayWindow: the mouse stays the video host's).
/// </summary>
internal sealed class EdgeArrowWindow : OverlayWindow
{
    private readonly System.Windows.Controls.Border _left = PictureView.EdgeArrow(-1), _right = PictureView.EdgeArrow(1);
    private int _dir;

    public EdgeArrowWindow(Window owner) : base(owner, EdgeSwipe.ArrowSize) => Content = new System.Windows.Controls.Grid { Children = { _left, _right } };

    /// <summary>The arrow shown (-1 left, +1 right, 0 none or fading out).</summary>
    public int Dir => _dir;

    /// <summary>That arrow, fading in, centred on (<paramref name="x"/>, <paramref name="y"/>) in screen pixels.</summary>
    public void ShowAt(int dir, int x, int y, double s)
    {
        int half = (int)Math.Round(EdgeSwipe.ArrowSize * s / 2);
        if (!IsVisible) Show();   // both arrows are see-through until the fade, so its first place never shows
        Place(x - half, y - half);
        if (dir == _dir) return;
        if (_dir != 0) { var old = _dir < 0 ? _left : _right; old.BeginAnimation(OpacityProperty, null); old.Opacity = 0; }
        _dir = dir;
        PictureView.Fade(dir < 0 ? _left : _right, true);
    }

    /// <summary>Fades out (<paramref name="now"/>: gone at once: the video hid, the window moved).</summary>
    public void Away(bool now = false)
    {
        if (Gone || _dir == 0 && !now) return;
        var a = _dir < 0 ? _left : _right; _dir = 0;
        if (now || !IsVisible) { _left.BeginAnimation(OpacityProperty, null); _right.BeginAnimation(OpacityProperty, null); _left.Opacity = _right.Opacity = 0; Hide(); return; }
        PictureView.Fade(a, false, () => { if (_dir == 0 && !Gone) Hide(); });
    }
}
