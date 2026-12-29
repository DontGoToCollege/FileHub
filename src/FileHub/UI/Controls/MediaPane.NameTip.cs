/// <summary>The bare viewer's file name (fullscreen, frameless Full window): shown at the top left while the mouse is near the top.</summary>
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileHub.UI.Controls;

public partial class MediaPane
{
    // The pointer is polled: the top of the stage is mpv's window, WPF's, or the frameless window's caption strip
    // (no client mouse messages there), and one look at the cursor covers all three.
    private DispatcherTimer? _tipTimer;
    private NameTipWindow? _tip;
    private Point? _tipPointer;   // test mode: --viewer pointer, as fractions of the stage

    private void WatchNameTip(bool on)
    {
        if (on) (_tipTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => NameTip(), Dispatcher)).Start();
        else { _tipTimer?.Stop(); HideNameTip(); }
    }

    private void HideNameTip() { if (_tip is { Gone: false, IsVisible: true } t) t.Hide(); }

    private void NameTip()
    {
        if (_current is not { IsVirtual: false } item || IsCropping || !StageHost.IsVisible || Window.GetWindow(this) is not { } w) { HideNameTip(); return; }
        double width = StageHost.ActualWidth, height = StageHost.ActualHeight;
        Point p;
        if (App.TestMode) { if (_tipPointer is not { } f) { HideNameTip(); return; } p = new Point(f.X * width, f.Y * height); }
        else
        {
            // another program's window, a menu or a dialog over the spot: no name (the see-through overlays don't count)
            if (!GetCursorPos(out var c) || GetAncestor(WindowFromPoint(c), 2 /* GA_ROOT */) != new System.Windows.Interop.WindowInteropHelper(w).Handle) { HideNameTip(); return; }
            p = StageHost.PointFromScreen(new Point(c.X, c.Y));
        }
        // a PDF's toolbar and a picture's own badge stay uncovered
        double top = IsPdfShown ? _pdf!.PageTop : _video == null && _view is { IsVisible: true } v ? v.BadgeBottom : 0;
        if (p.X < 0 || p.X >= width || p.Y < 0 || p.Y >= top + Math.Min(height * 0.15, 80)) { HideNameTip(); return; }
        if (_tip is not { Gone: false } || _tip.Owner != w) { if (_tip is { Gone: false }) _tip.Close(); _tip = new NameTipWindow(w); }
        _tip.ShowAt(item.Name, StageHost.PointToScreen(new Point(0, top)), Math.Max(0, width - 16));
    }

    private object? NameTipInfo() => _tip is { Gone: false, IsVisible: true } t ? t.Info(StageHost.PointToScreen(default)) : null;

    private sealed class NameTipWindow : OverlayWindow
    {
        private readonly TextBlock _text = new() { Foreground = Brushes.White, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly Border _box;
        private Point _at;

        public NameTipWindow(Window owner) : base(owner, 1)
        {
            Title = "Name tip";
            _box = new Border { Background = new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0)), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(8), Child = _text };
            Content = _box;
            SizeToContent = SizeToContent.WidthAndHeight;
        }

        public void ShowAt(string name, Point screen, double maxWidth)
        {
            _text.Text = name; _box.MaxWidth = maxWidth; _at = screen;
            if (!IsVisible) Show();
            Place((int)screen.X, (int)screen.Y);
        }

        public Dictionary<string, object?> Info(Point stage) => new()
        {
            ["text"] = _text.Text, ["x"] = (int)(_at.X - stage.X), ["y"] = (int)(_at.Y - stage.Y),
            ["width"] = (int)ActualWidth, ["maxWidth"] = (int)_box.MaxWidth,
        };
    }

    [StructLayout(LayoutKind.Sequential)] private struct CursorPoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out CursorPoint p);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(CursorPoint p);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
}
