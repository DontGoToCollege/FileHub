using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using IComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace FileHub.Platform;

/// <summary>
/// Dragging files the way Explorer does: the shell's own data object and its see-through picture of the items
/// (thumbnail, count badge), which follows the pointer over Explorer, the desktop and FileHub's own windows.
/// </summary>
public static class ShellDrag
{
    [ComImport, Guid("DE5BF786-477A-11D2-839D-00C04FD918D0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDragSourceHelper
    {
        void InitializeFromBitmap(ref SHDRAGIMAGE image, IComDataObject data);
        void InitializeFromWindow(IntPtr hwnd, ref Native.POINT pt, IComDataObject data);
    }

    [ComImport, Guid("4657278B-411B-11D2-839A-00C04FD918D0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDropTargetHelper
    {
        void DragEnter(IntPtr hwnd, IComDataObject data, ref Native.POINT pt, int effect);
        void DragLeave();
        void DragOver(ref Native.POINT pt, int effect);
        void Drop(IComDataObject data, ref Native.POINT pt, int effect);
        void Show([MarshalAs(UnmanagedType.Bool)] bool show);
    }

    [ComImport, Guid("4657278A-411B-11D2-839A-00C04FD918D0")] private class DragDropHelper { }

    [StructLayout(LayoutKind.Sequential)]
    private struct SHDRAGIMAGE { public int cx, cy; public Native.POINT offset; public IntPtr hbmp; public uint colorKey; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER { public int size, width, height; public short planes, bitCount; public int compression, sizeImage, xppm, yppm, clrUsed, clrImportant; }
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);

    /// <summary>Explorer's look: up to three of the items' pictures stacked, see-through, with a count badge for several.
    /// Pictures come from what FileHub already made (memory cache, thumbs.db), else the file type's icon: nothing is read from the files.</summary>
    public static System.Windows.Media.Imaging.BitmapSource Picture(IReadOnlyList<(string Path, bool IsDirectory, long ModifiedTicks)> items)
    {
        const int Size = 96, W = 132, H = 128;
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            int n = Math.Min(3, items.Count);
            for (int i = n - 1; i >= 0; i--)
            {
                var (path, dir, ticks) = items[i];
                var img = App.Imaging.Stored(path, dir, Size, ticks);
                if (img == null) continue;
                double s = Math.Min(Size / img.Width, Size / img.Height);
                double w = img.Width * s, h = img.Height * s, x = 18 + i * 8 + (Size - w) / 2, y = 4 + i * 6 + (Size - h) / 2;
                dc.PushOpacity(i == 0 ? 0.9 : 0.6);
                dc.DrawImage(img, new Rect(x, y, w, h));
                dc.Pop();
            }
            if (items.Count > 1)
            {
                var accent = Application.Current.TryFindResource("AccentBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.DodgerBlue;
                var text = new System.Windows.Media.FormattedText(items.Count.ToString("N0"), System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new System.Windows.Media.Typeface("Segoe UI Semibold"), 13, System.Windows.Media.Brushes.White, 1.0);
                double bw = Math.Max(24, text.Width + 12);
                dc.DrawRoundedRectangle(accent, null, new Rect(W - bw - 4, H - 30, bw, 24), 12, 12);
                dc.DrawText(text, new Point(W - 4 - bw / 2 - text.Width / 2, H - 30 + (24 - text.Height) / 2));
            }
        }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W, H, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    /// <summary>A premultiplied 32-bit bottom-up DIB of the picture, as the drag-image manager takes it (it owns it after).</summary>
    private static IntPtr ToHBitmap(System.Windows.Media.Imaging.BitmapSource b)
    {
        int w = b.PixelWidth, h = b.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        b.CopyPixels(px, stride, 0);
        var bmi = new BITMAPINFOHEADER { size = Marshal.SizeOf<BITMAPINFOHEADER>(), width = w, height = h, planes = 1, bitCount = 32 };
        var hbmp = CreateDIBSection(IntPtr.Zero, ref bmi, 0, out var bits, IntPtr.Zero, 0);
        if (hbmp == IntPtr.Zero) return IntPtr.Zero;
        for (int y = 0; y < h; y++) Marshal.Copy(px, (h - 1 - y) * stride, bits + y * stride, stride);
        return hbmp;
    }

    [DllImport("shell32.dll")] private static extern int SHDoDragDrop(IntPtr hwnd, IComDataObject data, IntPtr dropSource, int effect, out int result);
    private static readonly Guid IID_IDataObject = new("0000010e-0000-0000-C000-000000000046");

    /// <summary>Drags these files with Windows' drag picture; false when the shell can't make a data object for them
    /// (items from more than one folder), and the caller drags them its own way.</summary>
    public static bool DoDragDrop(System.Windows.Media.Visual source, IReadOnlyList<string> paths, DragDropEffects allowed,
                                  System.Windows.Media.Imaging.BitmapSource? picture = null)
    {
        if (paths.Count == 0 || paths.Select(System.IO.Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1) return false;
        IntPtr dataPtr = IntPtr.Zero;
        var pidls = new List<IntPtr>();
        object? parent = null;
        try
        {
            var children = new List<IntPtr>();
            foreach (var p in paths)
            {
                if (Native.SHParseDisplayName(p, IntPtr.Zero, out var pidl, 0, out _) != 0 || pidl == IntPtr.Zero) return false;
                pidls.Add(pidl);
                var iid = Native.IID_IShellFolder;
                if (Native.SHBindToParent(pidl, ref iid, out var ppv, out var child) != 0) return false;
                parent ??= Marshal.GetObjectForIUnknown(ppv);
                Marshal.Release(ppv);
                children.Add(child);
            }
            var iidData = IID_IDataObject;
            if (parent is not Native.IShellFolder sf || sf.GetUIObjectOf(IntPtr.Zero, (uint)children.Count, children.ToArray(), ref iidData, IntPtr.Zero, out dataPtr) != 0 || dataPtr == IntPtr.Zero)
                return false;
            var data = (IComDataObject)Marshal.GetObjectForIUnknown(dataPtr);
            try
            {
                var helper = (IDragSourceHelper)new DragDropHelper();
                IntPtr hbmp = picture != null ? ToHBitmap(picture) : IntPtr.Zero;
                if (hbmp != IntPtr.Zero)
                {
                    // the pointer sits on the picture's lower middle, like Explorer's
                    var img = new SHDRAGIMAGE { cx = picture!.PixelWidth, cy = picture.PixelHeight, offset = new Native.POINT(picture.PixelWidth / 2 - 8, picture.PixelHeight - 40), hbmp = hbmp, colorKey = 0xFFFFFFFF };
                    try { helper.InitializeFromBitmap(ref img, data); }
                    catch { DeleteObject(hbmp); throw; }
                }
                else { var pt = new Native.POINT(0, 0); helper.InitializeFromWindow(IntPtr.Zero, ref pt, data); }   // the shell's own picture
            }
            catch (Exception e) { Log.Warn("Drag picture: " + e.Message); }
            var hwnd = (PresentationSource.FromVisual(source) as HwndSource)?.Handle ?? IntPtr.Zero;
            SHDoDragDrop(hwnd, data, IntPtr.Zero, (int)allowed, out _);
            return true;
        }
        catch (Exception e) { Log.Warn("Shell drag: " + e.Message); return false; }
        finally
        {
            if (dataPtr != IntPtr.Zero) Marshal.Release(dataPtr);
            if (parent != null) try { Marshal.ReleaseComObject(parent); } catch { }
            foreach (var p in pidls) Native.ILFree(p);
        }
    }

    /// <summary>Draws the dragged items' picture over this window too (WPF doesn't ask the shell to): its drop handlers run first.</summary>
    public static void ShowImagesOver(UIElement root)
    {
        IDropTargetHelper? helper = null;
        bool entered = false, hidden = false;
        int seen = 0;   // counts drag events: a leave that nothing follows is the drag really leaving (or a refused drop)
        object? current = null;   // WPF wraps each drag's data once: a different one is a new drag (an old one may have ended unseen)
        IntPtr Hwnd() => (PresentationSource.FromVisual(root) as HwndSource)?.Handle ?? IntPtr.Zero;
        Native.POINT Cursor() { var c = Native.CursorScreen(); return new Native.POINT((int)c.X, (int)c.Y); }
        void Run(Action<IDropTargetHelper> a)
        {
            try { a(helper ??= (IDropTargetHelper)new DragDropHelper()); }
            catch (Exception e) { Log.Warn("Drop picture: " + e.Message); }
        }
        void Over(object _, DragEventArgs e)
        {
            if (e.Data is not IComDataObject data) return;
            seen++;
            var pt = Cursor();
            if (!entered || !ReferenceEquals(current, e.Data))
            {
                if (entered) Run(h => h.DragLeave());
                entered = true; hidden = false; current = e.Data;
                Run(h => h.DragEnter(Hwnd(), data, ref pt, (int)e.Effects));
                return;
            }
            if (hidden) { hidden = false; Run(h => h.Show(true)); }
            Run(h => h.DragOver(ref pt, (int)e.Effects));
        }
        root.AddHandler(UIElement.DragEnterEvent, new DragEventHandler(Over), true);
        root.AddHandler(UIElement.DragOverEvent, new DragEventHandler(Over), true);
        root.AddHandler(UIElement.DragLeaveEvent, new DragEventHandler((_, _) =>
        {
            if (!entered) return;
            // moving between two drop areas leaves one and enters the next in the same breath: hide now, and end the
            // picture once nothing followed (the drag left the window, or the drop was refused: Windows sends a leave then)
            hidden = true; Run(h => h.Show(false));
            int at = seen;
            root.Dispatcher.BeginInvoke(() => { if (entered && seen == at) { entered = false; hidden = false; current = null; Run(h => h.DragLeave()); } },
                System.Windows.Threading.DispatcherPriority.Input);
        }), true);
        root.AddHandler(UIElement.DropEvent, new DragEventHandler((_, e) =>
        {
            if (!entered || e.Data is not IComDataObject data) return;
            entered = false; current = null;
            var pt = Cursor();
            Run(h => h.Drop(data, ref pt, (int)e.Effects));
        }), true);
    }
}
