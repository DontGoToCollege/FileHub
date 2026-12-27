/// <summary>Self-checks of fitting windows to screens: every window's default size on every real screen, saved places on two monitors of different scaling, pop-ups larger than the screen.</summary>
using System.Windows;
using FileHub.UI.Common;

namespace FileHub.Core;

public static partial class SelfTest
{
    private static void ScreenSizingChecks()
    {
        // default width, height, min width, min height (DIPs) of every sized window
        var windows = new (double W, double H, double MinW, double MinH)[]
        {
            (1180, 760, 640, 400), (1280, 820, 800, 500), (1100, 760, 500, 360), (1000, 700, 640, 400), (900, 680, 560, 360), (880, 660, 600, 300),
            (860, 600, 640, 360), (820, 640, 560, 360), (820, 620, 0, 0), (760, 640, 520, 420), (720, 900, 0, 0), (700, 400, 700, 0), (660, 720, 460, 380),
            (680, 620, 0, 0), (600, 520, 480, 420), (460, 820, 0, 0),
        };
        string Screens(Func<Sizing.TestScreen, bool> ok) => string.Join(" ", Sizing.TestScreens.Where(s => !ok(s)).Select(s => $"{s.Width}x{s.Height}@{s.Scale}"));

        Eq("screens no window opens larger than the work area or off it", () => Screens(s =>
        {
            var work = new Rect(0, 0, s.Work.Width / s.Scale, s.Work.Height / s.Scale);
            var room = Rect.Inflate(work, 0.01, 0.01);   // 1366 / 1.25 isn't exact
            return windows.All(w => new[] { -5000.0, 0, 300, 5000 }.All(at => room.Contains(Sizing.Fit(new Rect(at, at, w.W, w.H), work))));
        }), "");
        Eq("screens window minimums fit a 1024 x 574 work area", () => windows.All(w => w.MinW <= 1024 && w.MinH <= 574), true);
        Eq("screens a window that fits keeps its place", () => Sizing.Fit(new Rect(10, 20, 300, 200), new Rect(0, 0, 1000, 700)), new Rect(10, 20, 300, 200));
        Eq("screens popup larger than the screen starts at its edge", () => Sizing.Keep(500, 2000, 8, 1000), 8.0);

        var two = Sizing.TestPair.Select(s => (s.Bounds, s.Work, s.Scale)).ToList();
        // saved as WPF reports it: the DIPs of the monitor the window was on
        Eq("screens saved place on the scaled monitor", () => Sizing.Restore(new Rect(100, 80, 800, 500), 0, two).Px, new Rect(125, 100, 1000, 625));
        Eq("screens saved place on the other monitor", () => Sizing.Restore(new Rect(2100, 80, 800, 500), 0, two).Px, new Rect(2100, 80, 800, 500));
        Eq("screens second window moves over", () => Sizing.Restore(new Rect(2100, 80, 800, 500), 2, two).Px, new Rect(2160, 140, 800, 500));
        Eq("screens a snapped window's hidden border stays", () => Sizing.Restore(new Rect(-7, 0, 700, 500), 0, two).Px.X, -8.75);
        Eq("screens gone monitor centres on the first", () => Sizing.Restore(new Rect(9000, 9000, 800, 500), 0, two).Px, new Rect(460, 262.5, 1000, 625));
        Eq("screens saved place too big for every screen", () => Screens(s =>
        {
            var one = new[] { (s.Bounds, s.Work, s.Scale) };
            var px = Sizing.Restore(new Rect(-50, -50, 4000, 3000), 1, one).Px;
            return Sizing.WithFrame(s.Work, Sizing.Frame * s.Scale).Contains(px);
        }), "");
    }
}
