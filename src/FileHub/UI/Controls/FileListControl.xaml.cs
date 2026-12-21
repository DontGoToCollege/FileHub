using System.Collections;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.UI.Common;

namespace FileHub.UI.Controls;

/// <summary>
/// The shared file list used by the Explorer panes and the Hub: details (columns) or tile views,
/// virtualization, inline rename, type-ahead, drag &amp; drop, keyboard commands and context menu hooks.
/// </summary>
public partial class FileListControl : UserControl
{
    public static readonly DependencyProperty TileWidthProperty = DependencyProperty.Register(nameof(TileWidth), typeof(double), typeof(FileListControl), new PropertyMetadata(110.0));
    public static readonly DependencyProperty TileHeightProperty = DependencyProperty.Register(nameof(TileHeight), typeof(double), typeof(FileListControl), new PropertyMetadata(110.0));
    public double TileWidth { get => (double)GetValue(TileWidthProperty); set => SetValue(TileWidthProperty, value); }
    public double TileHeight { get => (double)GetValue(TileHeightProperty); set => SetValue(TileHeightProperty, value); }
    public static readonly DependencyProperty NameHeightProperty = DependencyProperty.Register(nameof(NameHeight), typeof(double), typeof(FileListControl), new PropertyMetadata(34.0));
    /// <summary>Icon views: the room a name gets (whole 17 px lines); a longer name ends in "…".</summary>
    public double NameHeight { get => (double)GetValue(NameHeightProperty); set => SetValue(NameHeightProperty, value); }

    private IList<FileItem>? _items;
    private ViewMode _viewMode = ViewMode.Details;
    private List<ColumnSpec> _columns = new();
    private bool _showLocation;
    private string _sortBy = "Name";
    private bool _sortDesc;
    private FileItem? _renaming;
    private Point _dragStart;
    private FileItem? _pressedItem;
    private GroupHeader? _pressedHeader;   // a selected group's header pressed: moving drags the selection, a click opens/closes it
    private bool _deferredSelect;
    // Explorer's slow double-click: a click on the only selected item renames it once the double-click time passes
    // without a second click (a quick double-click still opens it)
    private FileItem? _slowClickItem;
    private DispatcherTimer? _slowClick;
    private long _selectedAt;   // when the selection last changed (Environment.TickCount64)
    private readonly System.Text.StringBuilder _typeAhead = new();
    private DateTime _typeAheadAt;
    private int _iconPx = 20;

    public event Action<FileItem>? ItemActivated;
    public event Action<IReadOnlyList<FileItem>, bool>? ContextMenuRequested;
    public event Action? SelectionChanged;
    public event Action<string>? SortRequested;
    public event Action<FileItem, string>? RenameCommitted;
    public event Action<string[], string, bool>? FilesDropped;   // paths, target folder, move
    public event Action<string>? CommandRequested;

    public string? CurrentFolder { get; set; }
    public ListView Inner => List;

    public FileListControl()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyView();
        _marqueeScroll.Tick += (_, _) => MarqueeAutoScroll();
        List.LostMouseCapture += (_, _) => EndMarquee();
        List.IsKeyboardFocusWithinChanged += (_, e) => { if (e.NewValue is false) KeepKeyboardFocus(); };
    }

    // ---------------------------------------------------------------- items

    public IList<FileItem>? Items
    {
        get => _items;
        set
        {
            // an observable copy, so a newer listing of the same folder can be patched in (ReplaceItems)
            _items = value == null ? null : new System.Collections.ObjectModel.ObservableCollection<FileItem>(value);
            ApplyIconSize();
            ShowItems();
            EmptyText.Visibility = value == null || value.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (List.Items.Count > 0) List.ScrollIntoView(List.Items[0]);
        }
    }

    /// <summary>Swaps in a newer listing of the same folder without losing the selection or scroll position.</summary>
    public void ReplaceItems(IList<FileItem> value)
    {
        // a few files changed (a delete, a download landing): patch the rows in place, so nothing is rebuilt or reloaded
        if (_grouping == null && _items is System.Collections.ObjectModel.ObservableCollection<FileItem> shown && Patch(shown, value))
        {
            ApplyIconSize();
            EmptyText.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        var selected = new HashSet<string>(SelectedItems.Select(i => i.FullPath), StringComparer.OrdinalIgnoreCase);
        var sv = FindScrollViewer(List);
        double offset = sv?.VerticalOffset ?? 0;
        _items = new System.Collections.ObjectModel.ObservableCollection<FileItem>(value);
        ApplyIconSize();
        ShowItems();
        EmptyText.Visibility = value.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (selected.Count > 0)
            Reselect(it => selected.Contains(it.FullPath));
        if (sv != null && offset > 0) Dispatcher.BeginInvoke(() => sv.ScrollToVerticalOffset(offset), DispatcherPriority.Loaded);
    }

    /// <summary>Makes shown match next (same order), keeping the rows of unchanged files; false (nothing touched) when
    /// so much changed that one swap is cheaper than many single-row updates.</summary>
    private static bool Patch(System.Collections.ObjectModel.ObservableCollection<FileItem> shown, IList<FileItem> next)
    {
        var fresh = new Dictionary<string, FileItem>(next.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var n in next) fresh[n.FullPath] = n;
        static bool Same(FileItem a, FileItem b) => a.Size == b.Size && a.ModifiedUtc == b.ModifiedUtc && a.Attributes == b.Attributes && string.Equals(a.Name, b.Name, StringComparison.Ordinal);
        int gone = shown.Count(s => !fresh.TryGetValue(s.FullPath, out var n) || !Same(s, n));
        if (gone + Math.Abs(next.Count - (shown.Count - gone)) > 200) return false;
        for (int i = shown.Count - 1; i >= 0; i--)
            if (!fresh.TryGetValue(shown[i].FullPath, out var n) || !Same(shown[i], n)) shown.RemoveAt(i);
        for (int i = 0; i < next.Count; i++)
        {
            if (i < shown.Count && string.Equals(shown[i].FullPath, next[i].FullPath, StringComparison.OrdinalIgnoreCase)) continue;
            // a kept row further down (something before it went or came): move it up rather than rebuild it
            int at = -1;
            for (int j = i + 1; j < shown.Count; j++) if (string.Equals(shown[j].FullPath, next[i].FullPath, StringComparison.OrdinalIgnoreCase)) { at = j; break; }
            if (at > 0) shown.Move(at, i); else shown.Insert(i, next[i]);
        }
        while (shown.Count > next.Count) shown.RemoveAt(shown.Count - 1);
        return true;
    }

    /// <summary>
    /// The list just lost keyboard focus. When its rows are rebuilt (new folder, another view: Large icons, Details…)
    /// the focused row goes away and focus lands nowhere, so Backspace / typing did nothing until a click. If nothing
    /// else took it and the window is still active, the list takes it back. Never in an inactive window: focusing
    /// there could pull it to the front.
    /// </summary>
    private void KeepKeyboardFocus()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (List.IsKeyboardFocusWithin || Window.GetWindow(this) is not { IsActive: true } || !IsVisible) return;
            if (Keyboard.FocusedElement is null || Keyboard.FocusedElement is Visual v && v.IsAncestorOf(List)) List.Focus();
        }, DispatcherPriority.Loaded);
    }

    internal static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is ScrollViewer sv) return sv;
            if (FindScrollViewer(c) is { } found) return found;
        }
        return null;
    }

    public string EmptyMessage { set => EmptyText.Text = value; }

    // ---------------------------------------------------------------- groups (Explorer's Group by)
    // Header rows sit in the list itself, so the tile panel keeps virtualizing; Items and SelectedItems only ever hold files.

    private Func<FileItem, (int Rank, string Label)>? _grouping;
    private HashSet<string> _collapsed = new(StringComparer.Ordinal);
    private HashSet<FileItem> _hidden = new();
    private Dictionary<GroupHeader, List<FileItem>> _groupItems = new();

    /// <summary>Which group each file is in (null = no groups).</summary>
    public Func<FileItem, (int Rank, string Label)>? Grouping
    {
        get => _grouping;
        set { _grouping = value; Regroup(); }
    }

    /// <summary>The closed groups' labels; the caller keeps one set per folder, so they stay closed when you come back.</summary>
    public void SetCollapsedGroups(HashSet<string> labels) => _collapsed = labels;

    public void CollapseAll()
    {
        if (_grouping == null || _items == null) return;
        foreach (var it in _items) _collapsed.Add(_grouping(it).Label);
        Regroup();
    }

    public void ExpandAll() { if (_collapsed.Count == 0) return; _collapsed.Clear(); Regroup(); }

    private void ToggleGroup(GroupHeader h)
    {
        if (!_collapsed.Remove(h.Label)) _collapsed.Add(h.Label);
        Regroup();
    }

    /// <summary>Shows _items; grouped, they're put in group order under a header row each, leaving out collapsed groups' files.</summary>
    private void ShowItems()
    {
        _hidden = new(); _groupItems = new();
        if (_items == null || _grouping == null) { List.ItemsSource = _items; return; }
        var groups = new Dictionary<(int Rank, string Label), List<FileItem>>();
        foreach (var it in _items)
        {
            var g = _grouping(it);
            if (!groups.TryGetValue(g, out var list)) groups[g] = list = new();
            list.Add(it);   // keeps the tab's sort inside each group
        }
        var ordered = new List<FileItem>(_items.Count);
        var shown = new List<object>(_items.Count + groups.Count);
        foreach (var (g, list) in groups.OrderBy(kv => kv.Key.Rank).ThenBy(kv => kv.Key.Label, StringComparer.CurrentCultureIgnoreCase))
        {
            bool collapsed = _collapsed.Contains(g.Label);
            var header = new GroupHeader(g.Label, list.Count, collapsed);
            _groupItems[header] = list;
            shown.Add(header);
            ordered.AddRange(list);
            if (collapsed) _hidden.UnionWith(list); else shown.AddRange(list);
        }
        _items = new System.Collections.ObjectModel.ObservableCollection<FileItem>(ordered);   // Items = the order on screen (Shell Windows reads it)
        List.ItemsSource = shown;
    }

    /// <summary>Shows the groups again (one opened or closed, or grouping changed), keeping the selection and scroll position.</summary>
    private void Regroup()
    {
        if (_items == null) return;
        var selected = SelectedItems;
        var sv = FindScrollViewer(List);
        double offset = sv?.VerticalOffset ?? 0;
        ShowItems();
        var was = new HashSet<FileItem>(selected);
        Reselect(was.Contains);
        if (sv != null && offset > 0) Dispatcher.BeginInvoke(() => sv.ScrollToVerticalOffset(offset), DispatcherPriority.Loaded);
    }

    /// <summary>Selects the shown files that were selected, and the header of a closed group whose files all were.</summary>
    private void Reselect(Func<FileItem, bool> wasSelected)
    {
        foreach (var it in _items!) if (wasSelected(it) && !_hidden.Contains(it)) List.SelectedItems.Add(it);
        foreach (var (h, files) in _groupItems) if (h.Collapsed && files.All(wasSelected)) List.SelectedItems.Add(h);
    }

    /// <summary>Selected files; a selected closed group's header stands for all its files.</summary>
    public IReadOnlyList<FileItem> SelectedItems
    {
        get
        {
            var list = List.SelectedItems.OfType<FileItem>().ToList();
            foreach (var h in List.SelectedItems.OfType<GroupHeader>()) if (h.Collapsed && _groupItems.TryGetValue(h, out var files)) list.AddRange(files);
            return list;
        }
    }
    public FileItem? SelectedItem => List.SelectedItem as FileItem ?? SelectedItems.FirstOrDefault();   // a closed group's header may come first
    public int Count => _items?.Count ?? 0;

    /// <summary>
    /// Makes <paramref name="item"/> the only selected item. Setting SelectedItem alone does nothing when the item is
    /// already the first selected one (usually a folder, since they sort first), which left the rest selected.
    /// </summary>
    private void SelectOnly(FileItem item)
    {
        if (List.SelectedItems.Count == 1 && ReferenceEquals(List.SelectedItem, item)) return;
        List.UnselectAll();
        List.SelectedItem = item;
    }

    public void SelectAll() => List.SelectAll();
    public void ClearSelection() => List.UnselectAll();
    public void FocusList()
    {
        List.Focus();
        if (List.SelectedItem == null && List.Items.OfType<FileItem>().FirstOrDefault() is { } first) List.SelectedItem = first;   // not a group header
        if (List.SelectedItem != null && List.ItemContainerGenerator.ContainerFromItem(List.SelectedItem) is ListViewItem c) c.Focus();
    }

    /// <summary>A list shown again after being hidden: the selected item scrolled into view, with the keys.</summary>
    /// <summary>The list's scroll position (details view: rows, icon views: pixels), kept while the viewer hides the list.</summary>
    public double ListScroll { get => FindScrollViewer(List)?.VerticalOffset ?? 0; set => FindScrollViewer(List)?.ScrollToVerticalOffset(value); }

    public void RevealSelected()
    {
        if (SelectedItem is not { } it) { FocusList(); return; }
        List.ScrollIntoView(it);
        FocusItem(it);
    }

    public void SelectItem(FileItem item, bool scroll = true)
    {
        SelectOnly(item);
        if (scroll) List.ScrollIntoView(item);
    }

    /// <summary>Selects the file (alone, or added to the selection), opening its group if that is closed. False if it isn't in the list.</summary>
    public bool SelectPath(string path, bool add = false)
    {
        var item = _items?.FirstOrDefault(i => string.Equals(i.FullPath, path, StringComparison.OrdinalIgnoreCase));
        if (item == null) return false;
        if (_hidden.Contains(item)) { _collapsed.Remove(_grouping!(item).Label); Regroup(); }
        if (add) { List.SelectedItems.Add(item); List.ScrollIntoView(item); } else SelectItem(item);
        FocusItem(item);
        return true;
    }

    private void FocusItem(FileItem item)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (List.ItemContainerGenerator.ContainerFromItem(item) is not ListViewItem c) return;
            // a window in the background (another program's "show in folder") gets the focus it restores when activated: Focus() would activate it
            if (Window.GetWindow(this) is { IsActive: false } w) FocusManager.SetFocusedElement(w, c); else c.Focus();
        }, DispatcherPriority.Loaded);
    }

    // ---------------------------------------------------------------- view / columns

    public ViewMode ViewMode
    {
        get => _viewMode;
        set { _viewMode = value; ApplyView(); }
    }

    public List<ColumnSpec> Columns
    {
        get => _columns;
        set { _columns = value; BuildColumns(); }
    }

    public bool ShowLocationColumn
    {
        get => _showLocation;
        set { _showLocation = value; BuildColumns(); }
    }

    /// <summary>Recycle Bin: always shows the original location, and the date column is the deletion time (kept out of saved columns).</summary>
    public bool RecycleBinView
    {
        get => _binView;
        set { if (_binView == value) return; _binView = value; BuildColumns(); }
    }
    private bool _binView;

    private string HeaderFor(string key) => (_binView, key) switch
    {
        (true, "Modified") => "Date deleted",
        (true, "Location") => "Original location",
        _ => AllColumns.First(c => c.Key == key).Header,
    };

    public void SetSort(string sortBy, bool descending)
    {
        _sortBy = sortBy; _sortDesc = descending;
        UpdateHeaderArrows();
    }

    private void ApplyView()
    {
        bool details = _viewMode is ViewMode.Details or ViewMode.List;
        int lines;
        (_iconPx, TileWidth, lines) = _viewMode switch
        {
            ViewMode.SmallIcons => (32, 96.0, 2),
            ViewMode.MediumIcons => (64, 116.0, 3),
            ViewMode.LargeIcons => (128, 170.0, 3),
            ViewMode.ExtraLargeIcons => (256, 272.0, 3),   // 256 icon + the tile's 12 px margin and padding, about Windows' spacing
            _ => (20, 110.0, 2),
        };
        // the tile fits the icon (+10 margin), whole lines of name (17 px each) and its own 12 px margin and padding, so a
        // name is never cut through a line: it ends in "…" instead (the tooltip has the whole path)
        NameHeight = lines * 17;
        TileHeight = _iconPx + 10 + NameHeight + 14;
        if (details)
        {
            List.View = Grid;
            List.ItemTemplate = null;
            List.ItemContainerStyleSelector = new RowStyles((Style)FindResource("DetailsItemStyle"), (Style)FindResource("GroupHeaderStyle"));
            List.ItemsPanel = (ItemsPanelTemplate)FindResource("DetailsPanel");
            ScrollViewer.SetHorizontalScrollBarVisibility(List, ScrollBarVisibility.Auto);
            BuildColumns();
        }
        else
        {
            List.View = null;
            List.ItemContainerStyleSelector = new RowStyles((Style)FindResource("TileItemStyle"), (Style)FindResource("GroupHeaderStyle"));
            List.ItemTemplate = (DataTemplate)FindResource("TileTemplate");
            List.ItemsPanel = (ItemsPanelTemplate)FindResource("TilePanel");
            ScrollViewer.SetHorizontalScrollBarVisibility(List, ScrollBarVisibility.Disabled);
        }
        ApplyIconSize();
    }

    private void ApplyIconSize()
    {
        if (_items == null) return;
        bool thumb = _viewMode is ViewMode.SmallIcons or ViewMode.MediumIcons or ViewMode.LargeIcons or ViewMode.ExtraLargeIcons;
        foreach (var it in _items) it.SetIconSize(_iconPx, thumb);
    }

    public static readonly (string Key, string Header, double Width)[] AllColumns =
    {
        ("Name", "Name", 340), ("Modified", "Date modified", 150), ("Type", "Type", 150), ("Size", "Size", 90),
        ("Created", "Date created", 150), ("Extension", "Extension", 80), ("Location", "Location", 320), ("Attributes", "Attributes", 80),
    };

    private void BuildColumns()
    {
        if (List.View != Grid) return;
        Grid.Columns.Clear();
        var specs = _columns.Count > 0 ? _columns : AllColumns.Take(4).Select(c => new ColumnSpec { Key = c.Key, Width = c.Width }).ToList();
        if (_viewMode == ViewMode.List) specs = new List<ColumnSpec> { new() { Key = "Name", Width = 600 } };
        var list = specs.ToList();
        if ((_showLocation || _binView) && !list.Any(c => c.Key == "Location")) list.Insert(1, new ColumnSpec { Key = "Location", Width = 320 });
        foreach (var spec in list)
        {
            var def = AllColumns.FirstOrDefault(c => c.Key == spec.Key);
            if (def.Key == null) continue;
            var header = new GridViewColumnHeader { Content = HeaderFor(spec.Key), Tag = spec.Key };
            header.Click += Header_Click;
            var col = new GridViewColumn { Header = header, Width = spec.Width > 20 ? spec.Width : def.Width };
            switch (spec.Key)
            {
                case "Name": col.CellTemplate = (DataTemplate)FindResource("NameCell"); break;
                case "Modified": col.DisplayMemberBinding = new System.Windows.Data.Binding("ModifiedText"); break;
                case "Created": col.DisplayMemberBinding = new System.Windows.Data.Binding("CreatedText"); break;
                case "Type": col.DisplayMemberBinding = new System.Windows.Data.Binding("TypeName"); break;
                case "Size":
                    col.DisplayMemberBinding = new System.Windows.Data.Binding("SizeText");
                    break;
                case "Extension": col.DisplayMemberBinding = new System.Windows.Data.Binding("Extension"); break;
                case "Location": col.DisplayMemberBinding = new System.Windows.Data.Binding("Location"); break;
                case "Attributes": col.DisplayMemberBinding = new System.Windows.Data.Binding("AttributesText"); break;
            }
            Grid.Columns.Add(col);
        }
        UpdateHeaderArrows();
    }

    private void UpdateHeaderArrows()
    {
        foreach (var col in Grid.Columns)
        {
            if (col.Header is not GridViewColumnHeader h) continue;
            string key = (string)h.Tag;
            string text = HeaderFor(key);
            h.Content = key.Equals(_sortBy, StringComparison.OrdinalIgnoreCase) ? text + (_sortDesc ? "  ˅" : "  ˄") : text;
        }
    }

    public List<ColumnSpec> SnapshotColumns()
        => Grid.Columns.Where(c => c.Header is GridViewColumnHeader).Select(c => new ColumnSpec { Key = (string)((GridViewColumnHeader)c.Header).Tag, Width = c.ActualWidth }).Where(c => c.Key != "Location" || _showLocation).ToList();

    private void Header_Click(object sender, RoutedEventArgs e)
    {
        if (sender is GridViewColumnHeader h && h.Tag is string key) SortRequested?.Invoke(key);
    }

    // ---------------------------------------------------------------- mouse

    private FileItem? ItemAt(Point p)
    {
        if (RowAt(p) is not { } row) return null;
        // details view: right of the last column is empty space, like Explorer (click clears / drag-selects, right-click = folder menu)
        if (_viewMode == ViewMode.Details && List.View == Grid && List.TranslatePoint(p, row).X > Grid.Columns.Sum(c => c.ActualWidth) + 4) return null;
        return row.DataContext as FileItem;
    }

    /// <summary>The row or tile under <paramref name="p"/>, its blank end in details view included.</summary>
    private ListViewItem? RowAt(Point p)
    {
        var hit = List.InputHitTest(p) as DependencyObject;
        while (hit != null && hit is not ListViewItem && hit != List) hit = VisualTreeHelper.GetParent(hit);
        return hit as ListViewItem;
    }

    private GroupHeader? HeaderAt(Point p)
    {
        var hit = List.InputHitTest(p) as DependencyObject;
        while (hit != null && hit is not ListViewItem && hit != List) hit = VisualTreeHelper.GetParent(hit);
        return (hit as ListViewItem)?.DataContext as GroupHeader;
    }

    private void List_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (RenamePopup.IsOpen) CommitRename();
        // a header: a click opens or closes its group (on release), a drag draws a selection box from it
        _marqueeHeader = HeaderAt(e.GetPosition(List));
        _pressedHeader = null;
        // Ctrl+click a header adds its group to the selection or takes it out; Shift+click extends the selection to the group
        if (_marqueeHeader != null && Keyboard.Modifiers is ModifierKeys.Control or ModifierKeys.Shift)
        {
            SelectGroup(_marqueeHeader, range: Keyboard.Modifiers == ModifierKeys.Shift);
            _marqueeHeader = null; e.Handled = true; return;
        }
        if (_marqueeHeader != null && List.SelectedItems.Contains(_marqueeHeader) && Keyboard.Modifiers == ModifierKeys.None && SelectedItems.Count > 0)
        {
            _pressedHeader = _marqueeHeader; _marqueeHeader = null;
            _dragStart = e.GetPosition(List); _pressedItem = null; _deferredSelect = false;
            e.Handled = true; return;
        }
        if (_marqueeHeader != null) { StartMarquee(e, null); e.Handled = true; return; }
        _dragStart = e.GetPosition(List);
        _pressedItem = ItemAt(_dragStart);
        _deferredSelect = false;
        _slowClick?.Stop();
        // not on a click that brought the window forward, nor on an item selected moments ago (clicking around quickly
        // on files kept landing in a rename): it must have been the selection for a second already
        // a click while the rename box is open only closes it (its focus loss commits), never reopens it
        _slowClickItem = _renaming == null && e.ClickCount == 1 && Keyboard.Modifiers == ModifierKeys.None && _pressedItem is { IsVirtual: false } pressed
            && List.SelectedItems.Count == 1 && ReferenceEquals(List.SelectedItem, pressed)
            && Window.GetWindow(this)?.IsActive == true && Environment.TickCount64 - _selectedAt >= 1000 ? pressed : null;
        if (_pressedItem == null)
        {
            // click on empty space: clear selection (unless on header / scrollbar) and start a drag-select
            var hit = List.InputHitTest(_dragStart) as DependencyObject;
            bool onHeader = false, onScroll = false;
            while (hit != null && hit != List) { if (hit is GridViewColumnHeader) onHeader = true; if (hit is ScrollBar) onScroll = true; hit = VisualTreeHelper.GetParent(hit); }
            if (onHeader || onScroll) return;
            if (Keyboard.Modifiers == ModifierKeys.None) List.UnselectAll();
            // details view, right of the last column: the row still lights up there, so a plain click selects it
            StartMarquee(e, IsDetails && Keyboard.Modifiers == ModifierKeys.None ? RowAt(_dragStart)?.DataContext as FileItem : null);
            return;
        }
        // details view: pressing a row's blank area right of the Name column starts a drag-select (Explorer behavior)
        if (IsDetails && Keyboard.Modifiers == ModifierKeys.None && Grid.Columns.Count > 1
            && List.ItemContainerGenerator.ContainerFromItem(_pressedItem) is ListViewItem row
            && e.GetPosition(row).X > Grid.Columns[0].ActualWidth + 8)
        {
            var rowItem = _pressedItem;
            _pressedItem = null; _slowClickItem = null;
            if (StartMarquee(e, rowItem)) e.Handled = true;
            return;
        }
        // keep multi-selection intact when pressing on an already-selected item (Explorer behavior)
        if (List.SelectedItems.Contains(_pressedItem) && Keyboard.Modifiers == ModifierKeys.None && List.SelectedItems.Count > 1)
        {
            _deferredSelect = true;
            e.Handled = true;
            if (List.ItemContainerGenerator.ContainerFromItem(_pressedItem) is ListViewItem c) c.Focus();
        }
    }

    private void List_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_marquee)
        {
            var rowItem = _marqueeMoved ? null : _marqueeRowItem;
            var header = _marqueeMoved ? null : _marqueeHeader;
            EndMarquee();
            if (rowItem != null) { SelectOnly(rowItem); FocusItem(rowItem); }   // plain click on a row's blank area
            if (header != null) ToggleGroup(header);
            e.Handled = true;
            return;
        }
        if (_pressedHeader != null) { var h = _pressedHeader; _pressedHeader = null; ToggleGroup(h); e.Handled = true; return; }   // pressed without dragging
        if (_deferredSelect && _pressedItem != null)
        {
            var item = ItemAt(e.GetPosition(List));
            if (item == _pressedItem) { SelectOnly(_pressedItem); }
        }
        // released on the item it was pressed on, with no drag in between (a drag clears _pressedItem)
        if (_slowClickItem != null && ReferenceEquals(_pressedItem, _slowClickItem) && ItemAt(e.GetPosition(List)) == _slowClickItem)
        {
            _slowClick ??= NewSlowClickTimer();
            _slowClick.Start();
        }
        else _slowClickItem = null;
        _deferredSelect = false;
        _pressedItem = null;
    }

    private DispatcherTimer NewSlowClickTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            var item = _slowClickItem; _slowClickItem = null;
            // still the only one selected, and nothing else started meanwhile
            if (item != null && _renaming == null && List.SelectedItems.Count == 1 && ReferenceEquals(List.SelectedItem, item) && Mouse.LeftButton == MouseButtonState.Released)
                BeginRename(item);
        };
        return t;
    }

    // ---------------------------------------------------------------- drag-select (rubber band)
    // Hits are computed from the panel's regular layout (row height / tile grid), not from realized
    // containers, so items scrolled out of view during the drag are selected too.

    private bool _marquee, _marqueeMoved;
    private Point _marqueeAnchor;                 // in content coordinates (scroll offset included)
    private FileItem? _marqueeRowItem;            // details view: press started on this row's blank area
    private GroupHeader? _marqueeHeader;          // press started on a group's header
    private HashSet<object> _marqueeBase = new();   // selection kept from before the drag (Ctrl/Shift), headers included
    private readonly DispatcherTimer _marqueeScroll = new() { Interval = TimeSpan.FromMilliseconds(40) };

    private bool IsDetails => _viewMode is ViewMode.Details or ViewMode.List;

    private Panel? ItemsHost() => FindChild<Panel>(List, p => p.IsItemsHost);

    private static T? FindChild<T>(DependencyObject root, Func<T, bool> match) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t && match(t)) return t;
            if (FindChild(c, match) is { } found) return found;
        }
        return null;
    }

    private static double RowHeight(Panel panel) => panel.Children.OfType<ListViewItem>().FirstOrDefault(r => r.DataContext is FileItem)?.ActualHeight is > 0 and var h ? h : 28;

    /// <summary>Scroll position in pixels. Details view scrolls by item, so its vertical offset is rows × row height.</summary>
    private Vector ScrollOffset(Panel panel) => panel is IScrollInfo si
        ? new Vector(si.HorizontalOffset, IsDetails ? si.VerticalOffset * RowHeight(panel) : si.VerticalOffset)
        : default;

    private bool StartMarquee(MouseButtonEventArgs e, FileItem? rowItem)
    {
        var panel = ItemsHost();
        if (panel == null) return false;
        _marqueeAnchor = e.GetPosition(panel) + ScrollOffset(panel);
        _marqueeBase = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)
            ? new HashSet<object>(List.SelectedItems.Cast<object>()) : new();
        _marqueeRowItem = rowItem;
        _marquee = true; _marqueeMoved = false;
        List.Focus();
        List.CaptureMouse();
        return true;
    }

    private void UpdateMarquee()
    {
        var panel = ItemsHost();
        if (panel == null) { EndMarquee(); return; }
        var off = ScrollOffset(panel);
        var cur = Mouse.GetPosition(panel) + off;
        if (!_marqueeMoved)
        {
            if (Math.Abs(cur.X - _marqueeAnchor.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(cur.Y - _marqueeAnchor.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _marqueeMoved = true;
            if (_marqueeRowItem != null) List.UnselectAll();
        }
        var r = new Rect(_marqueeAnchor, cur);

        // items under the rectangle, by layout position
        var hits = new HashSet<object>();
        int n = List.Items.Count;
        if (IsDetails)
        {
            double rh = RowHeight(panel);
            int a = Math.Max(0, (int)Math.Floor(r.Top / rh)), b = Math.Min(n - 1, (int)Math.Floor(r.Bottom / rh));
            for (int i = a; i <= b; i++) AddHit(hits, List.Items[i]);
        }
        else if (panel is VirtualizingWrapPanel wp)
            foreach (int i in wp.ItemsIn(r)) if (i < n) AddHit(hits, List.Items[i]);

        // Ctrl toggles against the earlier selection, Shift adds to it, no modifier replaces it
        var want = new HashSet<object>(_marqueeBase);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) want.SymmetricExceptWith(hits); else want.UnionWith(hits);
        var sel = List.SelectedItems;
        for (int i = sel.Count - 1; i >= 0; i--) if (!want.Contains(sel[i]!)) sel.RemoveAt(i);
        var have = new HashSet<object>(sel.Cast<object>());
        foreach (var it in want) if (!have.Contains(it)) sel.Add(it);

        // draw the rectangle (viewport coordinates, clipped to the item area)
        var view = Rect.Intersect(new Rect(r.TopLeft - off, r.BottomRight - off), new Rect(0, 0, panel.ActualWidth, panel.ActualHeight));
        if (view.IsEmpty) { MarqueeRect.Visibility = Visibility.Collapsed; return; }
        var tl = panel.TranslatePoint(view.TopLeft, Overlay);
        Canvas.SetLeft(MarqueeRect, tl.X); Canvas.SetTop(MarqueeRect, tl.Y);
        MarqueeRect.Width = view.Width; MarqueeRect.Height = view.Height;
        MarqueeRect.Visibility = Visibility.Visible;
    }

    /// <summary>A file the box touches, or a group's header and its shown files (a closed group's header stands for its files).</summary>
    private void AddHit(HashSet<object> hits, object? row)
    {
        if (row is FileItem it) hits.Add(it);
        else if (row is GroupHeader h && _groupItems.TryGetValue(h, out var files)) { hits.Add(h); foreach (var f in files) if (!_hidden.Contains(f)) hits.Add(f); }
    }

    /// <summary>A group's header and its files in or out of the selection (Ctrl+click), or with <paramref name="range"/> every row
    /// from the selection through that group (Shift+click; just the group when nothing is selected).</summary>
    private void SelectGroup(GroupHeader h, bool range)
    {
        var items = List.Items; var sel = List.SelectedItems;
        int start = items.IndexOf(h), end = start;
        if (start < 0) return;
        while (end + 1 < items.Count && items[end + 1] is not GroupHeader) end++;
        var hits = new HashSet<object>();
        if (range)
        {
            var selected = new HashSet<object>(sel.Cast<object>());
            int lo = start, hi = end;
            for (int i = 0; i < items.Count; i++) if (selected.Contains(items[i]!)) { lo = Math.Min(lo, i); hi = Math.Max(hi, i); }
            for (int i = lo; i <= hi; i++) AddHit(hits, items[i]);
        }
        else
        {
            AddHit(hits, h);
            if (sel.Contains(h)) { foreach (var o in hits) sel.Remove(o); return; }
        }
        var have = new HashSet<object>(sel.Cast<object>());
        foreach (var o in hits) if (!have.Contains(o)) sel.Add(o);
        List.Focus();
    }

    /// <summary>Scrolls while the pointer is held above or below the list during a drag-select.</summary>
    private void MarqueeAutoScroll()
    {
        if (!_marquee || ItemsHost() is not { } panel || FindScrollViewer(List) is not { } sv) { _marqueeScroll.Stop(); return; }
        double y = Mouse.GetPosition(panel).Y;
        if (y < 0) sv.LineUp(); else if (y > panel.ActualHeight) sv.LineDown(); else { _marqueeScroll.Stop(); return; }
        List.UpdateLayout();
        UpdateMarquee();
    }

    private void EndMarquee()
    {
        if (!_marquee) return;
        _marquee = false;
        _marqueeScroll.Stop();
        MarqueeRect.Visibility = Visibility.Collapsed;
        if (List.IsMouseCaptured) List.ReleaseMouseCapture();
    }

    private void List_MouseMove(object sender, MouseEventArgs e)
    {
        if (_marquee)
        {
            if (e.LeftButton != MouseButtonState.Pressed) { EndMarquee(); return; }
            UpdateMarquee();
            if (ItemsHost() is { } host && (e.GetPosition(host).Y < 0 || e.GetPosition(host).Y > host.ActualHeight)) _marqueeScroll.Start();
            return;
        }
        if (e.LeftButton != MouseButtonState.Pressed) { _pressedHeader = null; return; }
        if (_pressedItem == null && _pressedHeader == null) return;
        var pos = e.GetPosition(List);
        if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(pos.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _pressedHeader = null;
        if (_pressedItem != null && !List.SelectedItems.Contains(_pressedItem)) SelectOnly(_pressedItem);
        if (SelectedItems.Where(i => i.IsDevice && !i.IsDirectory).ToList() is { Count: > 0 } phone)
        {
            // a phone's files: offered by name, each copied off the phone only when the drop asks for it
            _pressedItem = null; _deferredSelect = false;
            var pic = Platform.ShellDrag.Picture(phone.Select(i => (i.FullPath, false, i.ModifiedUtc.Ticks)).ToList());
            Platform.ShellDrag.DoVirtualDragDrop(List, phone.Select(i => new Platform.ShellDrag.VirtualFile(i.Name, i.Size, i.ModifiedUtc, () => Core.Shell.WpdService.LocalCopy(i.FullPath))).ToList(), pic);
            return;
        }
        var paths =SelectedItems.Where(i => !i.IsVirtual && !i.IsDevice).Select(i => i.FullPath).ToArray();
        _pressedItem = null; _deferredSelect = false;
        if (paths.Length == 0) return;
        var effects = DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link;
        // shortcut: extracts before the drag starts, so a big entry holds the window for a moment; a delayed-render IDataObject would avoid that
        try { if (Core.Shell.ZipFolder.Extract(paths) is { } extracted) { paths = extracted; effects = DragDropEffects.Copy; } } catch (Exception ex) { Platform.Log.Warn("Zip drag: " + ex.Message); return; }
        var picture = Platform.ShellDrag.Picture(SelectedItems.Where(i => !i.IsVirtual).Select(i => (i.FullPath, i.IsDirectory, i.ModifiedUtc.Ticks)).ToList());
        if (Platform.ShellDrag.DoDragDrop(List, paths, effects, picture)) return;   // a picture like Explorer's, from saved thumbnails
        var data = new DataObject(DataFormats.FileDrop, paths);
        try { Platform.UiWatchdog.Drag(() => DragDrop.DoDragDrop(List, data, effects)); } catch { }
    }

    private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        var p = e.GetPosition(List);
        var item = ItemAt(p) ?? (IsDetails ? RowAt(p)?.DataContext as FileItem : null);   // details: the row's blank end opens it too, as a click there selects it
        if (item == null) return;
        // icon views: double-clicking the name renames (the picture still opens), as the name is its own target there
        if (_viewMode is not (ViewMode.Details or ViewMode.List) && e.OriginalSource is TextBlock { DataContext: FileItem f } && f == item && !item.IsVirtual)
        {
            SelectOnly(item);
            e.Handled = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () => BeginRename(item));   // after the click, so its mouse-up can't take focus from the box
            return;
        }
        // an open, not a drag: the second press armed one, and the Full window moving the list under the held button started it
        _pressedItem = null; _pressedHeader = null; _deferredSelect = false;
        // and let go of the mouse: WPF's ListBox holds it from the press and selects whatever passes under the held button,
        // so the Full window shrinking the list away selected (and showed) another file ~60 ms later
        if (List.IsMouseCaptureWithin) Mouse.Capture(null);
        ItemActivated?.Invoke(item);
    }

    private void List_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var item = ItemAt(e.GetPosition(List));
        if (item != null && !List.SelectedItems.Contains(item)) SelectOnly(item);
        if (item == null) List.UnselectAll();
        ContextMenuRequested?.Invoke(SelectedItems, item == null);
        e.Handled = true;
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedAt = Environment.TickCount64;
        SelectionChanged?.Invoke();
    }

    // ---------------------------------------------------------------- keyboard

    private void List_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (RenamePopup.IsOpen) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;   // with Alt held WPF reports Key.System
        // Hub → Shortcuts bindings (Explorer's window takes its own ones first; the Hub's results list has only these)
        string? cmd = FileHub.Core.Settings.Shortcuts.Match(FileHub.UI.Common.ListEditorWindow.FormatGesture(Keyboard.Modifiers, key),
            "properties", "open", "permanentdelete", "delete", "rename", "refresh", "uplist", "copy", "cut", "paste", "selectall", "newfolder", "up", "back", "forward");
        if (cmd == null) return;
        if (cmd == "uplist") cmd = "up";
        e.Handled = true;
        if (cmd == "open") { if (SelectedItem != null) ItemActivated?.Invoke(SelectedItem); return; }
        if (cmd == "rename" && SelectedItems.Count <= 1) { BeginRename(SelectedItem); return; }   // several: the page's batch rename
        if (cmd == "selectall") { SelectAll(); return; }
        CommandRequested?.Invoke(cmd);
    }

    /// <summary>The user is typing a name to jump to it (a Space now is part of the name, not play/pause).</summary>
    public bool TypingAhead => _typeAhead.Length > 0 && (DateTime.UtcNow - _typeAheadAt).TotalMilliseconds <= 900;

    private void List_TextInput(object sender, TextCompositionEventArgs e)
    {
        if (RenamePopup.IsOpen || _items == null || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
        if ((DateTime.UtcNow - _typeAheadAt).TotalMilliseconds > 900) _typeAhead.Clear();
        _typeAheadAt = DateTime.UtcNow;
        _typeAhead.Append(e.Text);
        string prefix = _typeAhead.ToString();
        int start = _typeAhead.Length == 1 && SelectedItem is { } cur ? _items.IndexOf(cur) + 1 : 0;
        for (int n = 0; n < _items.Count; n++)
        {
            int i = (start + n) % _items.Count;
            if (!_hidden.Contains(_items[i]) && _items[i].DisplayName.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase))
            {
                SelectOnly(_items[i]); List.ScrollIntoView(_items[i]); FocusItem(_items[i]);
                break;
            }
        }
        e.Handled = true;
    }

    // ---------------------------------------------------------------- rename

    public void BeginRename(FileItem? item)
    {
        item ??= SelectedItem;
        if (item == null || item.IsVirtual) return;
        List.ScrollIntoView(item);
        List.UpdateLayout();
        if (List.ItemContainerGenerator.ContainerFromItem(item) is not ListViewItem container) return;
        _renaming = item;
        RenamePopup.PlacementTarget = container;
        bool rows = _viewMode is ViewMode.Details or ViewMode.List;
        if (rows)
        {
            RenamePopup.HorizontalOffset = 36;
            RenamePopup.VerticalOffset = 1;
            RenameBox.Width = double.NaN;
            RenameBox.MinWidth = Math.Max(160, (Grid.Columns.FirstOrDefault()?.ActualWidth ?? 300) - 40);
        }
        else
        {
            // like Explorer: a box the tile's width, over the name, text centred and wrapping
            var name = FindChild<TextBlock>(container, t => t.DataContext == item && t.Text == item.DisplayName);
            RenamePopup.HorizontalOffset = 4;
            RenamePopup.VerticalOffset = name != null ? name.TranslatePoint(new Point(0, 0), container).Y - 3 : container.ActualHeight - 44;
            RenameBox.MinWidth = 0;
            RenameBox.Width = Math.Max(60, container.ActualWidth - 8);
        }
        RenameBox.TextAlignment = rows ? TextAlignment.Left : TextAlignment.Center;
        RenameBox.TextWrapping = rows ? TextWrapping.NoWrap : TextWrapping.Wrap;
        RenameBox.Text = item.Name;
        RenamePopup.IsOpen = true;
        RenameBox.Focus();
        int dot = item.IsDirectory ? -1 : item.Name.LastIndexOf('.');
        RenameBox.Select(0, dot > 0 ? dot : item.Name.Length);
    }

    private void RenameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; CommitRename(); }
        else if (e.Key == Key.Escape) { e.Handled = true; CancelRename(); }
    }

    private void RenameBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e) { if (RenamePopup.IsOpen) CommitRename(); }

    private void CommitRename()
    {
        var item = _renaming; _renaming = null;
        RenamePopup.IsOpen = false;
        string newName = RenameBox.Text.Trim();
        if (item != null && newName.Length > 0 && !string.Equals(newName, item.Name, StringComparison.Ordinal)) RenameCommitted?.Invoke(item, newName);
        FocusList();
    }

    private void CancelRename() { _renaming = null; RenamePopup.IsOpen = false; FocusList(); }

    // ---------------------------------------------------------------- drop

    private void List_DragOver(object sender, DragEventArgs e)
    {
        // an image or file from a browser (or a mail, or inside a zip) has no file on disk: it's written into the folder
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) && VirtualDrop.Has(e.Data) && CurrentFolder != null && !CurrentFolder.StartsWith("::"))
        {
            e.Effects = DragDropEffects.Copy; e.Handled = true;
            var under = ItemAt(e.GetPosition(List));   // light the folder it would go into, as for a file from disk
            DropHighlight.Show(under is { IsDirectory: true, IsVirtual: false } ? List.ItemContainerGenerator.ContainerFromItem(under) : null);
            return;
        }
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || CurrentFolder == null || CurrentFolder.StartsWith("::"))
        {
            e.Effects = DragDropEffects.None; e.Handled = true; return;
        }
        var target = DropTarget(e);
        var files = (string[])e.Data.GetData(DataFormats.FileDrop);
        bool ctrl = e.KeyStates.HasFlag(DragDropKeyStates.ControlKey);
        e.Effects = FileOperations.DropEffect(files, target, e.KeyStates);
        // dropping into the folder it came from is a no-op
        if (files.Any(f => string.Equals(Path.GetDirectoryName(f), target, StringComparison.OrdinalIgnoreCase)) && !ctrl) e.Effects = DragDropEffects.None;
        if (FileOperations.TargetInsideSource(files, target)) e.Effects = DragDropEffects.None;
        // light the folder it would go into (none when it goes into the open folder itself)
        var over = ItemAt(e.GetPosition(List));
        DropHighlight.Show(e.Effects != DragDropEffects.None && over is { IsDirectory: true, IsVirtual: false } ? List.ItemContainerGenerator.ContainerFromItem(over) : null);
        e.Handled = true;
    }

    private void List_DragLeave(object sender, DragEventArgs e) => DropHighlight.Show(null);

    private string DropTarget(DragEventArgs e)
    {
        var item = ItemAt(e.GetPosition(List));
        return item != null && item.IsDirectory && !item.IsVirtual ? item.FullPath : CurrentFolder!;
    }

    private void List_Drop(object sender, DragEventArgs e)
    {
        DropHighlight.Show(null);
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) && VirtualDrop.Has(e.Data) && CurrentFolder != null && !CurrentFolder.StartsWith("::"))
        {
            VirtualDrop.Save(e.Data, DropTarget(e));
            e.Handled = true;
            return;
        }
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || CurrentFolder == null) return;
        var files = (string[])e.Data.GetData(DataFormats.FileDrop);
        string target = DropTarget(e);
        // decided again here: WPF hands Drop the source's allowed effects, not what DragOver chose (so a drag to another drive moved)
        bool move = FileOperations.DropMoves(files, target, e.KeyStates);
        if (e.Effects == DragDropEffects.None || FileOperations.TargetInsideSource(files, target)) return;
        FilesDropped?.Invoke(files, target, move);
        e.Handled = true;
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        // Ctrl+wheel cycles view sizes like Explorer
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            CommandRequested?.Invoke(e.Delta > 0 ? "zoomin" : "zoomout");
            e.Handled = true;
        }
        base.OnPreviewMouseWheel(e);
    }
}

/// <summary>A group's header row in a grouped file list.</summary>
public sealed class GroupHeader(string label, int count, bool collapsed)
{
    public string Label { get; } = label;
    public string Title { get; } = $"{label} ({count})";
    public bool Collapsed { get; } = collapsed;
    public string Chevron => Collapsed ? "\uE76C" : "\uE70D";
    public double Opacity => 1;   // the row styles bind it
}

/// <summary>Header rows get their own style; files get the view's.</summary>
internal sealed class RowStyles(Style item, Style header) : StyleSelector
{
    public override Style SelectStyle(object item1, DependencyObject container) => item1 is GroupHeader ? header : item;
}
