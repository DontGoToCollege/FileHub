using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using FileHub.Core.Shell;

namespace FileHub.UI.Controls;

/// <summary>Crop mode over the viewer's stage, for a picture or a video's still frame: the frame fitted and dimmed outside
/// a rectangle with eight handles, its size in real pixels, and the bar with Save as copy, Save and Cancel.</summary>
public sealed class CropView : Grid
{
    private const double Grab = 12, Knob = 10;
    private readonly Canvas _stage = new() { ClipToBounds = true, Background = Brushes.Transparent, Margin = new Thickness(12, 12, 12, 0) };
    private readonly Image _img = new() { Stretch = Stretch.Fill };
    private readonly MatrixTransform _xf = new();
    private readonly System.Windows.Shapes.Path _dim = new() { Fill = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)) };
    private readonly Rectangle _frame = new() { Stroke = Brushes.White, StrokeThickness = 1.5 };
    private readonly Rectangle[] _knobs = new Rectangle[8];
    private readonly TextBlock _size = new() { Foreground = Brushes.White };
    private readonly Border _sizeBox;
    private readonly CheckBox _copy = new() { Content = "Save as copy", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 12, 0), Foreground = Brushes.White };
    private readonly Button _save = new() { Content = "Save", Padding = new Thickness(16, 4, 16, 4), Margin = new Thickness(0, 0, 6, 0) };
    private readonly Button _cancel = new() { Content = "Cancel", Padding = new Thickness(12, 4, 12, 4) };
    private readonly TextBlock _busy = new() { Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 4, 0), Visibility = Visibility.Collapsed };
    private readonly Button _turnLeft = TurnButton("Rotate left"), _turnRight = TurnButton("Rotate right");   // a video's only
    private readonly int _w, _h;   // the frame's own size
    private int _rot, _dw, _dh;   // its turn, and the size as shown
    private readonly bool _flipX, _flipY, _even, _copyOnly;
    private double _s = 1, _ox, _oy;
    private CropEdge? _held;
    private CropBox _start;
    private Point _from;

    /// <summary>The rectangle in pixels of the picture as shown.</summary>
    public CropBox Box { get; private set; }
    /// <summary>The same rectangle on the frame before its turn (for a video, which is cut first and turned after).</summary>
    public CropBox UnturnedBox => CropMath.Turned(Box, _dw, _dh, -_rot);
    public int Rot => _rot;
    public bool FlipX => _flipX;
    public bool FlipY => _flipY;
    /// <summary>Nothing cut off.</summary>
    public bool IsWhole => Box == Whole;
    private CropBox Whole => _even ? CropMath.Even(new(0, 0, _dw, _dh), _dw, _dh) : new(0, 0, _dw, _dh);
    public bool AsCopy => _copy.IsChecked == true;
    public bool Forced => _copyOnly;
    public bool Saving => _busy.Visibility == Visibility.Visible;

    public event Action? SaveRequested, CancelRequested;

    /// <param name="frame">What's drawn (any size); <paramref name="w"/>×<paramref name="h"/> are the real pixels, upright.</param>
    /// <param name="copyOnly">Why it can't be written back, or null.</param>
    public CropView(BitmapSource frame, int w, int h, int rot, bool flipX, bool flipY, string? copyOnly, bool saveAsCopy, bool even)
    {
        _w = w; _h = h; _rot = (rot % 360 + 360) % 360; _flipX = flipX; _flipY = flipY; _even = even;
        (_dw, _dh) = _rot % 180 == 0 ? (w, h) : (h, w);
        Box = Whole;
        Focusable = true; FocusVisualStyle = null;
        SetResourceReference(BackgroundProperty, "CardBackgroundBrush");
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(this, true);   // frameless: the top handles aren't the caption
        RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new() { Height = GridLength.Auto });

        _img.Source = frame; _img.Width = w; _img.Height = h; _img.RenderTransform = _xf;
        RenderOptions.SetBitmapScalingMode(_img, BitmapScalingMode.HighQuality);
        _stage.Children.Add(_img); _stage.Children.Add(_dim); _stage.Children.Add(_frame);
        for (int i = 0; i < 8; i++)
        {
            _knobs[i] = new Rectangle { Width = Knob, Height = Knob, Fill = Brushes.White, Stroke = Brushes.Black, StrokeThickness = 1 };
            _stage.Children.Add(_knobs[i]);
        }
        var dark = new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0)); dark.Freeze();
        _sizeBox = new Border { Background = dark, CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 2, 8, 2), Child = _size, IsHitTestVisible = false };
        _stage.Children.Add(_sizeBox);
        Children.Add(_stage);

        _copyOnly = copyOnly != null;
        _copy.IsChecked = _copyOnly || saveAsCopy;
        _copy.IsEnabled = copyOnly == null;
        _copy.ToolTip = copyOnly ?? "Keeps the original and saves the crop beside it";
        ToolTipService.SetShowOnDisabled(_copy, true);
        _save.SetResourceReference(StyleProperty, "AccentButton");
        _save.ToolTip = "Save (Enter)"; _cancel.ToolTip = "Cancel (Esc)";
        AutomationProperties.SetName(_save, "Save crop"); AutomationProperties.SetName(_cancel, "Cancel crop");
        Common.KeyDispatcher.SetTipKey(_save, "=Enter"); Common.KeyDispatcher.SetTipKey(_cancel, "=Esc"); Common.KeyDispatcher.SetTipKey(_copy, Common.KeyDispatcher.None);
        _save.Click += (_, _) => SaveRequested?.Invoke();
        _cancel.Click += (_, _) => CancelRequested?.Invoke();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { _copy, _save, _cancel, _busy } };
        if (even)   // a video: pictures are turned in the viewer
        {
            _turnLeft.RenderTransformOrigin = new Point(0.5, 0.5); _turnLeft.RenderTransform = new ScaleTransform(-1, 1);
            _turnLeft.Click += (_, _) => { Turn(-90); Focus(); };   // Enter still saves
            _turnRight.Click += (_, _) => { Turn(90); Focus(); };
            row.Children.Insert(0, _turnLeft); row.Children.Insert(1, _turnRight);
        }
        var bar = new Viewbox
        {
            Child = new Border { Background = dark, CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 6, 8, 6), Child = row },
            StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(8, 10, 8, 10), HorizontalAlignment = HorizontalAlignment.Center,
        };
        SetRow(bar, 1);
        Children.Add(bar);

        _stage.SizeChanged += (_, _) => Layout();
        _stage.MouseLeftButtonDown += (_, e) => { e.Handled = true; Focus(); if (Press(e.GetPosition(_stage))) _stage.CaptureMouse(); };
        _stage.MouseMove += (_, e) => Move(e.GetPosition(_stage));
        _stage.MouseLeftButtonUp += (_, e) => { e.Handled = true; _held = null; _stage.ReleaseMouseCapture(); };
        _stage.LostMouseCapture += (_, _) => _held = null;
        // nothing under it gets the wheel or a right click while cropping
        MouseWheel += (_, e) => e.Handled = true;
        ContextMenuOpening += (_, e) => e.Handled = true;
        MouseRightButtonUp += (_, e) => e.Handled = true;
    }

    private static Button TurnButton(string says)
    {
        var b = new Button { Content = "\uE7AD", FontFamily = new FontFamily("Segoe MDL2 Assets"), ToolTip = says, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0) };
        AutomationProperties.SetName(b, says);
        Common.KeyDispatcher.SetTipKey(b, Common.KeyDispatcher.None);
        return b;
    }

    /// <summary>A quarter turn (±90) of the frame; the rectangle stays over the same content.</summary>
    public void Turn(int by)
    {
        if (!_even || Saving) return;
        var turned = CropMath.Turned(Box, _dw, _dh, by);
        _rot = (_rot + by + 360) % 360;
        (_dw, _dh) = (_dh, _dw);
        _held = null;
        Box = CropMath.Even(turned, _dw, _dh);
        Layout();
    }

    private void Layout()
    {
        double aw = _stage.ActualWidth, ah = _stage.ActualHeight;
        if (aw <= 0 || ah <= 0) return;
        (_s, _ox, _oy) = CropMath.Fit(_dw, _dh, aw - Knob - 2, ah - Knob - 2, 32);   // room for the handles at the edges
        _ox += Knob / 2 + 1; _oy += Knob / 2 + 1;
        var m = Matrix.Identity;
        m.Translate(-_w / 2.0, -_h / 2.0);
        m.Scale(_flipX ? -1 : 1, _flipY ? -1 : 1);
        m.Rotate(_rot);
        m.Scale(_s, _s);
        m.Translate(_ox + _dw * _s / 2, _oy + _dh * _s / 2);
        _xf.Matrix = m;
        Draw();
    }

    private Rect OnScreen => new(_ox + Box.X * _s, _oy + Box.Y * _s, Box.W * _s, Box.H * _s);

    private void Draw()
    {
        var r = OnScreen;
        _dim.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(_ox, _oy, _dw * _s, _dh * _s)), new RectangleGeometry(r));
        Canvas.SetLeft(_frame, r.X); Canvas.SetTop(_frame, r.Y); _frame.Width = r.Width; _frame.Height = r.Height;
        int i = 0;
        foreach (var (x, y) in new[] { (r.Left, r.Top), (r.Left + r.Width / 2, r.Top), (r.Right, r.Top), (r.Right, r.Top + r.Height / 2),
                     (r.Right, r.Bottom), (r.Left + r.Width / 2, r.Bottom), (r.Left, r.Bottom), (r.Left, r.Top + r.Height / 2) })
        {
            Canvas.SetLeft(_knobs[i], x - Knob / 2); Canvas.SetTop(_knobs[i], y - Knob / 2); i++;
        }
        _size.Text = $"{Box.W} × {Box.H}";
        _sizeBox.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(_sizeBox, r.X + (r.Width - _sizeBox.DesiredSize.Width) / 2);
        Canvas.SetTop(_sizeBox, Math.Max(r.Y + 8, r.Bottom - _sizeBox.DesiredSize.Height - 10));
    }

    private CropEdge? HitAt(Point p) { var r = OnScreen; return CropMath.Hit(p.X, p.Y, r.Left, r.Top, r.Right, r.Bottom, Grab); }

    private bool Press(Point p)
    {
        if (Saving || HitAt(p) is not { } hit) return false;
        _held = hit; _start = Box; _from = p;
        return true;
    }

    private void Move(Point p)
    {
        if (_held is not { } held) { Cursor = CursorFor(Saving ? null : HitAt(p)); return; }
        SetBox(CropMath.Drag(_start, held, (int)Math.Round((p.X - _from.X) / _s), (int)Math.Round((p.Y - _from.Y) / _s), _dw, _dh,
            keep: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)));
    }

    public void SetBox(CropBox b)
    {
        int w = Math.Clamp(b.W, 1, _dw), h = Math.Clamp(b.H, 1, _dh);
        b = new(Math.Clamp(b.X, 0, _dw - w), Math.Clamp(b.Y, 0, _dh - h), w, h);
        Box = _even ? CropMath.Even(b, _dw, _dh) : b;
        Draw();
    }

    private static Cursor? CursorFor(CropEdge? e) => e switch
    {
        null => null,
        CropEdge.None => Cursors.SizeAll,
        CropEdge.Left or CropEdge.Right => Cursors.SizeWE,
        CropEdge.Top or CropEdge.Bottom => Cursors.SizeNS,
        CropEdge.Left | CropEdge.Top or CropEdge.Right | CropEdge.Bottom => Cursors.SizeNWSE,
        _ => Cursors.SizeNESW,
    };

    /// <summary>The save is running (<paramref name="text"/>), or (null) it failed and the rectangle is editable again.</summary>
    public void Busy(string? text)
    {
        _busy.Text = text ?? "";
        _busy.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        _save.IsEnabled = _cancel.IsEnabled = _turnLeft.IsEnabled = _turnRight.IsEnabled = text == null;
        _copy.IsEnabled = text == null && !_copyOnly;
    }

    /// <summary>--viewer crop drag: a press, move and release at fractions of the stage, through the mouse's own handlers.</summary>
    internal void TestDrag(double x0, double y0, double x1, double y1)
    {
        Point P(double x, double y) => new(x * _stage.ActualWidth, y * _stage.ActualHeight);
        if (!Press(P(x0, y0))) return;
        Move(P(x1, y1)); _held = null;
    }

    internal void TestCopy(bool on) { if (_copy.IsEnabled) _copy.IsChecked = on; }

    internal object Info() => new Dictionary<string, object?>
    {
        ["box"] = Box.ToString(), ["shown"] = $"{_dw}x{_dh}", ["rot"] = _rot, ["copy"] = AsCopy, ["copyEnabled"] = _copy.IsEnabled, ["tip"] = _copy.ToolTip,
        ["busy"] = Saving ? _busy.Text : null, ["onScreen"] = $"{OnScreen.X:0},{OnScreen.Y:0} {OnScreen.Width:0}x{OnScreen.Height:0} of {_stage.ActualWidth:0}x{_stage.ActualHeight:0}",
    };
}
