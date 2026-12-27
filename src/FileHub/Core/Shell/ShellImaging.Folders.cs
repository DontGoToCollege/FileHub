using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileHub.Core.Database;
using FileHub.Core.Search;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>Folder thumbnails: Windows 11's folder drawn around the folder's first picture or video.</summary>
public sealed partial class ShellImaging
{
    /// <summary>
    /// Windows makes a folder's preview at 256 px at most, with a small, soft picture inside; this draws its folder with
    /// the folder's first picture or video decoded at full sharpness. Null when it has none: Windows' own preview then.
    /// </summary>
    private static BitmapSource? FolderPreview(string folder, int size)
    {
        string? child = null;
        try
        {
            foreach (var f in new DirectoryInfo(folder).EnumerateFiles().Take(500))   // NTFS lists by name
                if ((f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && FileTypes.HasThumbnail(FileTypes.ExtensionOf(f.Name))) { child = f.FullName; break; }
        }
        catch { return null; }
        if (child == null) return null;
        var pic = FileThumb(child, 512);   // the same decoders as the file's own thumbnail (a .psd through FFmpeg, not Photoshop's icon)
        return pic == null || pic.PixelWidth == 0 || pic.PixelHeight == 0 ? null : DrawFolder(pic, size);
    }

    /// <summary>FolderPreview for a folder on a sleeping drive: its files come from the index and the picture from its
    /// saved thumbnail (256 px, a little softer than the awake preview's 512), so the disk stays asleep. The first
    /// picture or video by name that has one; null when none has.</summary>
    private BitmapSource? IndexedFolderPreview(string folder)
    {
        var index = App.Index?.Index;
        if (index == null || !DiskCacheEnabled) return null;
        int id = index.FindByPath(folder);
        if (id < 0) return null;
        var children = index.Children(id);
        foreach (int c in children.OrderBy(index.NameOf, StringComparer.OrdinalIgnoreCase).Take(500))
        {
            var e = index[c];
            if (e.IsDirectory || (e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
            string name = index.NameOf(c);
            if (!FileTypes.HasThumbnail(FileTypes.ExtensionOf(name))) continue;
            if (_thumbs.Get(Path.Combine(folder, name), e.Modified) is { Length: > 1 } b && FromStream(new MemoryStream(b), ThumbDb.Size, upright: false) is { } pic)
                return DrawFolder(pic, ThumbDb.Size);
        }
        return children.Length > 0 ? ContentFolder() : null;
    }

    private static BitmapSource? _contentFolder;
    private static bool _contentFolderTried;

    /// <summary>Windows' own picture of a folder with something in it (a sheet of paper peeking out), as an awake drive
    /// shows it: made once from a sample folder (holding one empty folder) in FileHub's data folder. Locked: several
    /// icon threads ask at once, and the ones that came second got nothing (a plain folder) while the first made it.</summary>
    private static BitmapSource? ContentFolder()
    {
        lock (_contentFolderLock)
        {
            if (_contentFolderTried) return _contentFolder;
            _contentFolderTried = true;
            try
            {
                string sample = Path.Combine(Paths.DataDir, "folder-sample");
                Directory.CreateDirectory(Path.Combine(sample, "inside"));
                if (FromShell(sample, ThumbDb.Size, Native.SIIGBF_THUMBNAILONLY | Native.SIIGBF_BIGGERSIZEOK) is { } b) _contentFolder = Fit(b, ThumbDb.Size);
            }
            catch (Exception e) { Log.Warn("Folder sample: " + e.Message); }
            return _contentFolder;
        }
    }

    /// <summary>Windows 11's folder with <paramref name="pic"/> in its window, <paramref name="s"/> px square.</summary>
    private static BitmapSource DrawFolder(BitmapSource pic, int s)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(s / 256.0, s / 256.0));
            dc.DrawGeometry(BackBrush, null, FolderBack);
            var win = FolderWindow;
            dc.PushClip(new RectangleGeometry(win, 4, 4));
            double k = Math.Max(win.Width / pic.PixelWidth, win.Height / pic.PixelHeight), w = pic.PixelWidth * k, h = pic.PixelHeight * k;
            // the flap hides the lower half, so a tall picture shows from near its top (where faces usually are)
            dc.DrawImage(pic, new Rect(win.X + (win.Width - w) / 2, win.Y + (win.Height - h) * 0.2, w, h));
            dc.Pop();
            dc.DrawGeometry(FrontBrush, null, FolderFront);
            dc.Pop();
        }
        var rtb = new RenderTargetBitmap(s, s, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    /// <summary>Scaled down to fit a <paramref name="size"/> square (never up).</summary>
    private static BitmapSource Fit(BitmapSource b, int size)
    {
        int max = Math.Max(b.PixelWidth, b.PixelHeight);
        if (max <= size) return b;
        double s = size / (double)max;
        var t = new TransformedBitmap(b, new ScaleTransform(s, s));
        t.Freeze();
        return t;
    }
}
