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

/// <summary>The file list's groups (Explorer's Group by): header rows, collapsing, and their row styles.</summary>
public partial class FileListControl
{
    // ---------------------------------------------------------------- groups (Explorer's Group by)
    // Header rows sit in the list itself, so the tile panel keeps virtualizing; Items and SelectedItems only ever hold files.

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

    /// <summary>Selects exactly the items <paramref name="which"/> says, in one change: added one by one, 2,000 took a third of a second.</summary>
    public void SelectWhere(Func<FileItem, bool> which)
    {
        if (_items == null) return;
        // a closed group's header stands for all its files: opened when it holds some of them
        if (_groupItems.Where(g => g.Key.Collapsed && g.Value.Any(which)).Select(g => g.Key.Label).ToList() is { Count: > 0 } closed) { _collapsed.ExceptWith(closed); Regroup(); }
        SetSelectedItems(List, _items.Where(which).ToList());
    }

    /// <summary>ListBox's own way to select many at once, which it keeps for classes made from it.</summary>
    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method)]
    private static extern bool SetSelectedItems(ListBox list, System.Collections.IEnumerable items);

    /// <summary>Selects the shown files that were selected, and the header of a closed group whose files all were.</summary>
    private void Reselect(Func<FileItem, bool> wasSelected)
    {
        foreach (var it in _items!) if (wasSelected(it) && !_hidden.Contains(it)) List.SelectedItems.Add(it);
        foreach (var (h, files) in _groupItems) if (h.Collapsed && files.All(wasSelected)) List.SelectedItems.Add(h);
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
