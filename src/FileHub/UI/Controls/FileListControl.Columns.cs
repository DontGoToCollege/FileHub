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

/// <summary>The file list's view modes and Details columns (headers, sort arrows, icon size).</summary>
public partial class FileListControl
{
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

    public void SetSort(string sortBy, bool descending) => SetSort(Core.Search.SortLevel.Of(sortBy, descending));

    public void SetSort(IReadOnlyList<Core.Search.SortLevel> sort)
    {
        _sort = sort;
        UpdateHeaderArrows();
    }

    private void ApplyView()
    {
        bool details = _viewMode is ViewMode.Details or ViewMode.List;
        int lines;
        (_iconDip, TileWidth, lines) = _viewMode switch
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
        TileHeight = _iconDip + 10 + NameHeight + 14;
        // Extra large: the panel fits the tile to its width; its scrollbar always has its room (unseen with nothing to
        // scroll), so the bar coming and going can't change the tile and back again
        bool fit = _viewMode == ViewMode.ExtraLargeIcons;
        VirtualizingWrapPanel.SetPictureSize(List, _iconDip);
        List.SetValue(VirtualizingWrapPanel.FitWidthProperty, fit);
        ScrollViewer.SetVerticalScrollBarVisibility(List, fit ? ScrollBarVisibility.Visible : ScrollBarVisibility.Auto);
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
        ItemsHost()?.InvalidateMeasure();   // Extra large: the same view set again put PictureSize back to 256; the panel refits it
        QueueSharpen();
    }

    private void ApplyIconSize()
    {
        if (_items == null) return;
        bool thumb = _viewMode is ViewMode.SmallIcons or ViewMode.MediumIcons or ViewMode.LargeIcons or ViewMode.ExtraLargeIcons;
        double scale = Sizing.ScaleOf(this);
        foreach (var it in _items) it.SetIconSize(_iconDip, thumb, scale);
    }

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
            if (def.Key == null || spec.Key == "Space" && (_showLocation || _binView)) continue;   // no drive space in search results
            var header = new GridViewColumnHeader { Content = HeaderFor(spec.Key), Tag = spec.Key };
            header.Click += Header_Click;
            var col = new GridViewColumn { Header = header, Width = spec.Width > 20 ? spec.Width : def.Width };
            switch (spec.Key)
            {
                case "Name": col.CellTemplate = (DataTemplate)FindResource("NameCell"); break;
                case "Space": col.CellTemplate = (DataTemplate)FindResource("SpaceCell"); break;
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
            for (int i = 0; i < _sort.Count; i++)
                if (key.Equals(_sort[i].Key, StringComparison.OrdinalIgnoreCase) || key == "Name" && _sort[i].Key == "Drive")
                {
                    text += (_sort[i].Descending ? "  ˅" : "  ˄") + (_sort.Count > 1 ? $" {i + 1}" : "");
                    break;
                }
            h.Content = text;
        }
    }

    public List<ColumnSpec> SnapshotColumns()
    {
        var list = Grid.Columns.Where(c => c.Header is GridViewColumnHeader).Select(c => new ColumnSpec { Key = (string)((GridViewColumnHeader)c.Header).Tag, Width = c.ActualWidth }).Where(c => c.Key != "Location" || _showLocation).ToList();
        // Space is hidden while searching This PC: still one of its columns
        if ((_showLocation || _binView) && _columns.FirstOrDefault(c => c.Key == "Space") is { } space) list.Add(space);
        return list;
    }

    private void Header_Click(object sender, RoutedEventArgs e)
    {
        if (sender is GridViewColumnHeader h && h.Tag is string key) SortRequested?.Invoke(key, KeyInput.Modifiers);
    }
}
