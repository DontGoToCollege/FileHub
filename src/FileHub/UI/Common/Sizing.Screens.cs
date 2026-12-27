using System.Windows;

namespace FileHub.UI.Common;

/// <summary>Fitting windows and pop-ups to any resolution and scaling: the pure rectangle math, and the screens the self-test runs it on.</summary>
public static partial class Sizing
{
    /// <summary>A screen the self-test tries: pixels, scaling, and where it sits on the desktop.</summary>
    public readonly record struct TestScreen(int Width, int Height, double Scale, int Left = 0, int Top = 0)
    {
        public Rect Bounds => new(Left, Top, Width, Height);
        /// <summary>The work area in pixels: the screen less a 40 DIP taskbar.</summary>
        public Rect Work => new(Left, Top, Width, Height - Math.Round(40 * Scale));
    }

    public static readonly TestScreen[] TestScreens =
    {
        new(1366, 768, 1), new(1366, 768, 1.25),
        new(1920, 1080, 1), new(1920, 1080, 1.25), new(1920, 1080, 1.5),
        new(1920, 1200, 1.25),
        new(2560, 1440, 1), new(2560, 1440, 1.25), new(2560, 1440, 1.5),
        new(3840, 2160, 1.5), new(3840, 2160, 2), new(3840, 2160, 2.5),
        new(3440, 1440, 1), new(1080, 1920, 1),
    };

    /// <summary>Two monitors with different scaling side by side: the laptop, and a bigger screen to its right.</summary>
    public static readonly TestScreen[] TestPair = { new(1920, 1200, 1.25), new(2560, 1440, 1, 1920) };

    /// <summary>A resizable window's invisible border, in DIPs: that much may hang off the sides and bottom of the work area.</summary>
    public const double Frame = 8;

    public static Rect WithFrame(Rect work, double frame) => new(work.X - frame, work.Y, work.Width + 2 * frame, work.Height + frame);

    /// <summary>Where something <paramref name="size"/> long goes to stay between from and to; at from when it doesn't fit
    /// (Math.Clamp throws there).</summary>
    public static double Keep(double at, double size, double from, double to) => Math.Max(from, Math.Min(at, to - size));

    /// <summary>The window no larger than the work area, and fully on it (same units for both).</summary>
    public static Rect Fit(Rect window, Rect work)
    {
        double w = Math.Min(window.Width, work.Width), h = Math.Min(window.Height, work.Height);
        return new Rect(Keep(window.X, w, work.Left, work.Right), Keep(window.Y, h, work.Top, work.Bottom), w, h);
    }

    /// <summary>Where a saved window goes, in pixels. It was saved in the DIPs of the monitor it was on (WPF's Left and
    /// Width), so that monitor is the one it lands most on at its own scaling; when it's gone, centred on the first. Each
    /// window already open moves it 30 DIP down and right, while that stays on the screen.</summary>
    public static (Rect Px, double Scale) Restore(Rect saved, int open, IReadOnlyList<(Rect Bounds, Rect Work, double Scale)> monitors)
    {
        var best = monitors[0];
        double most = 0;
        foreach (var m in monitors)
        {
            var at = Scaled(saved, m.Scale);
            var on = Rect.Intersect(at, m.Bounds);
            double share = on.IsEmpty ? 0 : on.Width * on.Height / (at.Width * at.Height);
            if (share > most) (best, most) = (m, share);
        }
        var work = WithFrame(best.Work, Frame * best.Scale);
        var px = Scaled(saved, best.Scale);
        if (most == 0) px.Location = new Point(best.Work.X + (best.Work.Width - px.Width) / 2, best.Work.Y + (best.Work.Height - px.Height) / 2);
        var moved = Rect.Offset(px, 30 * open * best.Scale, 30 * open * best.Scale);
        return (Fit(work.Contains(moved) ? moved : px, work), best.Scale);
    }

    private static Rect Scaled(Rect r, double s) => new(r.X * s, r.Y * s, r.Width * s, r.Height * s);
}
