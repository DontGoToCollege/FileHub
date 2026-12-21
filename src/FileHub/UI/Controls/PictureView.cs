using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileHub.Core.Settings;
using FileHub.Core.Shell;

namespace FileHub.UI.Controls;

/// <summary>
/// The media pane's picture: one Image laid out at the picture's true upright size (Stretch Fill) under a MatrixTransform
/// for zoom, pan and rotate, so a sharper decode swaps in without changing the maths. Overlays: zoom %, a badge
/// (Animated, RAW preview), an info panel, the error state, the sleeping drive's View button and the HUD's toolbar.
/// </summary>
public sealed class PictureView : Grid
{
    private readonly Canvas _stage = new() { ClipToBounds = true, Background = Brushes.Transparent };
    private readonly Image _img = new() { Stretch = Stretch.Fill };
    private readonly MatrixTransform _xf = new();
    private readonly TextBlock _zoomText = new() { Foreground = Brushes.White };
    private readonly Border _zoomBox, _badgeBox, _infoBox, _errorBox;
    private readonly Viewbox _bar;
    private readonly Button _fullBtn;
    private readonly TextBlock _badgeText = new() { Foreground = Brushes.White };
    private readonly StackPanel _infoPanel = new();
    private readonly TextBlock _errorText = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 0, 12) };
    private readonly Button _viewBtn = new() { Content = "View", Padding = new Thickness(18, 6, 18, 6), Margin = new Thickness(0, 0, 0, 24), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer _quality, _zoomHide;

    public event Action? NeedFull, OpenWithRequested, ShowInFolderRequested, CopyRequested, ViewRequested, ActionRequested;
    /// <summary>A toolbar button for the window: prev, next, fullscreen, back.</summary>
    public event Action<string>? ToolRequested;
    private readonly Button _actionBtn = new() { Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(12, 4, 12, 4), Visibility = Visibility.Collapsed };

    // true upright size (layout coordinates), the decoded bitmap's long side, zoom (DIP per true px), centre, rotation
    private double _w = 1, _h = 1;
    private int _decodedLong;
    private double _scale = 1;
    private Point _center;
    private int _rot;
    private double _fx = 1, _fy = 1;   // flips, in the picture's own axes (so rotate keeps turning the way it says)
    private bool _fit = true;
    private PictureZoom _mode = AppSettings.Current.Viewer.PictureZoom;   // the Hub's choice; Fit (0) goes back to fit-if-larger
    /// <summary>placeholder, sharp, full, error, asleep or none (for --viewer-state).</summary>
    public string Kind { get; private set; } = "none";
    public bool FullAsked { get; private set; }
    public int Frames { get; private set; }
    public string? Error { get; private set; }
    public (int w, int h) TrueSize => Kind is "sharp" or "full" ? ((int)_w, (int)_h) : (0, 0);
    public (int w, int h) DecodedSize => _img.Source is BitmapSource b ? (b.PixelWidth, b.PixelHeight) : (0, 0);
    public BitmapSource? Source => _img.Source as BitmapSource;
    public bool HasPicture => Kind is "placeholder" or "sharp" or "full" or "asleep";
    public double ZoomPercent => _scale * Dpi * 100;
    public int Rotation => _rot;
    public bool InfoShown => _infoBox.Visibility == Visibility.Visible;

    public PictureView()
    {
        Focusable = false;
        SetResourceReference(BackgroundProperty, "CardBackgroundBrush");
        _img.RenderTransform = _xf;
        RenderOptions.SetBitmapScalingMode(_img, BitmapScalingMode.HighQuality);
        _stage.Children.Add(_img);
        Children.Add(_stage);
        var dark = new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)); dark.Freeze();
        _zoomBox = new Border { Background = dark, CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(8), Child = _zoomText,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        _badgeBox = new Border { Background = dark, CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(8), Child = _badgeText,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        _infoBox = new Border { Background = dark, CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(8), MaxWidth = 360,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed,
            Child = new ScrollViewer { Content = _infoPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false } };
        System.Windows.Documents.TextElement.SetForeground(_infoBox, Brushes.White);
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(_infoBox, true);   // frameless: its top isn't the caption
        var openWith = new Button { Content = "Open with…", Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(12, 4, 12, 4) };
        var showIn = new Button { Content = "Show in folder", Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(12, 4, 12, 4) };
        openWith.Click += (_, _) => OpenWithRequested?.Invoke();
        showIn.Click += (_, _) => ShowInFolderRequested?.Invoke();
        _actionBtn.SetResourceReference(StyleProperty, "AccentButton");
        _actionBtn.Click += (_, _) => ActionRequested?.Invoke();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Children = { _actionBtn, openWith, showIn } };
        _errorBox = new Border { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16), MaxWidth = 420, Visibility = Visibility.Collapsed,
            Child = new StackPanel { Children = { _errorText, buttons } } };
        _viewBtn.SetResourceReference(StyleProperty, "AccentButton");
        _viewBtn.Click += (_, _) => ViewRequested?.Invoke();
        // the HUD's toolbar, after GlassHouse's: Full window and fullscreen only (Split's header has its own buttons)
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        Button Tool(string glyph, string label, string? key, Action click, Transform? turn = null)
        {
            var b = new Button { Content = turn == null ? glyph : new TextBlock { Text = glyph, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = turn },
                Foreground = Brushes.White, Focusable = false, ToolTip = label };
            b.SetResourceReference(StyleProperty, "IconButton");
            AutomationProperties.SetName(b, label);
            // read at opening: the key may have been changed in the Hub, the label by SetFullscreen
            b.ToolTipOpening += (_, _) => b.ToolTip = key != null && Shortcuts.Get(key) is { Length: > 0 } k ? $"{AutomationProperties.GetName(b)} ({KeyText(k)})" : AutomationProperties.GetName(b);
            b.Click += (_, _) => click();
            tools.Children.Add(b);
            return b;
        }
        var line = new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)); line.Freeze();
        void Gap() => tools.Children.Add(new Border { Width = 1, Margin = new Thickness(4, 7, 4, 7), Background = line });
        Tool("\uE76B", "Previous file", "viewerprev", () => ToolRequested?.Invoke("prev"));
        Tool("\uE76C", "Next file", "viewernext", () => ToolRequested?.Invoke("next"));
        Gap();
        Tool("\uE71F", "Zoom out", "viewerzoomout", () => ZoomBy(1 / 1.2));
        Tool("\uE8A3", "Zoom in", "viewerzoomin", () => ZoomBy(1.2));
        Tool("\uE9A6", "Fit the picture", "viewerfit", Fit);
        Tool("", "Picture at 100%", "viewer100", Actual).Content = new TextBlock { Text = "1:1", FontFamily = new FontFamily("Segoe UI"), FontSize = 12, FontWeight = FontWeights.SemiBold };
        Gap();
        Tool("\uE7AD", "Rotate left", "viewerrotateleft", () => Rotate(-1), new ScaleTransform(-1, 1));
        Tool("\uE7AD", "Rotate right", "viewerrotate", () => Rotate(1));
        Tool("\uE8AB", "Flip horizontally", "viewerfliph", () => Flip(true));
        Tool("\uE8AB", "Flip vertically", "viewerflipv", () => Flip(false), new RotateTransform(90));
        Gap();
        Tool("\uE946", "Picture info", "viewerinfo", ToggleInfo);
        Tool("\uE8C8", "Copy image", "viewercopy", () => CopyRequested?.Invoke());
        Tool("\uE7AC", "Open with…", null, () => OpenWithRequested?.Invoke());
        Tool("\uE838", "Show in folder", null, () => ShowInFolderRequested?.Invoke());
        Gap();
        _fullBtn = Tool("\uE740", "Fullscreen", "viewerfullscreen", () => ToolRequested?.Invoke("fullscreen"));
        Tool("\uE72B", "Back to files", "viewerleave", () => ToolRequested?.Invoke("back"));
        var bar = new Border { Background = dark, CornerRadius = new CornerRadius(6), Padding = new Thickness(4), Child = tools };
        bar.Resources["HoverBrush"] = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));   // IconButton's hover, made for the dark bar
        bar.Resources["PressedBrush"] = new SolidColorBrush(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF));
        // shrinks to fit a narrow window, never grows
        _bar = new Viewbox { Child = bar, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(12), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Collapsed };
        Children.Add(_badgeBox); Children.Add(_zoomBox); Children.Add(_infoBox); Children.Add(_errorBox); Children.Add(_viewBtn); Children.Add(_bar);

        _quality = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _quality.Tick += (_, _) => { if (_animating || _dragging) return; _quality.Stop(); RenderOptions.SetBitmapScalingMode(_img, BitmapScalingMode.HighQuality); };
        _zoomHide = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        _zoomHide.Tick += (_, _) => { _zoomHide.Stop(); _zoomBox.Visibility = Visibility.Collapsed; };

        _stage.SizeChanged += (_, _) => { if (_fit) Refit(); else { Constrain(); Apply(); } };
        _stage.MouseWheel += OnWheel;
        _stage.MouseLeftButtonDown += OnDown;
        _stage.MouseMove += OnMove;
        _stage.MouseLeftButtonUp += OnUp;
        _stage.LostMouseCapture += (_, _) => _dragging = false;
        var menu = new ContextMenu();
        void Item(string header, Action a) { var mi = new MenuItem { Header = header }; mi.Click += (_, _) => a(); menu.Items.Add(mi); }
        Item("Copy image", () => CopyRequested?.Invoke());
        Item("Open with…", () => OpenWithRequested?.Invoke());
        Item("Show in folder", () => ShowInFolderRequested?.Invoke());
        menu.Items.Add(new Separator());
        Item("Rotate right", () => Rotate(1));
        Item("Rotate left", () => Rotate(-1));
        _stage.ContextMenuOpening += (_, e) => { if (!HasPicture) e.Handled = true; };
        _stage.ContextMenu = menu;
    }

    private double Dpi => VisualTreeHelper.GetDpi(this).DpiScaleX;

    private static string KeyText(string k) => k.Replace("OemPlus", "+").Replace("OemMinus", "-").Replace("OemQuotes", "'").Replace("Oem1", ";");

    /// <summary>Black behind the picture in fullscreen, the theme otherwise.</summary>
    public void SetFullscreen(bool on)
    {
        if (on) Background = Brushes.Black; else SetResourceReference(BackgroundProperty, "CardBackgroundBrush");
        _fullBtn.Content = on ? "\uE73F" : "\uE740";
        AutomationProperties.SetName(_fullBtn, on ? "Leave fullscreen" : "Fullscreen");
    }

    // ------------------------------------------------------------------ what's shown

    /// <summary>The stored thumbnail, stretched to fit, while the sharp decode runs (or for good: RAW, a sleeping drive).</summary>
    public void ShowPlaceholder(BitmapSource? thumb, string? badge, bool asleep, string button = "View")
    {
        _img.Source = thumb;
        _w = Math.Max(1, thumb?.PixelWidth ?? 1); _h = Math.Max(1, thumb?.PixelHeight ?? 1); _decodedLong = 0;
        _rot = 0; _fx = _fy = 1; _fit = true; _mode = AppSettings.Current.Viewer.PictureZoom; FullAsked = false; Frames = 0; Error = null;
        Kind = asleep ? "asleep" : thumb != null ? "placeholder" : "none";
        _errorBox.Visibility = Visibility.Collapsed;
        _viewBtn.Content = button; _viewBtn.IsEnabled = true;
        _viewBtn.Visibility = asleep ? Visibility.Visible : Visibility.Collapsed;
        SetBadge(badge);
        _img.Width = _w; _img.Height = _h;
        Refit();
    }

    /// <summary>The sleeping drive's View button while the wake runs.</summary>
    public void Waking() { _viewBtn.Content = "Waking the drive…"; _viewBtn.IsEnabled = false; }

    /// <summary>A screen-fit decode (or its error). The geometry on screen stays as it was when the size known changes.</summary>
    public void ShowSharp(DecodedPicture d)
    {
        if (d.Image == null) { ShowError(d.Error ?? "unknown error"); return; }
        _viewBtn.Visibility = Visibility.Collapsed; _errorBox.Visibility = Visibility.Collapsed;
        double ratio = _w / d.Width;
        _img.Source = d.Image;
        _w = d.Width; _h = d.Height; _decodedLong = Math.Max(d.Image.PixelWidth, d.Image.PixelHeight);
        _img.Width = _w; _img.Height = _h;
        Kind = "sharp"; Frames = d.Frames;
        SetBadge(d.Frames > 1 ? "Animated" : null);
        RebuildInfo();
        if (_fit) Refit(); else { _scale *= ratio; Constrain(); Apply(); }
    }

    /// <summary>The full-resolution decode, swapped in under the same layout.</summary>
    public void SwapFull(BitmapSource full)
    {
        _img.Source = full; _decodedLong = Math.Max(full.PixelWidth, full.PixelHeight); Kind = "full";
    }

    /// <summary>The error state: "Can't open this file (reason)" or <paramref name="text"/>, with an extra button (Install, Retry) when <paramref name="action"/> is given.</summary>
    public void ShowError(string reason, string? action = null, string? text = null)
    {
        _img.Source = null; Kind = "error"; Error = reason;
        _errorText.Text = text ?? $"Can't open this file ({reason})";
        _actionBtn.Content = action; _actionBtn.Visibility = action == null ? Visibility.Collapsed : Visibility.Visible;
        _errorBox.Visibility = Visibility.Visible; _viewBtn.Visibility = Visibility.Collapsed;
        SetBadge(null); _zoomBox.Visibility = Visibility.Collapsed;
    }

    /// <summary>Drops the bitmap (viewer closed, or not a picture).</summary>
    public void Clear()
    {
        StopAnimation();
        _img.Source = null; Kind = "none"; Error = null; Frames = 0; FullAsked = false;
        _errorBox.Visibility = Visibility.Collapsed; _viewBtn.Visibility = Visibility.Collapsed; SetBadge(null);
    }

    private void SetBadge(string? text)
    {
        _badgeText.Text = text ?? "";
        _badgeBox.Visibility = text == null || !_hud ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool _hud = true;
    /// <summary>The HUD (H): off hides the badge, the zoom readout and the toolbar (<paramref name="full"/>: Full window or fullscreen,
    /// showing a picture). The info panel isn't part of it: only I shows it (owner's call 2026-12-20).</summary>
    public void SetHud(bool on, bool full)
    {
        _hud = on;
        bool bar = on && full;
        _bar.Visibility = bar ? Visibility.Visible : Visibility.Collapsed;
        _viewBtn.Margin = new Thickness(0, 0, 0, bar ? 72 : 24);   // the sleeping drive's View button sits above the toolbar
        _badgeBox.Visibility = on && _badgeText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!on) _zoomBox.Visibility = Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ info overlay

    private string _infoName = "";
    private IReadOnlyList<KeyValuePair<string, string>> _info = Array.Empty<KeyValuePair<string, string>>();

    public void SetInfo(string name, IReadOnlyList<KeyValuePair<string, string>> props) { _infoName = name; _info = props; RebuildInfo(); }
    public void ToggleInfo() => _infoBox.Visibility = InfoShown ? Visibility.Collapsed : Visibility.Visible;

    private void RebuildInfo()
    {
        _infoPanel.Children.Clear();
        _infoPanel.Children.Add(new TextBlock { Text = _infoName, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
        void Line(string k, string v) => _infoPanel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 1, 0, 1),
            Inlines = { new System.Windows.Documents.Run(k + "  ") { Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)) }, new System.Windows.Documents.Run(v) } });
        if (TrueSize is (> 0, > 0) and var (w, h)) Line("Dimensions", $"{w:N0} × {h:N0} ({w * (double)h / 1e6:0.#} MP)");
        if (Frames > 1) Line("Frames", Frames.ToString("N0"));
        foreach (var kv in _info) Line(kv.Key, kv.Value);
    }

    // ------------------------------------------------------------------ zoom, pan, rotate

    private (double w, double h) Turned => _rot % 180 == 0 ? (_w, _h) : (_h, _w);
    private double FitScale { get { var (rw, rh) = Turned; double vw = _stage.ActualWidth, vh = _stage.ActualHeight; return vw > 0 && vh > 0 ? Math.Min(vw / rw, vh / rh) : 1; } }
    /// <summary>Fit-if-larger; a placeholder (whose true size isn't known yet) just fits.</summary>
    private double DefaultScale
    {
        get
        {
            var (rw, rh) = Turned; double vw = _stage.ActualWidth, vh = _stage.ActualHeight;
            if (vw <= 0 || vh <= 0) return 1;
            return _mode switch
            {
                PictureZoom.Fit => FitScale,
                PictureZoom.Actual => 1 / Dpi,
                PictureZoom.FitWidth => vw / rw,
                PictureZoom.FitHeight => vh / rh,
                _ => Kind is "sharp" or "full" ? Math.Min(FitScale, 1 / Dpi) : FitScale,
            };
        }
    }
    private Point Middle => new(_stage.ActualWidth / 2, _stage.ActualHeight / 2);

    private void Refit() { StopAnimation(); _fit = true; _scale = DefaultScale; _center = Start(_scale); Constrain(); Apply(); }

    /// <summary>Where a picture opens: the middle, except fit width starts at its top and fit height at its left (a long scroll or a panorama).</summary>
    private Point Start(double scale)
    {
        var (rw, rh) = Turned; var c = Middle;
        if (_mode == PictureZoom.FitWidth && rh * scale > _stage.ActualHeight) c.Y = rh * scale / 2;
        if (_mode == PictureZoom.FitHeight && rw * scale > _stage.ActualWidth) c.X = rw * scale / 2;
        return c;
    }

    public void Fit() { if (HasPicture) { _fit = true; _mode = PictureZoom.FitIfLarger; AnimateTo(DefaultScale, Middle); } }
    public void Actual() { if (HasPicture) { _fit = false; ZoomAt(1 / Dpi, Middle); } }
    public void ZoomBy(double factor) { if (HasPicture) { _fit = false; ZoomAt(Target.s * factor, Middle); } }

    public void Rotate(int dir)
    {
        if (!HasPicture) return;
        StopAnimation();
        _rot = ((_rot + 90 * dir) % 360 + 360) % 360;
        if (_fit) Refit(); else { Constrain(); Apply(); }
    }

    /// <summary>Flips as seen on screen: with the picture turned a quarter, a horizontal flip is its own vertical one.</summary>
    public void Flip(bool horizontal)
    {
        if (!HasPicture) return;
        if (horizontal == (_rot % 180 == 0)) _fx = -_fx; else _fy = -_fy;
        Apply();
    }

    /// <summary>Where the animation is going (or where things are when still): wheel steps build on it.</summary>
    private (double s, Point c) Target => _animating ? (_s1, _c1) : (_scale, _center);

    private void ZoomAt(double s, Point p)
    {
        var (s0, c0) = Target;
        double min = Math.Min(DefaultScale, FitScale) / 4, max = 32 / Dpi;
        s = Math.Clamp(s, min, max);
        AnimateTo(s, new Point(p.X + (c0.X - p.X) * s / s0, p.Y + (c0.Y - p.Y) * s / s0));
    }

    private (double s, Point c) Constrained(double s, Point c)
    {
        var (rw, rh) = Turned; double sw = rw * s, sh = rh * s, vw = _stage.ActualWidth, vh = _stage.ActualHeight;
        double x = sw <= vw ? vw / 2 : Math.Clamp(c.X, vw - sw / 2, sw / 2);
        double y = sh <= vh ? vh / 2 : Math.Clamp(c.Y, vh - sh / 2, sh / 2);
        return (s, new Point(x, y));
    }

    private void Constrain() => (_scale, _center) = Constrained(_scale, _center);

    private void Apply()
    {
        var m = Matrix.Identity;
        m.Translate(-_w / 2, -_h / 2);
        m.Scale(_fx, _fy);
        m.Rotate(_rot);
        m.Scale(_scale, _scale);
        m.Translate(_center.X, _center.Y);
        _xf.Matrix = m;
        // zoomed past what was decoded: the full resolution, once, in the background
        if (Kind == "sharp" && !FullAsked && _decodedLong > 0 && _decodedLong < Math.Max(_w, _h) && _scale * Dpi > _decodedLong / Math.Max(_w, _h) * 1.05)
        {
            FullAsked = true;
            NeedFull?.Invoke();
        }
    }

    /// <summary>Linear while moving, HighQuality again 150 ms after it stops.</summary>
    private void Moving()
    {
        RenderOptions.SetBitmapScalingMode(_img, BitmapScalingMode.Linear);
        _quality.Stop(); _quality.Start();
    }

    // a short ease-out to the target; inertia after a pan uses the same frame callback
    private const double AnimMs = 120;
    private bool _animating, _hooked;
    private double _s0, _s1;
    private Point _c0, _c1;
    private DateTime _t0, _lastFrame;
    private Vector _vel;   // DIP/s after a flick

    private void AnimateTo(double s, Point c)
    {
        (s, c) = Constrained(s, c);
        _vel = default;
        _s0 = _scale; _c0 = _center; _s1 = s; _c1 = c; _t0 = DateTime.UtcNow;
        _animating = true; Hook();
        Moving(); ShowZoomAfter(s);
    }

    private void ShowZoomAfter(double s) { _zoomText.Text = $"{Math.Round(s * Dpi * 100):0}%"; if (_hud && HasPicture && Kind != "asleep") { _zoomBox.Visibility = Visibility.Visible; _zoomHide.Stop(); _zoomHide.Start(); } }

    private void Hook() { if (_hooked) return; _hooked = true; _lastFrame = DateTime.UtcNow; CompositionTarget.Rendering += OnFrame; }
    private void Unhook() { if (!_hooked) return; _hooked = false; CompositionTarget.Rendering -= OnFrame; }
    private void StopAnimation() { _animating = false; _vel = default; Unhook(); }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        double dt = Math.Min(0.05, (now - _lastFrame).TotalSeconds); _lastFrame = now;
        if (_animating)
        {
            double t = Math.Min(1, (now - _t0).TotalMilliseconds / AnimMs), k = 1 - Math.Pow(1 - t, 3);
            _scale = _s0 + (_s1 - _s0) * k;
            _center = new Point(_c0.X + (_c1.X - _c0.X) * k, _c0.Y + (_c1.Y - _c0.Y) * k);
            if (t >= 1) { _animating = false; Constrain(); }
            Apply();
        }
        else if (_vel.Length > 30 && !_dragging)
        {
            var before = _center;
            _center += _vel * dt; Constrain();
            if (_center == before) _vel = default;
            _vel *= Math.Exp(-dt / 0.15);
            Apply(); Moving();
        }
        else { _vel = default; Unhook(); }
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (!HasPicture || Kind == "asleep") return;
        _fit = false;
        ZoomAt(Target.s * Math.Pow(1.2, e.Delta / 120.0), e.GetPosition(_stage));
        e.Handled = true;
    }

    private bool _dragging;
    private Point _last;
    private readonly Queue<(DateTime t, Point p)> _trail = new();

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (!HasPicture || Kind == "asleep") return;
        var p = e.GetPosition(_stage);
        if (e.ClickCount == 2)
        {
            // Fit ⇄ 100% at the cursor
            double one = 1 / Dpi;
            if (Math.Abs(Target.s - one) < 1e-4) { _fit = true; AnimateTo(DefaultScale < one - 1e-4 ? DefaultScale : FitScale, Middle); }
            else { _fit = false; ZoomAt(one, p); }
            e.Handled = true;
            return;
        }
        StopAnimation();
        _dragging = true; _last = p; _trail.Clear(); _trail.Enqueue((DateTime.UtcNow, p));
        _stage.CaptureMouse();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        var p = e.GetPosition(_stage);
        _center += p - _last; _last = p;
        _fit = false;
        Constrain(); Apply(); Moving();
        var now = DateTime.UtcNow;
        _trail.Enqueue((now, p));
        while (_trail.Count > 2 && (now - _trail.Peek().t).TotalMilliseconds > 80) _trail.Dequeue();
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false; _stage.ReleaseMouseCapture();
        if (_trail.Count >= 2)
        {
            var (t0, p0) = _trail.Peek();
            double secs = (DateTime.UtcNow - t0).TotalSeconds;
            if (secs is > 0.005 and < 0.15) { _vel = (e.GetPosition(_stage) - p0) / secs; if (_vel.Length > 300) Hook(); else _vel = default; }
        }
    }
}
