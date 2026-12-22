using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Core.Pdf;

namespace FileHub.UI.Controls;

/// <summary>The PDF viewer's sidebar: page thumbnails (only the ones in view are drawn and kept) and the file's outline.
/// It only asks: PdfView has the pages drawn and scrolls.</summary>
public sealed class PdfSidebar : DockPanel
{
    private sealed class Page : INotifyPropertyChanged
    {
        public int Index;
        public string Label { get; init; } = "";
        public PdfJob? Drawn;
        private ImageSource? _image;
        public ImageSource? Image
        {
            get => _image;
            set { _image = value; PropertyChanged?.Invoke(this, new(nameof(Image))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        public override string ToString() => "Page " + Label;   // what a screen reader says
    }

    public sealed class Mark
    {
        public required PdfOutlineItem Item { get; init; }
        public string Title => Item.Title.Length > 0 ? Item.Title : "(no title)";
        public List<Mark> Children { get; } = new();
        public override string ToString() => Title;
    }

    private const double BoxW = 110, BoxH = 150;

    /// <summary>A page or outline entry was picked: page, how far down it, web address.</summary>
    public event Action<int, float, string?>? Chosen;
    public event Action<List<PdfJob>>? ThumbsWanted;
    public event Action? OutlineWanted, CommentsWanted;
    public event Action<PdfMark>? CommentPicked;

    private readonly ListBox _pages = new() { Name = "PdfThumbs", BorderThickness = default, Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TreeView _outline = new() { Name = "PdfOutline", BorderThickness = default, Background = Brushes.Transparent, Visibility = Visibility.Collapsed };
    private readonly TextBlock _noOutline = new() { Text = "This file has no outline", Margin = new Thickness(10), TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Visibility = Visibility.Collapsed };
    private readonly ToggleButton _pagesTab = new() { Name = "PdfTabPages", Content = "Pages", IsChecked = true, Focusable = false };
    private readonly ToggleButton _outlineTab = new() { Name = "PdfTabOutline", Content = "Outline", Focusable = false };
    private readonly ToggleButton _commentsTab = new() { Name = "PdfTabComments", Content = "Notes", ToolTip = "Comments and markup", Focusable = false };
    private readonly ListBox _comments = new() { Name = "PdfCommentList", BorderThickness = default, Background = Brushes.Transparent, Visibility = Visibility.Collapsed };
    private readonly TextBlock _noComments = new() { Text = "No comments or markup", Margin = new Thickness(10), TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    private List<PdfMark> _listed = new();
    private Page[] _items = Array.Empty<Page>();
    private List<Mark>? _marks;
    private (float W, float H)[] _sizes = Array.Empty<(float, float)>();
    private int _rotate, _current = -1;
    private double _dpi = 1;
    private bool _syncing, _asked, _posted;

    public PdfSidebar()
    {
        var tabs = new UniformGrid { Rows = 1, Margin = new Thickness(4, 2, 4, 4) };
        foreach (var tab in new[] { _pagesTab, _outlineTab, _commentsTab })
        {
            tab.Padding = new Thickness(2, 3, 2, 3);
            tab.Click += (_, _) => { if (tab == _commentsTab) ShowComments(); else ShowTab(tab == _outlineTab); };
            tabs.Children.Add(tab);
        }
        SetDock(tabs, Dock.Top);
        Children.Add(tabs);
        Children.Add(new Grid { Children = { _pages, _outline, _noOutline, _comments, _noComments } });
        AutomationProperties.SetName(_comments, "Comments and markup");
        ScrollViewer.SetHorizontalScrollBarVisibility(_comments, ScrollBarVisibility.Disabled);
        _comments.SelectionChanged += (_, _) => { if (!_syncing) PickComment(_comments.SelectedIndex); };
        // a click on the one already selected goes there again
        _comments.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(_comments, d) is ListBoxItem { IsSelected: true }) PickComment(_comments.SelectedIndex);
        };

        VirtualizingPanel.SetIsVirtualizing(_pages, true);
        VirtualizingPanel.SetVirtualizationMode(_pages, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(_pages, ScrollUnit.Pixel);
        ScrollViewer.SetHorizontalScrollBarVisibility(_pages, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(_pages, "Page thumbnails");
        AutomationProperties.SetName(_outline, "Outline");
        _pages.ItemTemplate = (DataTemplate)XamlReader.Parse(
            "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><StackPanel HorizontalAlignment='Center' Margin='0,3'>"
            + $"<Grid Width='{BoxW}' Height='{BoxH}'><Border Background='White' HorizontalAlignment='Center' VerticalAlignment='Center'>"
            + $"<Image Source='{{Binding Image}}' MaxWidth='{BoxW}' MaxHeight='{BoxH}' MinWidth='20' MinHeight='20' Stretch='Uniform'/></Border></Grid>"
            + "<TextBlock Text='{Binding Label}' HorizontalAlignment='Center'/></StackPanel></DataTemplate>");
        _pages.SelectionChanged += (_, _) =>
        {
            int page = _pages.SelectedIndex;
            if (_syncing || page < 0) return;
            Chosen?.Invoke(page, 0, null);
            // the picked page stays selected, even when a short one leaves another page "current" (arrow keys would jump)
            _syncing = true; _pages.SelectedIndex = page; _syncing = false;
        };
        // a click on the page already selected goes back to its top
        _pages.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(_pages, d) is ListBoxItem { IsSelected: true, DataContext: Page p })
                Chosen?.Invoke(p.Index, 0, null);
        };
        _pages.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => Ask()));

        VirtualizingPanel.SetIsVirtualizing(_outline, true);
        _outline.ItemTemplate = (DataTemplate)XamlReader.Parse(
            "<HierarchicalDataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' ItemsSource='{Binding Children}'>"
            + "<TextBlock Text='{Binding Title}' ToolTip='{Binding Title}'/></HierarchicalDataTemplate>");
        _outline.SelectedItemChanged += (_, _) => { if (!_syncing) Choose(_outline.SelectedItem as Mark); };
        _outline.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Choose(_outline.SelectedItem as Mark); } };
    }

    private void Choose(Mark? mark)
    {
        if (mark != null) Chosen?.Invoke(mark.Item.Page, mark.Item.Down, mark.Item.Uri);
    }

    public bool OutlineShown => _outlineTab.IsChecked == true;
    public bool CommentsShown => _commentsTab.IsChecked == true && IsVisible;

    public void ShowComments()
    {
        _pagesTab.IsChecked = _outlineTab.IsChecked = false; _commentsTab.IsChecked = true;
        _pages.Visibility = _outline.Visibility = _noOutline.Visibility = Visibility.Collapsed;
        _comments.Visibility = Visibility.Visible;
        CommentsWanted?.Invoke();
    }

    public void SetComments(List<PdfMark> marks, bool done)
    {
        _syncing = true;
        bool keys = _comments.IsKeyboardFocusWithin;   // the list is made anew: the keys stay with it (else Ctrl+Z would undo files)
        _listed = marks.ToList();
        _comments.ItemsSource = _listed.Select(m => new TextBlock
        {
            Text = $"p. {m.Page + 1}  {Called(m.Kind)}{(m.Text.Length > 0 ? ": " + m.Text.ReplaceLineEndings(" ") : "")}",
            TextWrapping = TextWrapping.Wrap, MaxHeight = 52, TextTrimming = TextTrimming.CharacterEllipsis,
        }).ToList();
        if (keys) _comments.Focus();
        _syncing = false;
        _noComments.Visibility = done && marks.Count == 0 && _commentsTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Called(PdfMarkKind kind) => kind switch
    {
        PdfMarkKind.Pen => "Drawing", PdfMarkKind.Strikeout => "Crossed out", PdfMarkKind.Text => "Text", PdfMarkKind.Other => "Comment", _ => kind.ToString(),
    };

    public bool PickComment(int n)
    {
        if (n < 0 || n >= _listed.Count) return false;
        CommentPicked?.Invoke(_listed[n]);
        return true;
    }

    public void ShowTab(bool outline)
    {
        _pagesTab.IsChecked = !outline; _outlineTab.IsChecked = outline; _commentsTab.IsChecked = false;
        _comments.Visibility = _noComments.Visibility = Visibility.Collapsed;
        _pages.Visibility = outline ? Visibility.Collapsed : Visibility.Visible;
        _outline.Visibility = outline ? Visibility.Visible : Visibility.Collapsed;
        _noOutline.Visibility = outline && _marks is { Count: 0 } ? Visibility.Visible : Visibility.Collapsed;
        if (outline) WantOutline(); else Ask();
    }

    private void WantOutline()
    {
        if (_asked || _sizes.Length == 0) return;
        _asked = true;
        OutlineWanted?.Invoke();
    }

    public void SetPages((float W, float H)[] sizes, int rotate, double dpi)
    {
        bool same = ReferenceEquals(sizes, _sizes) && rotate == _rotate && dpi == _dpi;
        if (same) return;
        bool turned = ReferenceEquals(sizes, _sizes);
        _sizes = sizes; _rotate = rotate; _dpi = dpi;
        if (turned) foreach (var p in _items) { p.Image = null; p.Drawn = null; }   // drawn again, the other way round
        else
        {
            _items = new Page[sizes.Length];
            for (int i = 0; i < sizes.Length; i++) _items[i] = new Page { Index = i, Label = (i + 1).ToString() };
            _syncing = true;
            _pages.ItemsSource = _items;
            _syncing = false;
            _current = -1;
            if (OutlineShown) WantOutline();
        }
        Ask();
    }

    /// <summary>The pages changed (a form filled in): thumbnails are drawn again, the old ones staying until then.</summary>
    public void Redraw()
    {
        foreach (var p in _items) p.Drawn = null;
        Ask();
    }

    public void Clear()
    {
        _syncing = true;
        _pages.ItemsSource = null;
        _outline.ItemsSource = null;
        _syncing = false;
        _items = Array.Empty<Page>(); _sizes = Array.Empty<(float, float)>(); _marks = null; _asked = false; _current = -1;
        SetComments(new(), false);
        _noOutline.Visibility = Visibility.Collapsed;
    }

    public void SetCurrent(int page)
    {
        if (page == _current || page >= _items.Length) return;
        _current = page;
        _syncing = true;
        _pages.SelectedIndex = page;
        if (_pages.IsVisible) _pages.ScrollIntoView(_items[page]);
        _syncing = false;
    }

    public void SetOutline(List<PdfOutlineItem> items)
    {
        _marks = new();
        var path = new List<Mark>();   // the parents of the entry being read
        foreach (var item in items)
        {
            var mark = new Mark { Item = item };
            if (path.Count > item.Depth) path.RemoveRange(item.Depth, path.Count - item.Depth);
            (path.Count == 0 ? _marks : path[^1].Children).Add(mark);
            path.Add(mark);
        }
        _syncing = true;
        _outline.ItemsSource = _marks;
        _syncing = false;
        _noOutline.Visibility = OutlineShown && _marks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Asks for the thumbnails in view, after layout; drops the pictures of pages far from it.</summary>
    public void Ask()
    {
        if (_posted) return;
        _posted = true;
        Dispatcher.BeginInvoke(() =>
        {
            _posted = false;
            var jobs = new List<PdfJob>();
            if (_pages.IsVisible && _items.Length > 0 && Scroller(_pages) is { ExtentHeight: > 0 } s)
            {
                double each = s.ExtentHeight / _items.Length;
                int first = Math.Max(0, (int)(s.VerticalOffset / each) - 1), last = Math.Min(_items.Length - 1, (int)((s.VerticalOffset + s.ViewportHeight) / each) + 1);
                for (int i = first; i <= last; i++)
                {
                    var job = Job(i);
                    if (_items[i].Drawn != job) jobs.Add(job);
                }
                for (int i = 0; i < _items.Length; i++)
                    if ((i < first - 60 || i > last + 60) && _items[i].Drawn != null) { _items[i].Image = null; _items[i].Drawn = null; }
            }
            ThumbsWanted?.Invoke(jobs);
        }, DispatcherPriority.Background);
    }

    private PdfJob Job(int page)
    {
        var (w, h) = _sizes[page];
        if (_rotate % 2 != 0) (w, h) = (h, w);
        double s = Math.Min(BoxW / w, BoxH / h) * _dpi;
        int pw = Math.Clamp((int)Math.Round(w * s), 1, PdfHost.MaxSide), ph = Math.Clamp((int)Math.Round(h * s), 1, PdfHost.MaxSide);
        return new(page, pw, ph, 0, 0, pw, ph, _rotate, Thumb: true);
    }

    /// <summary>A thumbnail arrived (or can't be drawn: it isn't asked for again).</summary>
    public void SetThumb(PdfJob job, ImageSource? image)
    {
        if (job.Page >= _items.Length || job != Job(job.Page)) return;
        _items[job.Page].Drawn = job;
        _items[job.Page].Image = image;
    }

    private static ScrollViewer? Scroller(DependencyObject d)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var child = VisualTreeHelper.GetChild(d, i);
            if ((child as ScrollViewer ?? Scroller(child)) is { } found) return found;
        }
        return null;
    }

    public int Thumbs => _items.Count(p => p.Image != null);
    /// <summary>For tests: list rows that exist as controls (a few, however long the file).</summary>
    public int Rows => Enumerable.Range(0, _items.Length).Count(i => _pages.ItemContainerGenerator.ContainerFromIndex(i) != null);
    public int Marks => _marks?.Sum(Total) ?? -1;
    private static int Total(Mark m) => 1 + m.Children.Sum(Total);

    /// <summary>For tests: picks the n-th top-level outline entry, or the n-th page's thumbnail.</summary>
    public void Pick(bool outline, int n)
    {
        if (outline) Choose(_marks?.ElementAtOrDefault(n));
        else if (n >= 0 && n < _items.Length) { _pages.SelectedIndex = n; }
    }
}
