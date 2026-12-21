namespace FileHub.UI.Controls;

/// <summary>
/// The media viewer's edge zones: the left and right ~15% of the stage show an arrow to step to the previous or next
/// file, and a press there dragged sideways slides the content (drag left = next, drag right = previous). Plain numbers
/// only, so the picture view (DIP) and the video host (physical pixels) share it and the self-test checks it.
/// </summary>
public sealed class EdgeSwipe
{
    /// <summary>The arrow's diameter, in DIP.</summary>
    public const double ArrowSize = 44;
    private const double Slop = 6, Rubber = 0.25;

    private double _w = 1, _h = 1, _s = 1;
    public double LeftEnd { get; private set; }
    public double RightStart { get; private set; }
    public double RightEnd { get; private set; }
    public double Bottom { get; private set; }

    /// <summary>The zones for a stage of <paramref name="w"/> × <paramref name="h"/> at <paramref name="s"/> units per DIP:
    /// each 15% of the width, 64-200 DIP (never over a third). <paramref name="reserveRight"/> and <paramref name="reserveBottom"/>
    /// are strips left to something else (uosc's volume slider, its timeline and buttons); the right zone widens to keep
    /// room for its arrow beside the strip.</summary>
    public EdgeSwipe Layout(double w, double h, double s, double reserveRight = 0, double reserveBottom = 0)
    {
        _w = Math.Max(1, w); _h = h; _s = s;
        double zone = Math.Min(Math.Clamp(w * 0.15, 64 * s, 200 * s), w / 3);
        LeftEnd = zone;
        RightEnd = w - reserveRight;
        RightStart = Math.Max(zone, Math.Min(w - zone, RightEnd - (ArrowSize + 16) * s));
        Bottom = h - reserveBottom;
        return this;
    }

    /// <summary>-1 left zone, +1 right zone, 0 neither.</summary>
    public int Zone(double x, double y) => y < 0 || y >= Bottom || x < 0 ? 0 : x < LeftEnd ? -1 : x >= RightStart && x < RightEnd ? 1 : 0;

    public double ArrowX(int dir) => dir < 0 ? LeftEnd / 2 : (RightStart + RightEnd) / 2;
    /// <summary>The stage's middle, or higher where a bottom strip is kept (the arrow stays clear of it).</summary>
    public double ArrowY => Math.Min(_h / 2, Bottom - (ArrowSize / 2 + 8) * _s);

    /// <summary>A click here presses that zone's arrow (its height and a little more, the zone's whole width).</summary>
    public bool OnArrow(int dir, double x, double y) => dir != 0 && Zone(x, y) == dir && Math.Abs(y - ArrowY) <= (ArrowSize / 2 + 16) * _s;

    // ------------------------------------------------------------------ the press and drag

    /// <summary>The zone the press started in (0: no press of ours).</summary>
    public int Pressed { get; private set; }
    /// <summary>Moved sideways past the slop: the content follows <see cref="Dx"/>.</summary>
    public bool Swiping { get; private set; }
    /// <summary>Moved up or down first: no swipe (a zoomed picture pans instead).</summary>
    public bool Vertical { get; private set; }
    public double Dx { get; private set; }
    private double _x0, _y0;
    private readonly Queue<(long ms, double x)> _trail = new();

    public void Down(int zone, double x, double y, long ms)
    {
        Pressed = zone; Swiping = Vertical = false; Dx = 0; _x0 = x; _y0 = y;
        _trail.Clear(); _trail.Enqueue((ms, x));
    }

    public void Cancel() { Pressed = 0; Swiping = false; }

    /// <summary>True while swiping (the content follows <see cref="Dx"/>).</summary>
    public bool Move(double x, double y, long ms)
    {
        if (Pressed == 0 || Vertical) return false;
        double dx = x - _x0, dy = y - _y0;
        if (!Swiping)
        {
            if (Math.Max(Math.Abs(dx), Math.Abs(dy)) < Slop * _s) return false;
            if (Math.Abs(dy) > Math.Abs(dx)) { Vertical = true; return false; }
            Swiping = true;
        }
        Dx = dx;
        _trail.Enqueue((ms, x));
        while (_trail.Count > 2 && ms - _trail.Peek().ms > 80) _trail.Dequeue();
        return true;
    }

    /// <summary>Where the content is drawn: with the mouse, or held back (a quarter) when there's no file that way.</summary>
    public double Follow(bool canGo) => canGo ? Dx : Dx * Rubber;
    /// <summary>The way the drag points: +1 next (dragged left), -1 previous (dragged right).</summary>
    public int Way => Dx < 0 ? 1 : -1;

    /// <summary>The release: +1 next, -1 previous, 0 back where it was. <paramref name="click"/>: pressed and let go without moving.</summary>
    public int Up(double x, double y, long ms, out bool click)
    {
        click = Pressed != 0 && !Swiping && !Vertical;
        double vx = 0;
        if (Swiping && _trail.Count >= 2 && ms - _trail.Last().ms <= 80)
        {
            var (t0, x0) = _trail.Peek();
            if (ms - t0 > 5) vx = (x - x0) * 1000.0 / (ms - t0);
        }
        int r = Swiping ? Decide(Dx, _w, vx, _s) : 0;
        Pressed = 0; Swiping = false;
        return r;
    }

    /// <summary>Past a fifth of the stage, or a quick flick (800 DIP/s, at least 24 DIP) the same way: dragged left = next (+1),
    /// right = previous (-1); else 0 (snap back).</summary>
    public static int Decide(double dx, double w, double vx, double s)
    {
        bool far = Math.Abs(dx) >= 0.2 * w;
        bool flick = Math.Abs(dx) >= 24 * s && Math.Abs(vx) >= 800 * s && Math.Sign(vx) == Math.Sign(dx);
        return far || flick ? (dx < 0 ? 1 : -1) : 0;
    }
}
