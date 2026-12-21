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

/// <summary>The file list's inline rename popup.</summary>
public partial class FileListControl
{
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
}
