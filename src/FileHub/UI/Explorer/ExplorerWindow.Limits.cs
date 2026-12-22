/// <summary>The Explorer window's limits while tiled: one tile with sound, videos paused when they drop frames, and the seams the mouse finds with no lines drawn.</summary>
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Platform;
using FileHub.UI.Controls;

namespace FileHub.UI.Explorer;

public partial class ExplorerWindow
{
    private DispatcherTimer? _watch;   // runs while tiled only
    private DropGuard _drops = new();
    private readonly Stopwatch _since = new();

    private void WatchTiles(bool on)
    {
        _watch?.Stop(); _watch = null;
        if (!on) return;
        _drops = new(); _since.Restart();
        _watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _watch.Tick += (_, _) => CheckTiles();
        _watch.Start();
    }

    /// <summary>A tile is to be heard: every other one goes quiet.</summary>
    internal void TakeSound(MediaPane m)
    {
        foreach (var t in _shown) if (t.Pane.Media != m) t.Pane.Media.Silence();
    }

    private void CheckTiles()
    {
        if (!_tiled) return;
        var panes = _shown.Select(t => t.Pane.Media).ToList();
        // should two ever be heard anyway (a change mpv reported too late to tell whose it was), the latest keeps it
        var heard = panes.Select(m => (m.Sounding, m.SoundAt)).ToList();
        if (heard.Count(h => h.Sounding) > 1) TakeSound(panes[TileRules.KeepSound(heard)]);

        double seconds = _since.Elapsed.TotalSeconds; _since.Restart();
        // minimized: nobody's watching, and drops there say nothing
        var playing = panes.Where(m => m.Player != null && WindowState != WindowState.Minimized).Select(m => ((object)m, m.DroppedFrames, m.PlayingVideo, m.UsedAt)).ToList();
        if (_drops.Tick(playing, seconds) is MediaPane slow)
        {
            Log.Info($"Snap: the videos drop frames, pausing {slow.TileFile}");
            slow.PauseForDrops();
        }
    }

    /// <summary>The point (screen pixels) is where two tiles meet with no line between them.</summary>
    internal bool OnSeam(Point screen) => _tiled && Tiles.Seamless && PresentationSource.FromVisual(Tiles) != null && Tiles.OnSeam(Tiles.PointFromScreen(screen));

    /// <summary>--window-command hit=x,y (window DIPs): what the real mouse would find there: the window under the point (a
    /// video's, or FileHub's), Windows' hit-test answer for FileHub's window (caption moves it) and the WPF element.</summary>
    private void TestHit(double x, double y)
    {
        var at = PointToScreen(new Point(x, y));
        var hwnd = new WindowInteropHelper(this).Handle;
        var under = WindowFromPoint(new POINT { X = (int)at.X, Y = (int)at.Y });
        var name = new System.Text.StringBuilder(64); GetClassNameW(under, name, 64);
        long hit = SendMessageW(hwnd, 0x0084, IntPtr.Zero, (IntPtr)(((int)at.Y << 16) | ((int)at.X & 0xFFFF)));
        var path = new List<string>();
        for (var v = InputHitTest(new Point(x, y)) as DependencyObject; v != null && path.Count < 40; v = v is Visual ? VisualTreeHelper.GetParent(v) : LogicalTreeHelper.GetParent(v))
            if (v is FrameworkElement f && (f.Name.Length > 0 || v is System.Windows.Controls.GridSplitter or System.Windows.Controls.Button or ExplorerPane or MediaPane)) path.Add($"{v.GetType().Name} {f.Name}".Trim());
        Log.Info($"Test hit {x},{y}: window={(under == hwnd ? "FileHub" : name.ToString())} nchittest={hit} element={string.Join(" < ", path.Take(4))}");
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr h, System.Text.StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern long SendMessageW(IntPtr h, int msg, IntPtr w, IntPtr l);
}
