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

/// <summary>Files dragged onto the Explorer pane's navigation tree, address bar crumbs and tabs.</summary>
public partial class ExplorerPane
{
    private void NavTree_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.OriginalSource is DependencyObject d && FindAncestor<TreeViewItem>(d)?.DataContext is NavNode n && !n.Path.StartsWith("::") && n.Path.Length > 0
            && !NavNothing((string[])e.Data.GetData(DataFormats.FileDrop), n.Path, e.KeyStates))
            e.Effects = FileOperations.DropEffect((string[])e.Data.GetData(DataFormats.FileDrop), n.Path, e.KeyStates);
        else if (VirtualTarget(e) != null) e.Effects = DragDropEffects.Copy;   // files with no path (a phone's, a browser's): written into the folder
        DropHighlight.Show(e.Effects == DragDropEffects.None ? null : FindAncestor<TreeViewItem>((DependencyObject)e.OriginalSource));
        e.Handled = true;
    }

    // onto itself, or onto the folder it's already in (Ctrl still copies there)
    private static bool NavNothing(string[] files, string target, DragDropKeyStates keys) =>
        FileOperations.TargetInsideSource(files, target) || !keys.HasFlag(DragDropKeyStates.ControlKey) && FileOperations.AlreadyThere(files, target);

    private void NavTree_DragLeave(object sender, DragEventArgs e) => DropHighlight.Show(null);

    private void NavTree_Drop(object sender, DragEventArgs e)
    {
        DropHighlight.Show(null);
        if (VirtualTarget(e) is { } vt) { SaveVirtual(e, vt); return; }
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || e.OriginalSource is not DependencyObject d || FindAncestor<TreeViewItem>(d)?.DataContext is not NavNode n || n.Path.StartsWith("::")) return;
        var files = (string[])e.Data.GetData(DataFormats.FileDrop);
        if (NavNothing(files, n.Path, e.KeyStates)) return;
        OnFilesDropped(files, n.Path, FileOperations.DropMoves(files, n.Path, e.KeyStates));
        e.Handled = true;
    }

    // files dropped on a part of the address bar go into that folder, like Explorer: move on the same drive, else copy
    // (Ctrl copies); the part lights up while it would take the drop
    private static DragDropEffects CrumbDropEffect(object sender, DragEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string target || target.StartsWith("::") || !e.Data.GetDataPresent(DataFormats.FileDrop)
            || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files || FileOperations.TargetInsideSource(files, target)
            || FileOperations.AlreadyThere(files, target))
            return DragDropEffects.None;
        return FileOperations.DropEffect(files, target, e.KeyStates);
    }

    /// <summary>The real folder under the pointer when the drag carries files with no path (FileGroupDescriptorW: a
    /// phone's, a browser's, a mail attachment): the nav pane node's, or the address bar part's. Else null.</summary>
    private static string? VirtualTarget(DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) || !Core.Shell.VirtualDrop.Has(e.Data)) return null;
        string? target = e.OriginalSource is DependencyObject d && FindAncestor<TreeViewItem>(d)?.DataContext is NavNode n ? n.Path
                       : (e.Source as FrameworkElement)?.Tag as string;
        return target is { Length: > 0 } && !target.StartsWith("::") ? target : null;
    }

    /// <summary>Files dropped on this pane's tab (ExplorerWindow decided it takes them): into its folder, as on the address bar.</summary>
    public void DropOnTab(DragEventArgs e, bool move)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) OnFilesDropped(files, Tab.Path, move);
        else SaveVirtual(e, Tab.Path);
    }

    private void SaveVirtual(DragEventArgs e, string folder)
    {
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        int n = Core.Shell.VirtualDrop.Save(e.Data, folder);
        StatusText.Text = n > 0 ? $"Dropped {n:N0} into {folder}" : "Couldn't save the dropped items";   // a phone's files keep copying in the background
        if (string.Equals(Tab.Path, folder, StringComparison.OrdinalIgnoreCase)) Tab.Refresh();
    }

    private void Crumb_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = CrumbDropEffect(sender, e);
        if (e.Effects == DragDropEffects.None && (sender as FrameworkElement)?.Tag is string ct && !ct.StartsWith("::") && VirtualTarget(e) != null) e.Effects = DragDropEffects.Copy;
        DropHighlight.Show(e.Effects == DragDropEffects.None ? null : (Button)sender);
        e.Handled = true;
    }

    private void Crumb_DragLeave(object sender, DragEventArgs e) => DropHighlight.Show(null);

    private void Crumb_Drop(object sender, DragEventArgs e)
    {
        DropHighlight.Show(null);
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) && (sender as FrameworkElement)?.Tag is string ct && !ct.StartsWith("::") && Core.Shell.VirtualDrop.Has(e.Data)) { SaveVirtual(e, ct); return; }
        var effect = CrumbDropEffect(sender, e);
        if (effect == DragDropEffects.None) return;
        OnFilesDropped((string[])e.Data.GetData(DataFormats.FileDrop), (string)((Button)sender).Tag, effect == DragDropEffects.Move);
        e.Effects = effect;
        e.Handled = true;
    }

    private static T? FindAncestor<T>(DependencyObject d) where T : DependencyObject
    {
        while (d != null) { if (d is T t) return t; d = VisualTreeHelper.GetParent(d) ?? (d as FrameworkContentElement)?.Parent!; }
        return null;
    }
}
