using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileHub.UI.Controls;

/// <summary>The PDF viewer's controls: the toolbar (page box, zoom, fit, turn), the page surface with its scroll bars, and
/// the message shown instead of pages.</summary>
public sealed partial class PdfView
{
    /// <summary>Draws the pages in view; PdfView keeps the offsets in doubles, so page 5,000 is as sharp as page 1.</summary>
    private sealed class Surface : FrameworkElement
    {
        public Action<DrawingContext>? Draw;
        protected override void OnRender(DrawingContext dc) => Draw?.Invoke(dc);
    }

    private readonly Surface _surface = new() { ClipToBounds = true };
    private readonly ScrollBar _down = new() { Orientation = Orientation.Vertical, Focusable = false };
    private readonly ScrollBar _across = new() { Orientation = Orientation.Horizontal, Focusable = false };
    private readonly WrapPanel _bar = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(4, 2, 4, 4) };
    private readonly TextBox _pageBox = new() { Name = "PdfPageBox", Width = 52, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _pageCount = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 10, 0) };
    private Button _zoomButton = null!;
    private readonly TextBlock _messageText = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private StackPanel _messageBox = null!;
    private Button _retry = null!, _openWith = null!;
    private bool _syncing, _chromeHidden, _userHidden;

    public PdfView()
    {
        UseLayoutRounding = true;
        SetResourceReference(BackgroundProperty, "ControlBackgroundBrush");
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // toolbar
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // find
        RowDefinitions.Add(new RowDefinition());
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        ColumnDefinitions.Add(_sideColumn);   // sidebar
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });   // always kept: fitting the width never changes it

        void Put(UIElement e, int row, int column, int span = 1) { SetRow(e, row); SetColumn(e, column); SetColumnSpan(e, span); Children.Add(e); }
        BuildBar();
        var barBack = new Border { Child = _bar };
        barBack.SetResourceReference(Border.BackgroundProperty, "CardBackgroundBrush");
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(_bar, true);    // frameless: the top of the window is the caption
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(_down, true);
        BuildFindBar();
        Put(barBack, 0, 0, 3);
        BuildMarkBar();
        Put(new StackPanel { Children = { _markBar, _findBar, _formBar } }, 1, 0, 3);
        Put(BuildSidebar(), 2, 0);
        Put(_surface, 2, 1);
        Put(_fieldLayer, 2, 1);
        Put(_down, 2, 2);
        Put(_across, 3, 1);

        _retry = TextButton("PdfRetry", "Retry", Retry);
        _openWith = TextButton("PdfOpenWith", "Open with…", () => OpenWithRequested?.Invoke());
        _messageBox = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16), MaxWidth = 420, Visibility = Visibility.Collapsed,
            Children = { _messageText, BuildPassword(), new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0), Children = { _retry, _openWith } } },
        };
        Put(_messageBox, 2, 1);
        Put(BuildNote(), 2, 1);
        Put(BuildProperties(), 2, 1);
        HookMouse();

        _surface.Draw = Paint;
        _surface.SizeChanged += (_, _) => { Relayout(); Update(); if (_side.Visibility == Visibility.Visible) ShowSidebar(); };
        _down.ValueChanged += (_, e) => { if (!_syncing) ScrollTo(_x, e.NewValue); };
        _across.ValueChanged += (_, e) => { if (!_syncing) ScrollTo(e.NewValue, _y); };
        _pageBox.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            if (e.Key == Key.Enter && int.TryParse(_pageBox.Text.Trim(), out int page)) GoToPage(page - 1);
            KeysBack?.Invoke();   // the keys go back to the viewer
            ShowState();
        };
        _pageBox.GotKeyboardFocus += (_, _) => _pageBox.SelectAll();
        // a file that takes a while (a big one, a slow share) says so
        _slow = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _slow.Tick += (_, _) => { _slow.Stop(); if (_sizes == null && _problem == null) Message("Opening…"); };
        ShowState();
    }

    private Button TextButton(string name, string text, Action click)
    {
        var b = new Button { Name = name, Content = text, Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(12, 4, 12, 4) };
        Common.KeyDispatcher.SetTipKey(b, Common.KeyDispatcher.None);
        b.Click += (_, _) => click();
        return b;
    }

    private void BuildBar()
    {
        Button Tool(string name, string content, string tip, string says, Action click, bool glyph = false)
        {
            var b = new Button { Name = name, Content = content, ToolTip = tip, Focusable = false };
            b.SetResourceReference(StyleProperty, glyph ? "IconButton" : "CommandButton");
            AutomationProperties.SetName(b, says);
            b.Click += (_, _) => click();
            _bar.Children.Add(b);
            return b;
        }
        Tool("PdfSidebarToggle", "\uE8A0", "Page thumbnails and outline", "Sidebar", ToggleSidebar, true);
        AutomationProperties.SetName(_pageBox, "Page number");
        _bar.Children.Add(_pageBox);
        _bar.Children.Add(_pageCount);
        Tool("PdfZoomOut", "\uE738", "Zoom out", "Zoom out", () => Command("zoomout"), true);
        _zoomButton = Tool("PdfZoom100", "100%", "Actual size", "Actual size", () => Command("actual"));
        _zoomButton.MinWidth = 52;
        Tool("PdfZoomIn", "\uE710", "Zoom in", "Zoom in", () => Command("zoomin"), true);
        Tool("PdfFitWidth", "Fit width", "Fit width", "Fit width", () => Command("fit"));
        Tool("PdfFitPage", "Fit page", "Fit page", "Fit page", () => Command("fitpage"));
        var left = Tool("PdfRotateLeft", "\uE7AD", "Rotate left", "Rotate left", () => Command("rotateleft"), true);
        left.RenderTransformOrigin = new Point(0.5, 0.5); left.RenderTransform = new ScaleTransform(-1, 1);
        Tool("PdfRotate", "\uE7AD", "Rotate right", "Rotate right", () => Command("rotate"), true);
        Tool("PdfFind", "\uE721", "Find", "Find", OpenFind, true);
        Tool("PdfMarkup", "\uE70F", "Markup: highlight, draw, add text, sign", "Markup", () => { KeysBack?.Invoke(); ToggleMarkup(); }, true);
        Tool("PdfPages", "\uE8A9", "Pages: reorder, rotate, delete, add, extract, split", "Manage pages", () => { KeysBack?.Invoke(); ShowPagesWindow(); }, true);
        Tool("PdfPrint", "\uE749", "Print", "Print", () => ShowPrint(), true);
        Tool("PdfProperties", "\uE946", "Document properties", "Document properties", ToggleProperties, true);
        foreach (Button b in _bar.Children.OfType<Button>())
            Common.KeyDispatcher.SetTipKey(b, TipKeys.GetValueOrDefault(b.Name, Common.KeyDispatcher.None));
        AddFormTools();
    }

    /// <summary>The toolbar buttons with a key, shown at the end of their tips.</summary>
    private static readonly Dictionary<string, string> TipKeys = new()
    {
        ["PdfZoomOut"] = "viewerzoomout", ["PdfZoom100"] = "viewer100", ["PdfZoomIn"] = "viewerzoomin", ["PdfFitWidth"] = "viewerfit", ["PdfFitPage"] = "viewerfitpage", ["PdfRotateLeft"] = "viewerrotateleft", ["PdfRotate"] = "viewerrotate", ["PdfFind"] = "search", ["PdfMarkup"] = "viewermarkup", ["PdfPrint"] = "viewerprint", ["PdfProperties"] = "viewerinfo",
        ["PdfSave"] = "viewersave", ["PdfSaveAs"] = "viewersaveas", ["PdfUndo"] = "undo", ["PdfRedo"] = "viewerredo",
    };

    /// <summary>Fullscreen: black around the pages and no toolbar, like pictures. H hides the toolbar anywhere.</summary>
    public void SetFullscreen(bool on)
    {
        _chromeHidden = on;
        if (on) Background = Brushes.Black; else SetResourceReference(BackgroundProperty, "ControlBackgroundBrush");
        ShowBar();
        ShowFormBar();
        ShowMarkBar();
        ShowSidebar();
    }

    private bool _readOnly;
    /// <summary>The quick preview's: the pages alone (no toolbar, sidebar or form bar), and nothing can be changed.</summary>
    public void SetReadOnly() { _readOnly = _chromeHidden = true; }

    /// <summary>Where the pages start: under the toolbar and its rows.</summary>
    internal double PageTop => _surface.TranslatePoint(default, this).Y;

    public void ToggleToolbar() { _userHidden = !_userHidden; ShowBar(); ShowMarkBar(); }

    private void ShowBar() => ((FrameworkElement)_bar.Parent).Visibility = _chromeHidden || _userHidden || _sizes == null ? Visibility.Collapsed : Visibility.Visible;

    private void Message(string? text, bool retry = false, bool openWith = false)
    {
        _messageText.Text = text ?? "";
        _messageBox.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        _retry.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        _openWith.Visibility = openWith ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The scroll bars, page box and zoom readout as they are now.</summary>
    private void ShowState()
    {
        _syncing = true;
        void Set(ScrollBar bar, double at, double view, double all)
        {
            bool needed = all > view + 0.5 && view > 0;
            bar.Visibility = needed ? Visibility.Visible : bar == _down ? Visibility.Hidden : Visibility.Collapsed;
            bar.Maximum = Math.Max(0, all - view); bar.ViewportSize = view; bar.Value = at;
            bar.LargeChange = view * 0.9; bar.SmallChange = 48;
        }
        Set(_down, _y, ViewH, _layout?.Height ?? 0);
        Set(_across, _x, ViewW, _layout?.Width ?? 0);
        ShowBar();
        if (_sizes != null && _layout != null)
        {
            if (!_pageBox.IsKeyboardFocused) _pageBox.Text = (_layout.Current(_y, ViewH) + 1).ToString();
            _pageCount.Text = "/ " + _sizes.Length;
            _zoomButton.Content = $"{Math.Round(_zoom * 100):0}%";
        }
        _syncing = false;
    }
}
