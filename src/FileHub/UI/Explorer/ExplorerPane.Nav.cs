using FileHub.Platform;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Core.Indexing;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.UI.Common;
using FileHub.UI.Controls;

namespace FileHub.UI.Explorer;

/// <summary>The Explorer pane's navigation tree: drives, phones, saved searches, tags and drive sleep marks.</summary>
public partial class ExplorerPane
{
    // ------------------------------------------------------------------ nav tree

    private const string SavedSearchPrefix = "::search:";

    private void RefreshDriveSleep()
    {
        var drives = _navRoots.Where(r => r.Path == ExplorerTab.ThisPcPath).SelectMany(r => r.Children).ToList();
        Task.Run(() => drives.Select(d => DriveState.IsAsleep(d.Path)).ToList()).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully) for (int i = 0; i < drives.Count; i++) drives[i].Asleep = t.Result[i];
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void BuildNavTree()
    {
        _navRoots.Clear();
        foreach (var (name, path) in KnownFolders.UserFolders())
        {
            var n = new NavNode { Name = name, Path = path }; n.AddPlaceholder(); _navRoots.Add(n);
        }
        foreach (var p in AppSettings.Current.Explorer.QuickAccess)
        {
            if (!ExplorerTab.FolderExists(p)) continue;
            var n = new NavNode { Name = Path.GetFileName(p.TrimEnd('\\')) is { Length: > 0 } nm ? nm : p, Path = p }; n.AddPlaceholder(); _navRoots.Add(n);
        }
        if (SavedSearchesNode() is { } saved) _navRoots.Add(saved);
        if (TagsNode() is { } tags) _navRoots.Add(tags);
        var pc = new NavNode { Name = "This PC", Path = ExplorerTab.ThisPcPath, Glyph = "" };
        foreach (var n in PcChildren(Core.Shell.PortableDevices.LastPhones)) pc.Children.Add(n);
        pc.IsExpanded = true;
        _navRoots.Add(pc);
        _navRoots.Add(new NavNode { Name = "Network", Path = NetworkPlaces.NetworkPath, Glyph = "\uE968", HasChildrenOnDisk = false });
        ReadPhones();
    }

    /// <summary>Asks Windows for the phones off the window's thread (the tree shows the ones last found meanwhile).</summary>
    private void ReadPhones() => Task.Run(() =>
    {
        try { var phones = Core.Shell.PortableDevices.Phones(); Dispatcher.BeginInvoke(() => ShowPhones(phones)); }
        catch (Exception e) { Platform.Log.Warn("Nav portable devices: " + e.Message); }
    });

    /// <summary>Brings This PC's phones up to date, touching nothing when they're already the ones shown.</summary>
    private void ShowPhones(List<(string Id, string Name)> phones)
    {
        if (_navRoots.FirstOrDefault(n => n.Path == ExplorerTab.ThisPcPath) is not { } pc) return;
        var shown = pc.Children.Where(c => Core.Shell.WpdService.IsWpd(c.Path)).ToList();
        var gone = shown.Where(c => !phones.Any(p => c.Path == ExplorerTab.WpdPrefix + p.Id)).ToList();
        var added = phones.Where(p => !shown.Any(c => c.Path == ExplorerTab.WpdPrefix + p.Id)).ToList();
        if (gone.Count == 0 && added.Count == 0) return;
        foreach (var n in gone) pc.Children.Remove(n);
        foreach (var (id, name) in added) pc.Children.Add(PhoneNode(id, name));
        UpdateNavSelection();   // a tab reopened on a phone gets its row picked
    }

    private static NavNode PhoneNode(string id, string name)
    {
        var n = new NavNode { Name = name, Path = ExplorerTab.WpdPrefix + id, Glyph = "" }; n.AddPlaceholder(); return n;
    }

    /// <summary>This PC's drives, then the phones given.</summary>
    private static List<NavNode> PcChildren(List<(string Id, string Name)> phones)
    {
        var list = new List<NavNode>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!ExplorerTab.DriveReady(d)) continue;
                var n = new NavNode { Name = ExplorerTab.DriveLabel(d.RootDirectory.FullName), Path = d.RootDirectory.FullName }; n.AddPlaceholder(); list.Add(n);
            }
            catch { }
        }
        foreach (var (id, name) in phones) list.Add(PhoneNode(id, name));
        return list;
    }

    /// <summary>A device plugged in or out: This PC's drives and phones are brought up to date in place, so folders open
    /// under the drives that stayed stay open.</summary>
    private void RefreshDevices(List<(string Id, string Name)> phones)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => RefreshDevices(phones)); return; }
        if (_navRoots.FirstOrDefault(n => n.Path == ExplorerTab.ThisPcPath) is not { } pc) return;
        var fresh = PcChildren(phones);
        for (int i = pc.Children.Count - 1; i >= 0; i--) if (!fresh.Any(f => f.Path == pc.Children[i].Path)) pc.Children.RemoveAt(i);
        for (int i = 0; i < fresh.Count; i++) if (i >= pc.Children.Count || pc.Children[i].Path != fresh[i].Path) pc.Children.Insert(i, fresh[i]);
        if (Tab.Path is ExplorerTab.ThisPcPath or ExplorerTab.HomePath) Tab.Refresh();
    }

    private static NavNode? SavedSearchesNode()
    {
        if (AppSettings.Current.Search.Saved.Count == 0) return null;
        var saved = new NavNode { Name = "Saved searches", Glyph = "\uE728", HasChildrenOnDisk = false, IsExpanded = true };
        foreach (var sv in AppSettings.Current.Search.Saved)
            saved.Children.Add(new NavNode { Name = sv.Name, Path = SavedSearchPrefix + sv.Query, Glyph = "\uE721", HasChildrenOnDisk = false });
        return saved;
    }

    private static NavNode? TagsNode()
    {
        var counts = Tags.Counts();
        if (counts.Count == 0) return null;
        var node = new NavNode { Name = "Tags", Glyph = "\uE8EC", HasChildrenOnDisk = false, IsExpanded = true };
        foreach (var (name, count) in counts)
            node.Children.Add(new NavNode { Name = $"{name} ({count})", Path = Tags.PlacePrefix + name, Glyph = "\uE8EC", HasChildrenOnDisk = false });
        return node;
    }

    /// <summary>Swaps in a fresh "Tags" node after a tag changes, keeping its place (just above This PC when new).</summary>
    private void RefreshTags()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(RefreshTags); return; }
        int i = -1;
        for (int k = 0; k < _navRoots.Count; k++) if (_navRoots[k].Path.Length == 0 && _navRoots[k].Name == "Tags") i = k;
        if (i >= 0) _navRoots.RemoveAt(i);
        else { i = _navRoots.Count - 1; while (i > 0 && _navRoots[i].Path != ExplorerTab.ThisPcPath) i--; }
        if (TagsNode() is { } t) _navRoots.Insert(i, t);
        if (Tab.Path.StartsWith(Tags.PlacePrefix)) Tab.Refresh();
    }

    /// <summary>Swaps in a fresh "Saved searches" node (just above This PC), leaving the rest of the tree as it is.</summary>
    private void RefreshSavedSearches()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(RefreshSavedSearches); return; }
        int i = -1;
        for (int k = 0; k < _navRoots.Count; k++) if (_navRoots[k].Path.Length == 0 && _navRoots[k].Name == "Saved searches") i = k;
        if (i >= 0) _navRoots.RemoveAt(i);
        else { i = _navRoots.Count - 1; while (i > 0 && _navRoots[i].Path != ExplorerTab.ThisPcPath) i--; }   // above Libraries / This PC
        if (SavedSearchesNode() is { } saved) _navRoots.Insert(i, saved);
    }

    private void NavTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_suppressNav || e.NewValue is not NavNode n || n.IsHeader || n.Path.Length == 0) return;
        if (n.Path.StartsWith(SavedSearchPrefix))
        {
            // after the click has finished: shown during it, the Hub went behind this window again
            string q = n.Path[SavedSearchPrefix.Length..];
            Dispatcher.BeginInvoke(() => { UpdateNavSelection(); App.ShowHub(q); }, DispatcherPriority.ApplicationIdle);
            return;
        }
        if (!string.Equals(n.Path, Tab.Path, StringComparison.OrdinalIgnoreCase)) Tab.Navigate(n.Path);
    }

    private void UpdateNavSelection()
    {
        _suppressNav = true;
        try
        {
            var node = FindNode(_navRoots, Tab.Path);
            foreach (var n in AllNodes(_navRoots)) if (n.IsSelected && n != node) n.IsSelected = false;
            if (node != null) node.IsSelected = true;
        }
        finally { _suppressNav = false; }
    }

    private static NavNode? FindNode(IEnumerable<NavNode> nodes, string path)
    {
        foreach (var n in nodes)
        {
            if (string.Equals(n.Path, path, StringComparison.OrdinalIgnoreCase)) return n;
            var f = FindNode(n.Children, path);
            if (f != null) return f;
        }
        return null;
    }

    private static IEnumerable<NavNode> AllNodes(IEnumerable<NavNode> nodes)
    {
        foreach (var n in nodes) { yield return n; foreach (var c in AllNodes(n.Children)) yield return c; }
    }

    private void NavTree_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject d) return;
        var tvi = FindAncestor<TreeViewItem>(d);
        if (tvi?.DataContext is not NavNode n || n.Path.StartsWith("::") || n.Path.Length == 0) return;
        _suppressNav = true; n.IsSelected = true; _suppressNav = false;
        ShowTreeMenu(n, tvi);
        e.Handled = true;
    }

    /// <summary>--menu open tree (test mode): the menu of the folder picked in the tree.</summary>
    public void TestTreeMenu()
    {
        static bool Real(NavNode n) => !n.Path.StartsWith("::") && n.Path.Length > 0;
        static IEnumerable<NavNode> Under(NavNode n) => n.Children.OfType<NavNode>().SelectMany(Under).Prepend(n);
        var all = NavTree.Items.OfType<NavNode>().SelectMany(Under);
        if ((NavTree.SelectedItem is NavNode picked && Real(picked) ? picked : all.FirstOrDefault(Real)) is { } node) ShowTreeMenu(node, NavTree);
    }

    private void ShowTreeMenu(NavNode n, UIElement at)
    {
        var item = FileItem.FromPath(n.Path);
        var menu = ContextMenuBuilder.Build(this, new[] { item }, Path.GetDirectoryName(n.Path), cmd => ExecuteFor(cmd, new[] { item }));
        menu.PlacementTarget = at; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint; menu.IsOpen = true;
    }
}

/// <summary>A navigation row's widest, from what the tree shows and the row's depth.</summary>
public sealed class NavRowWidth : System.Windows.Data.IMultiValueConverter
{
    public static readonly NavRowWidth Instance = new();

    public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture)
    {
        if (values is not [double view, TreeViewItem item]) return double.PositiveInfinity;
        int depth = 0;
        for (var p = ItemsControl.ItemsControlFromItemContainer(item); p is TreeViewItem up; p = ItemsControl.ItemsControlFromItemContainer(up)) depth++;
        return Sizing.NavRowMax(view, depth);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}
