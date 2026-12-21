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

/// <summary>The file list's drag-select (rubber band) and group header selection.</summary>
public partial class FileListControl
{
    // ---------------------------------------------------------------- drag-select (rubber band)
    // Hits are computed from the panel's regular layout (row height / tile grid), not from realized
    // containers, so items scrolled out of view during the drag are selected too.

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
}
