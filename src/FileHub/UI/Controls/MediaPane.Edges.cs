using System.Globalization;
using System.Windows.Threading;

namespace FileHub.UI.Controls;

// The viewer's edge arrows and swipes (EdgeSwipe): what the picture view and the video host ask the pane, and their test hooks.
public partial class MediaPane
{
    /// <summary>There's a file to step to that way (+1 next, -1 previous): only then does that edge's arrow show.</summary>
    internal bool CanStep(int dir) => Neighbor?.Invoke(dir) != null;

    /// <summary>An edge arrow or swipe: previous/next, where the toolbar's and uosc's buttons go.</summary>
    internal void StepFromEdge(int dir) => VideoMessage?.Invoke(new[] { dir > 0 ? "next" : "prev" });

    /// <summary>For --viewer-state: the shown stage's arrows and swipe.</summary>
    private object? EdgeInfo() => IsVideoShown && _host is { IsVisible: true } h ? h.EdgeInfo() : _view is { IsVisible: true } v ? v.EdgeInfo() : null;

    /// <summary>--viewer pointer move|down|dbl|up|leave fx fy, and --viewer drag fx0 fy0 fx1 fy1 ms (fractions of the stage):
    /// the mouse over the video (posted to its window, as real input arrives) or the picture (its handlers), without the real mouse.</summary>
    public void TestPointer(string cmd, string[] a)
    {
        double F(int i) => double.Parse(a[i], CultureInfo.InvariantCulture);
        void At(string act, double fx, double fy)
        {
            if (IsPdfShown) _pdf!.TestPointer(act, fx, fy);
            else if (IsVideoShown && _host is { IsVisible: true } h) h.TestPointer(act, fx, fy);
            else _view?.TestPointer(act, fx, fy);
        }
        if (cmd == "pointer") { At(a[0], F(1), F(2)); return; }
        double x0 = F(0), y0 = F(1), x1 = F(2), y1 = F(3); int ms = (int)F(4), steps = Math.Max(2, ms / 15), n = 0;
        At("move", x0, y0); At("down", x0, y0);
        var t = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(Math.Max(1, ms / steps)) };
        t.Tick += (_, _) =>
        {
            double k = (double)++n / steps;
            At("move", x0 + (x1 - x0) * k, y0 + (y1 - y0) * k);
            if (n >= steps) { t.Stop(); At("up", x1, y1); }
        };
        t.Start();
    }
}
