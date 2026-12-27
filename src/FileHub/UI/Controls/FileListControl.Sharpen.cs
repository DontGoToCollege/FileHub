using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FileHub.Core.Database;
using FileHub.Core.Shell;
using FileHub.UI.Common;

namespace FileHub.UI.Controls;

/// <summary>The file list's pictures at the window's scale: asked again when it changes, and 512 px ones for the tiles
/// on screen that are shown bigger than the stored 256 px thumbnail.</summary>
public partial class FileListControl
{
    private HashSet<FileItem> _sharp = new();   // the tiles on screen that want (or have) the 512 px picture
    private bool _sharpQueued;

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        ApplyIconSize();
        QueueSharpen();
    }

    private void QueueSharpen()
    {
        if (_sharpQueued) return;
        _sharpQueued = true;
        Dispatcher.BeginInvoke(Sharpen, DispatcherPriority.Background);
    }

    private void Sharpen()
    {
        _sharpQueued = false;
        var on = new HashSet<FileItem>();
        if (IsLoaded && !IsDetails && Sizing.Pixels(VirtualizingWrapPanel.GetPictureSize(List), Sizing.ScaleOf(this)) > ThumbDb.Size
            && ItemsHost() is VirtualizingWrapPanel panel)
            foreach (var row in panel.Children.OfType<ListViewItem>())
                if (row.DataContext is FileItem { CanSharpen: true } it) on.Add(it);
        foreach (var gone in _sharp) if (!on.Contains(gone)) gone.DropSharp();
        _sharp = on;
        App.Images.Sharpen(this, on.Where(i => !i.HasSharp).Select(i => i.AskSharp()).ToList());
    }
}
