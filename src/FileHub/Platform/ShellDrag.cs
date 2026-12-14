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
        void InitializeFromBitmap(IntPtr image, IComDataObject data);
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

    [DllImport("shell32.dll")] private static extern int SHDoDragDrop(IntPtr hwnd, IComDataObject data, IntPtr dropSource, int effect, out int result);
    private static readonly Guid IID_IDataObject = new("0000010e-0000-0000-C000-000000000046");

    /// <summary>Drags these files with Windows' drag picture; false when the shell can't make a data object for them
    /// (items from more than one folder), and the caller drags them its own way.</summary>
    public static bool DoDragDrop(System.Windows.Media.Visual source, IReadOnlyList<string> paths, DragDropEffects allowed)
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
            // no window: the shell draws its default picture of the items, as Explorer's own drags look
            try { var pt = new Native.POINT(0, 0); ((IDragSourceHelper)new DragDropHelper()).InitializeFromWindow(IntPtr.Zero, ref pt, data); }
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
            var pt = Cursor();
            if (!entered) { entered = true; hidden = false; Run(h => h.DragEnter(Hwnd(), data, ref pt, (int)e.Effects)); return; }
            if (hidden) { hidden = false; Run(h => h.Show(true)); }
            Run(h => h.DragOver(ref pt, (int)e.Effects));
        }
        root.AddHandler(UIElement.DragEnterEvent, new DragEventHandler(Over), true);
        root.AddHandler(UIElement.DragOverEvent, new DragEventHandler(Over), true);
        root.AddHandler(UIElement.DragLeaveEvent, new DragEventHandler((_, _) =>
        {
            if (!entered) return;
            // moving between two drop areas of this window leaves one and enters the next: hide, don't end
            var p = root.PointFromScreen(Native.CursorScreen());
            if (p.X >= 0 && p.Y >= 0 && p.X < root.RenderSize.Width && p.Y < root.RenderSize.Height) { hidden = true; Run(h => h.Show(false)); }
            else { entered = false; Run(h => h.DragLeave()); }
        }), true);
        root.AddHandler(UIElement.DropEvent, new DragEventHandler((_, e) =>
        {
            if (!entered || e.Data is not IComDataObject data) return;
            entered = false;
            var pt = Cursor();
            Run(h => h.Drop(data, ref pt, (int)e.Effects));
        }), true);
    }
}
