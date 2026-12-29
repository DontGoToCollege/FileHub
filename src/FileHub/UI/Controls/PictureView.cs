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
    private readonly TranslateTransform _slide = new();   // an edge swipe moves the picture by this, on top of zoom and pan
    private readonly EdgeSwipe _edge = new();
    private readonly Canvas _arrows = new() { IsHitTestVisible = false };
    private readonly Border _leftArrow = EdgeArrow(-1), _rightArrow = EdgeArrow(1);
    /// <summary>There's a file that way (+1 next, -1 previous): its edge arrow shows and a swipe can go there.</summary>
    public Func<int, bool>? CanStep;
    /// <summary>The picture fills its pane, so the right-click menu offers Snap left and Snap right.</summary>
    public Func<bool>? CanSnap;
    /// <summary>The shown picture can be cropped: Crop is in the menu and on the toolbar.</summary>
    public Func<bool>? CanCrop;
    /// <summary>The pane it's in: a press in the picture that's dragged snaps it (SnapDrag).</summary>
    internal MediaPane? Pane { get; init; }
    private bool _noMenu, _testAlt;   // a right click that cancelled a drag opens no menu; --viewer pointer altdown
    private readonly TextBlock _zoomText = new() { Foreground = Brushes.White };
    private readonly Border _zoomBox, _badgeBox, _infoBox, _errorBox;
    private readonly Viewbox _bar;
    private readonly Button _fullBtn, _cropBtn;
    private readonly TextBlock _badgeText = new() { Foreground = Brushes.White };
    private readonly StackPanel _infoPanel = new();
    private readonly TextBlock _errorText = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 0, 12) };
    private readonly Button _viewBtn = new() { Content = "View", Padding = new Thickness(18, 6, 18, 6), Margin = new Thickness(0, 0, 0, 24), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer _quality, _zoomHide;

    public event Action? NeedFull, OpenWithRequested, ShowInFolderRequested, CopyRequested, ViewRequested, ActionRequested, CropRequested;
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
    /// <summary>The bottom of the top-left badge, 0 when there is none.</summary>
    internal double BadgeBottom => _badgeBox.IsVisible ? _badgeBox.ActualHeight + 16 : 0;
    public double ZoomPercent => _scale * Dpi * 100;
    public int Rotation => _rot;
    public bool InfoShown => _infoBox.Visibility == Visibility.Visible;

    public PictureView()
    {
        Focusable = false;
        SetResourceReference(BackgroundProperty, "CardBackgroundBrush");
        _img.RenderTransform = new TransformGroup { Children = { _xf, _slide } };
        RenderOptions.SetBitmapScalingMode(_img, BitmapScalingMode.HighQuality);
        _stage.Children.Add(_img);
        Children.Add(_stage);
        _arrows.Children.Add(_leftArrow); _arrows.Children.Add(_rightArrow);
        Children.Add(_arrows);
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
        Common.KeyDispatcher.SetTipKey(openWith, "vieweropenwith"); Common.KeyDispatcher.SetTipKey(showIn, "viewerfolder");
        Common.KeyDispatcher.SetTipKey(_actionBtn, Common.KeyDispatcher.None); Common.KeyDispatcher.SetTipKey(_viewBtn, Common.KeyDispatcher.None);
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
        Button Tool(string glyph, string label, string key, Action click, Transform? turn = null)
        {
            var b = new Button { Content = turn == null ? glyph : new TextBlock { Text = glyph, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = turn },
                Foreground = Brushes.White, Focusable = false, ToolTip = label };
            b.SetResourceReference(StyleProperty, "IconButton");
            AutomationProperties.SetName(b, label);
            Common.KeyDispatcher.SetTipKey(b, key);
            // read at opening: the key may have been changed in the Hub, the label by SetFullscreen
            b.ToolTipOpening += (_, _) => b.ToolTip = Common.KeyDispatcher.Tip(AutomationProperties.GetName(b), key, Core.Keys.Area.Picture);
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
        _cropBtn = Tool("\uE7A8", "Crop", "viewercrop", () => CropRequested?.Invoke());
        Tool("\uE8AB", "Flip horizontally", "viewerfliph", () => Flip(true));
        Tool("\uE8AB", "Flip vertically", "viewerflipv", () => Flip(false), new RotateTransform(90));
        Gap();
        Tool("\uE946", "Picture info", "viewerinfo", ToggleInfo);
        Tool("\uE8C8", "Copy image", "viewercopy", () => CopyRequested?.Invoke());
        Tool("\uE7AC", "Open with…", "vieweropenwith", () => OpenWithRequested?.Invoke());
        Tool("\uE838", "Show in folder", "viewerfolder", () => ShowInFolderRequested?.Invoke());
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
        _zoomHide.Tick += (_, _) => { _zoomHide.Stop(); _zoomHide.Interval = TimeSpan.FromMilliseconds(1200); _zoomBox.Visibility = Visibility.Collapsed; };

        _stage.SizeChanged += (_, _) => { if (_fit) Refit(); else { Constrain(); Apply(); } };
        _stage.MouseWheel += OnWheel;
        _stage.MouseLeftButtonDown += OnDown;
        _stage.MouseMove += OnMove;
        _stage.MouseLeftButtonUp += OnUp;
        _stage.PreviewMouseRightButtonDown += (_, e) => e.Handled = RightDown();
        _stage.PreviewMouseRightButtonUp += (_, e) => { e.Handled = _noMenu; _noMenu = false; };
        _stage.LostMouseCapture += (_, _) => { _dragging = false; Pane?.SnapLost(); if (_edge.Pressed != 0) { _edge.Cancel(); SlideTo(0, 150); } };
        _stage.MouseLeave += (_, _) => ShowArrow(0);
        var menu = FileHub.UI.Common.MenuKeys.For(new ContextMenu(), FileHub.Core.Keys.Area.Picture);
        MenuItem Item(string header, Action a) { var mi = new MenuItem { Header = header }; mi.Click += (_, _) => a(); menu.Items.Add(mi); return mi; }
        Item("Copy image", () => CopyRequested?.Invoke());
        Item("Open with…", () => OpenWithRequested?.Invoke());
        Item("Show in folder", () => ShowInFolderRequested?.Invoke());
        menu.Items.Add(new Separator());
        Item("Rotate right", () => Rotate(1));
        Item("Rotate left", () => Rotate(-1));
        var crop = Item("Crop", () => CropRequested?.Invoke());
        var snapLine = new Separator();
        menu.Items.Add(snapLine);
        var snapLeft = Item("Snap left", () => ToolRequested?.Invoke("snapleft"));
        var snapRight = Item("Snap right", () => ToolRequested?.Invoke("snapright"));
        void Ready()
        {
            Pane?.SlideshowMenu(menu);
            crop.Visibility = CanCrop?.Invoke() == true ? Visibility.Visible : Visibility.Collapsed;
            snapLine.Visibility = snapLeft.Visibility = snapRight.Visibility = CanSnap?.Invoke() == true ? Visibility.Visible : Visibility.Collapsed;
        }
        _ready = Ready;
        _stage.ContextMenuOpening += (_, e) => { if (!HasPicture) e.Handled = true; Ready(); };
        _stage.ContextMenu = menu;
    }

    private Action? _ready;   // what the menu shows just now

    /// <summary>--menu open picture (test mode).</summary>
    internal void TestOpenMenu()
    {
        _ready?.Invoke();
        _stage.ContextMenu!.PlacementTarget = _stage;
        _stage.ContextMenu.IsOpen = true;
    }

    private double Dpi => VisualTreeHelper.GetDpi(this).DpiScaleX;

    /// <summary>The viewer's own turn and flips, on top of the upright picture.</summary>
    internal (int rot, bool flipX, bool flipY) Turn => (_rot, _fx < 0, _fy < 0);

    private void ShowCrop() => _cropBtn.Visibility = CanCrop?.Invoke() == true ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Black behind the picture in fullscreen, the theme otherwise.</summary>
    public void SetFullscreen(bool on)
    {
        _fullscreen = on; Backdrop();
        _fullBtn.Content = on ? "\uE73F" : "\uE740";
        AutomationProperties.SetName(_fullBtn, on ? "Leave fullscreen" : "Fullscreen");
    }

    // ------------------------------------------------------------------ what's shown

    /// <summary>The stored thumbnail, stretched to fit, while the sharp decode runs (or for good: RAW, a sleeping drive).</summary>
    public void ShowPlaceholder(BitmapSource? thumb, string? badge, bool asleep, string button = "View")
    {
        Backdrop();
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
        ShowCrop();
        SlideIn();
    }

    /// <summary>A video's own frame where mpv will draw it: fitted (small ones enlarged too) on black.</summary>
    public void ShowStill(BitmapSource frame, bool button, string text)
    {
        ShowPlaceholder(frame, null, button, text);
        _mode = PictureZoom.Fit; Refit();
        Background = Brushes.Black;
    }

    public void HideButton() => _viewBtn.Visibility = Visibility.Collapsed;

    private bool _fullscreen;
    private void Backdrop() { if (_fullscreen) Background = Brushes.Black; else SetResourceReference(BackgroundProperty, "CardBackgroundBrush"); }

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
        ShowCrop();
        SlideIn();
    }

    /// <summary>The full-resolution decode, swapped in under the same layout.</summary>
    public void SwapFull(BitmapSource full)
    {
        _img.Source = full; _decodedLong = Math.Max(full.PixelWidth, full.PixelHeight); Kind = "full";
    }

    /// <summary>The error state: "Can't open this file (reason)" or <paramref name="text"/>, with an extra button (Install, Retry) when <paramref name="action"/> is given.</summary>
    public void ShowError(string reason, string? action = null, string? text = null)
    {
        Backdrop();
        _img.Source = null; Kind = "error"; Error = reason;
        _errorText.Text = text ?? $"Can't open this file ({reason})";
        _actionBtn.Content = action; _actionBtn.Visibility = action == null ? Visibility.Collapsed : Visibility.Visible;
        _errorBox.Visibility = Visibility.Visible; _viewBtn.Visibility = Visibility.Collapsed;
        SetBadge(null); _zoomBox.Visibility = Visibility.Collapsed;
        SlideIn();
    }

    /// <summary>Drops the bitmap (viewer closed, or not a picture).</summary>
    public void Clear()
    {
        Backdrop();
        StopAnimation(); _incoming = 0; _out = false; SlideTo(0, 0); ShowArrow(0);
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
        TurnPressed?.Invoke(dir);
    }

    /// <summary>A turn was made on screen; the pane writes it into the file.</summary>
    public event Action<int>? TurnPressed;

    /// <summary>The turn is in the file now: its decode takes the old bitmap's place and the screen stays as it is, with
    /// <paramref name="owed"/> (degrees) still to be written.</summary>
    public void SwapTurned(DecodedPicture d, int owed)
    {
        if (d.Image == null) return;
        if (Math.Abs(_rot - owed) % 180 != 0) (_fx, _fy) = (_fy, _fx);   // the flips were of the old, unturned file
        _rot = owed;
        _viewBtn.Visibility = Visibility.Collapsed;   // (turned while its drive slept: it's awake and read now)
        _img.Source = d.Image;
        _w = d.Width; _h = d.Height; _decodedLong = Math.Max(d.Image.PixelWidth, d.Image.PixelHeight);
        _img.Width = _w; _img.Height = _h;
        Kind = "sharp"; Frames = d.Frames; FullAsked = false;
        RebuildInfo();
        if (_fit) Refit(); else { Constrain(); Apply(); }
    }

    /// <summary>Turns still on their way into a file shown again.</summary>
    public void Owed(int degrees) { if (degrees != 0) { _rot = degrees; Refit(); } }

    /// <summary>A short line where the zoom readout is.</summary>
    public void Note(string text)
    {
        _zoomText.Text = text; _zoomBox.Visibility = Visibility.Visible;
        _zoomHide.Stop(); _zoomHide.Interval = TimeSpan.FromSeconds(4); _zoomHide.Start();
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

    private void OnDown(object sender, MouseButtonEventArgs e) => e.Handled = Down(e.GetPosition(_stage), e.ClickCount) || e.Handled;
    private void OnMove(object sender, MouseEventArgs e) => Move(e.GetPosition(_stage));
    private void OnUp(object sender, MouseButtonEventArgs e) => Up(e.GetPosition(_stage));

    /// <returns>Handled (a double-click's zoom, or a press in an edge zone).</returns>
    private bool Down(Point p, int clicks)
    {
        if (EdgeDown(p, clicks)) { Capture(); return true; }
        // the middle, on a picture that fits (Alt: also a zoomed one): a drag snaps it, so it doesn't pan (a waiting video's
        // thumbnail drags too)
        bool alt = _testAlt || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        if (Kind != "error" && Pane?.CanSnapDrag == true && SnapDrag.CanArm(clicks, Edge().Zone(p.X, p.Y) == 0, false, Zoomed, alt))
        {
            StopAnimation();
            Pane.SnapDown(_stage.PointToScreen(p));
            Capture();
            return false;
        }
        if (clicks == 2 && Pane?.PictureDoubleClick(p, _stage.ActualWidth, _stage.ActualHeight) == true) return true;
        if (!HasPicture || Kind == "asleep") return false;
        if (clicks == 2)
        {
            // Fit ⇄ 100% at the cursor
            double one = 1 / Dpi;
            if (Math.Abs(Target.s - one) < 1e-4) { _fit = true; AnimateTo(DefaultScale < one - 1e-4 ? DefaultScale : FitScale, Middle); }
            else { _fit = false; ZoomAt(one, p); }
            return true;
        }
        StopAnimation();
        StartPan(p);
        Capture();
        return false;
    }

    /// <summary>Bigger than the pane, so there's something to pan.</summary>
    private bool Zoomed
    {
        get { var (rw, rh) = Turned; double s = Target.s; return HasPicture && (rw * s > _stage.ActualWidth + 0.5 || rh * s > _stage.ActualHeight + 0.5); }
    }

    /// <summary>A right click while dragging only cancels the drag.</summary>
    private bool RightDown()
    {
        _noMenu = Pane?.SnapDragging == true;
        if (_noMenu) Pane!.SnapCancel();
        return _noMenu;
    }

    // test input (--viewer pointer) takes no capture: WPF's synthetic move at capture would bring in the real, far-away cursor
    private bool _testInput;
    private void Capture() { if (!_testInput) _stage.CaptureMouse(); }

    private void StartPan(Point p) { _dragging = true; _last = p; _trail.Clear(); _trail.Enqueue((DateTime.UtcNow, p)); }

    private void Move(Point p)
    {
        if (_edge.Pressed != 0)
        {
            if (_edge.Move(p.X, p.Y, Environment.TickCount64)) { ShowArrow(0); SlideTo(_edge.Follow(_edge.Way > 0 ? _canNext : _canPrev), 0); }
            else if (_edge.Vertical) { _edge.Cancel(); if (HasPicture && Kind != "asleep") StartPan(p); }   // up or down: a pan, not a swipe
            return;
        }
        if (Pane?.SnapArmed == true && Pane.SnapMove(_stage.PointToScreen(p))) { ShowArrow(0); return; }
        if (!_dragging) { Hover(p); return; }
        _center += p - _last; _last = p;
        _fit = false;
        Constrain(); Apply(); Moving();
        var now = DateTime.UtcNow;
        _trail.Enqueue((now, p));
        while (_trail.Count > 2 && (now - _trail.Peek().t).TotalMilliseconds > 80) _trail.Dequeue();
    }

    private void Up(Point p)
    {
        if (_edge.Pressed != 0) { EdgeUp(p); _stage.ReleaseMouseCapture(); return; }
        if (Pane?.SnapArmed == true) { Pane.SnapUp(_stage.PointToScreen(p)); _stage.ReleaseMouseCapture(); return; }
        if (!_dragging) return;
        _dragging = false; _stage.ReleaseMouseCapture();
        if (_trail.Count >= 2)
        {
            var (t0, p0) = _trail.Peek();
            double secs = (DateTime.UtcNow - t0).TotalSeconds;
            if (secs is > 0.005 and < 0.15) { _vel = (p - p0) / secs; if (_vel.Length > 300) Hook(); else _vel = default; }
        }
    }

    // ------------------------------------------------------------------ edge arrows and swipes (EdgeSwipe)

    private bool _canPrev, _canNext;
    private bool _out;   // sliding out after a swipe: a late decode of the old file mustn't stop it
    private int _arrow, _incoming;   // the arrow shown (0 none); the way a finished swipe went, until the next file shows
    private DispatcherTimer? _slideBack;

    /// <summary>A round, see-through arrow like the viewer's other overlays (the video's edge window draws the same).</summary>
    internal static Border EdgeArrow(int dir)
    {
        var dark = new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)); dark.Freeze();
        var glyph = new TextBlock { Text = dir < 0 ? "\uE76B" : "\uE76C", FontSize = 18, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        glyph.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        return new Border { Width = EdgeSwipe.ArrowSize, Height = EdgeSwipe.ArrowSize, CornerRadius = new CornerRadius(EdgeSwipe.ArrowSize / 2), Background = dark, Child = glyph, Opacity = 0, IsHitTestVisible = false };
    }

    internal static void Fade(UIElement e, bool show, Action? hidden = null)
    {
        var a = new System.Windows.Media.Animation.DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(show ? 100 : 150));
        if (hidden != null) a.Completed += (_, _) => { if (e.Opacity == 0) hidden(); };
        e.BeginAnimation(OpacityProperty, a);
    }

    private EdgeSwipe Edge() => _edge.Layout(_stage.ActualWidth, _stage.ActualHeight, 1);

    private void Hover(Point p)
    {
        int z = Edge().Zone(p.X, p.Y);
        if (z != _arrow) ShowArrow(z != 0 && CanStep?.Invoke(z) == true ? z : 0);
    }

    private void ShowArrow(int dir)
    {
        if (dir == _arrow) return;
        if (_arrow != 0) Fade(_arrow < 0 ? _leftArrow : _rightArrow, false);
        _arrow = dir;
        if (dir == 0) return;
        var a = dir < 0 ? _leftArrow : _rightArrow;
        Canvas.SetLeft(a, _edge.ArrowX(dir) - EdgeSwipe.ArrowSize / 2); Canvas.SetTop(a, _edge.ArrowY - EdgeSwipe.ArrowSize / 2);
        Fade(a, true);
    }

    private bool EdgeDown(Point p, int clicks)
    {
        int z = Edge().Zone(p.X, p.Y);
        if (z == 0 || clicks >= 2 && !_edge.OnArrow(z, p.X, p.Y)) return false;   // a double-click off the arrow still zooms
        if (Zoomed && !_edge.InBand(z, p.X)) return false;   // a zoomed picture pans everywhere but close to the edge
        _canPrev = CanStep?.Invoke(-1) == true; _canNext = CanStep?.Invoke(1) == true;
        if (!_canPrev && !_canNext) return false;   // one file: the edges are the picture's
        _edge.Down(z, p.X, p.Y, Environment.TickCount64);
        return true;
    }

    private void EdgeUp(Point p)
    {
        int z = _edge.Pressed;
        int r = _edge.Up(p.X, p.Y, Environment.TickCount64, out bool click);
        if (click) { if (_edge.OnArrow(z, p.X, p.Y) && (z > 0 ? _canNext : _canPrev)) ToolRequested?.Invoke(z > 0 ? "next" : "prev"); return; }
        if (r == 0 || !(r > 0 ? _canNext : _canPrev)) { SlideTo(0, 150); return; }
        // slides out the way it was dragged, then the next file shows (sliding in from the other side)
        _out = true;
        SlideTo(r > 0 ? -_stage.ActualWidth : _stage.ActualWidth, 120, () =>
        {
            _out = false; _incoming = r;
            ToolRequested?.Invoke(r > 0 ? "next" : "prev");
            if (_incoming == 0) return;
            // nothing came (the list changed under it): back where it was
            _slideBack ??= new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Normal, (_, _) => { _slideBack!.Stop(); if (_incoming != 0) { _incoming = 0; SlideTo(0, 150); } }, Dispatcher);
            _slideBack.Stop(); _slideBack.Start();
        });
    }

    /// <summary>A file was shown: after a swipe it slides in from the side the drag came from.</summary>
    private void SlideIn()
    {
        if (_out) return;
        if (_incoming == 0) { if (_slide.X != 0 && _edge.Pressed == 0) SlideTo(0, 0); return; }
        double w = _stage.ActualWidth * (_incoming > 0 ? 1 : -1);
        _incoming = 0; _slideBack?.Stop();
        _slide.BeginAnimation(TranslateTransform.XProperty, null); _slide.X = w;
        SlideTo(0, 150);
    }

    /// <summary>The swipe offset, eased over <paramref name="ms"/> (0: at once).</summary>
    private void SlideTo(double x, double ms, Action? done = null)
    {
        double from = _slide.X;
        _slide.BeginAnimation(TranslateTransform.XProperty, null);
        _slide.X = x;
        if (ms <= 0 || from == x) { done?.Invoke(); return; }
        var a = new System.Windows.Media.Animation.DoubleAnimation(from, x, TimeSpan.FromMilliseconds(ms))
            { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }, FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop };
        if (done != null) a.Completed += (_, _) => done();
        _slide.BeginAnimation(TranslateTransform.XProperty, a);
    }

    /// <summary>For --viewer-state.</summary>
    internal object EdgeInfo() => new Dictionary<string, object?>
    {
        ["arrow"] = _arrow, ["leftOpacity"] = Math.Round(_leftArrow.Opacity, 2), ["rightOpacity"] = Math.Round(_rightArrow.Opacity, 2),
        ["slideX"] = Math.Round(_slide.X), ["pressed"] = _edge.Pressed, ["swiping"] = _edge.Swiping, ["zones"] = $"{Edge().LeftEnd:0}|{_edge.RightStart:0}-{_edge.RightEnd:0} of {_stage.ActualWidth:0}",
    };

    /// <summary>--viewer pointer: the mouse at a fraction of the stage, through the same handlers as real input.</summary>
    internal void TestPointer(string act, double fx, double fy)
    {
        var p = new Point(fx * _stage.ActualWidth, fy * _stage.ActualHeight);
        _testInput = true;
        switch (act)
        {
            case "move": Move(p); break;
            case "down": _testAlt = false; Down(p, 1); break;
            case "altdown": _testAlt = true; Down(p, 1); break;
            case "rdown": RightDown(); break;
            case "capture": _dragging = false; Pane?.SnapLost(); break;
            case "dbl": Down(p, 2); break;
            case "up": Up(p); break;
            case "leave": ShowArrow(0); break;
        }
    }
}
