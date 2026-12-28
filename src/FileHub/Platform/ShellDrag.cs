using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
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
        var hwnd = (PresentationSource.FromVisual(source) as HwndSource)?.Handle ?? IntPtr.Zero;
        return WithDataObject(paths, "Shell drag", dataPtr =>
        {
            var data = (IComDataObject)Marshal.GetObjectForIUnknown(dataPtr);
            SetPicture(data, picture);
            int done = 0;
            UiWatchdog.Drag(() => SHDoDragDrop(hwnd, data, IntPtr.Zero, (int)allowed, out done));
            FrontDropTarget(done);
            return true;
        });
    }

    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Native.POINT p);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);

    /// <summary>Files dropped on another program (Discord, a browser) leave it in front, like Explorer does, instead of
    /// this window keeping the keyboard. We still hold the foreground right after our own drag, so Windows allows it.</summary>
    private static void FrontDropTarget(int effect)
    {
        if (effect == 0) return;
        var c = Native.CursorScreen();
        var top = GetAncestor(WindowFromPoint(new Native.POINT((int)c.X, (int)c.Y)), 2);   // GA_ROOT
        if (top == IntPtr.Zero) return;
        Native.GetWindowThreadProcessId(top, out uint pid);
        if (pid != (uint)Environment.ProcessId) Native.SetForegroundWindow(top);
    }

    /// <summary>Windows' one Properties window for several files or folders of one folder (totals, shared attributes).</summary>
    public static bool ShowProperties(IReadOnlyList<string> paths) =>
        WithDataObject(paths, "Properties", dataPtr => SHMultiFileProperties(dataPtr, 0) == 0);

    [DllImport("shell32.dll")] private static extern int SHMultiFileProperties(IntPtr pdtobj, int flags);

    /// <summary>Windows' data object ("these files") for items of one folder, handed to <paramref name="use"/>; false when
    /// it can't be made (items from more than one folder, a path the shell can't parse).</summary>
    private static bool WithDataObject(IReadOnlyList<string> paths, string what, Func<IntPtr, bool> use)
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
            return use(dataPtr);
        }
        catch (Exception e) { Log.Warn(what + ": " + e.Message); return false; }
        finally
        {
            if (dataPtr != IntPtr.Zero) Marshal.Release(dataPtr);
            if (parent != null) try { Marshal.ReleaseComObject(parent); } catch { }
            foreach (var p in pidls) Native.ILFree(p);
        }
    }

    private static void SetPicture(IComDataObject data, System.Windows.Media.Imaging.BitmapSource? picture)
    {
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
    }

    // ---------------------------------------------------------------- files that aren't on disk (a phone's)

    /// <summary>A file a drag offers without having it on disk yet: <see cref="Fetch"/> makes a local copy when the drop asks for its bytes.</summary>
    public sealed record VirtualFile(string Name, long Size, DateTime ModifiedUtc, Func<string?> Fetch);

    [DllImport("shell32.dll")] private static extern int SHCreateDataObject(IntPtr pidlFolder, uint cidl, IntPtr apidl, IComDataObject? inner, ref Guid riid, out IntPtr ppv);

    [ComImport, Guid("3D8B0590-F691-11d2-8EA9-006097DF5BD4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDataObjectAsyncCapability
    {
        void SetAsyncMode(int doOpAsync);
        void GetAsyncMode(out int isOpAsync);
        void StartOperation(IntPtr bindCtx);
        void InOperation(out int inAsyncOp);
        void EndOperation(int hr, IntPtr bindCtx, uint effects);
    }

    /// <summary>
    /// Drags files that exist only on a device: the drop target gets their names first (FileGroupDescriptorW) and asks for
    /// each one's bytes (FileContents) when it copies, so nothing is read from the device until the drop. Copy only.
    /// The shell's own data object holds what the drag picture and the target set; ours (inner) answers the two formats.
    /// </summary>
    public static void DoVirtualDragDrop(System.Windows.Media.Visual source, IReadOnlyList<VirtualFile> files, System.Windows.Media.Imaging.BitmapSource? picture)
    {
        if (files.Count == 0) return;
        var iid = IID_IDataObject;
        if (SHCreateDataObject(IntPtr.Zero, 0, IntPtr.Zero, new VirtualFiles(files), ref iid, out var ptr) != 0 || ptr == IntPtr.Zero) { Log.Warn("Virtual drag: no data object"); return; }
        try
        {
            var data = (IComDataObject)Marshal.GetObjectForIUnknown(ptr);
            // async: Explorer copies on its own thread and DoDragDrop returns at once, so the window isn't held for the copy
            try { ((IDataObjectAsyncCapability)data).SetAsyncMode(1); } catch (Exception e) { Log.Warn("Virtual drag: no async mode: " + e.Message); }
            SetPicture(data, picture);
            var hwnd = (PresentationSource.FromVisual(source) as HwndSource)?.Handle ?? IntPtr.Zero;
            int done = 0;
            UiWatchdog.Drag(() => SHDoDragDrop(hwnd, data, IntPtr.Zero, (int)DragDropEffects.Copy, out done));
            FrontDropTarget(done);
        }
        catch (Exception e) { Log.Warn("Virtual drag: " + e.Message); }
        finally { Marshal.Release(ptr); }
    }

    [ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDropTarget
    {
        [PreserveSig] int DragEnter(IComDataObject data, uint keys, Native.POINT pt, ref uint effect);
        [PreserveSig] int DragOver(uint keys, Native.POINT pt, ref uint effect);
        [PreserveSig] int DragLeave();
        [PreserveSig] int Drop(IComDataObject data, uint keys, Native.POINT pt, ref uint effect);
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClipboardFormatNameW(uint format, System.Text.StringBuilder name, int max);

    /// <summary>Test mode: builds the drag data for these files and hands it to <paramref name="folder"/>'s own drop handler
    /// (what Explorer uses there), logging the formats offered and the effect it accepts, then drops.</summary>
    public static void Probe(IReadOnlyList<VirtualFile> files, string folder)
    {
        var iid = IID_IDataObject;
        if (SHCreateDataObject(IntPtr.Zero, 0, IntPtr.Zero, new VirtualFiles(files), ref iid, out var ptr) != 0) { Log.Warn("Drag probe: no data object"); return; }
        var data = (IComDataObject)Marshal.GetObjectForIUnknown(ptr);
        Marshal.Release(ptr);
        try { ((IDataObjectAsyncCapability)data).SetAsyncMode(1); } catch (Exception e) { Log.Warn("Drag probe: async: " + e.Message); }
        var names = new List<string>();
        try
        {
            var en = data.EnumFormatEtc(System.Runtime.InteropServices.ComTypes.DATADIR.DATADIR_GET);
            var one = new System.Runtime.InteropServices.ComTypes.FORMATETC[1]; var got = new int[1];
            while (en.Next(1, one, got) == 0 && got[0] == 1)
            { var sb = new System.Text.StringBuilder(128); names.Add((GetClipboardFormatNameW((ushort)one[0].cfFormat, sb, 128) > 0 ? sb.ToString() : one[0].cfFormat.ToString()) + "/" + (int)one[0].tymed + "/" + one[0].lindex); }
        }
        catch (Exception e) { names.Add("enum failed: " + e.Message); }
        Log.Info("Drag probe formats: " + string.Join(", ", names));
        // FileHub's own drop (side pane, file list): how long the window's thread is held
        string own = System.IO.Path.Combine(folder, "filehub");
        System.IO.Directory.CreateDirectory(own);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int dropped = Core.Shell.VirtualDrop.Save(new DataObject(data), own);
        Log.Info($"Drag probe FileHub drop: {dropped} in {sw.ElapsedMilliseconds} ms on the window's thread");
        foreach (var (n, t) in new[] { ("FileGroupDescriptorW", System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL), ("FileContents", System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM) })
        {
            var f = new System.Runtime.InteropServices.ComTypes.FORMATETC { cfFormat = (short)RegisterClipboardFormatW(n), dwAspect = System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = t };
            Log.Info($"Drag probe QueryGetData {n}: 0x{data.QueryGetData(ref f):X}");
        }
        if (Native.SHParseDisplayName(folder, IntPtr.Zero, out var pidl, 0, out _) != 0) { Log.Warn("Drag probe: bad folder"); return; }
        try
        {
            var iidSf = Native.IID_IShellFolder;
            Native.SHBindToParent(pidl, ref iidSf, out var ppv, out var child);
            var parent = (Native.IShellFolder)Marshal.GetObjectForIUnknown(ppv); Marshal.Release(ppv);
            var iidDt = new Guid("00000122-0000-0000-C000-000000000046");
            parent.GetUIObjectOf(IntPtr.Zero, 1, new[] { child }, ref iidDt, IntPtr.Zero, out var dtPtr);
            var dt = (IDropTarget)Marshal.GetObjectForIUnknown(dtPtr); Marshal.Release(dtPtr);
            var pt = new Native.POINT(0, 0);
            uint effect = 1; int hr = dt.DragEnter(data, 1, pt, ref effect);   // MK_LBUTTON, copy offered
            Log.Info($"Drag probe DragEnter: hr 0x{hr:X}, effect {effect}");
            effect = 1; hr = dt.DragOver(1, pt, ref effect);
            Log.Info($"Drag probe DragOver: hr 0x{hr:X}, effect {effect}");
            if (effect == 0) { dt.DragLeave(); return; }
            effect = 1; hr = dt.Drop(data, 0, pt, ref effect);
            Log.Info($"Drag probe Drop: hr 0x{hr:X}, effect {effect}");
        }
        catch (Exception e) { Log.Warn("Drag probe: " + e.Message); }
        finally { Native.ILFree(pidl); }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClipboardFormatW(string name);
    private const int DV_E_FORMATETC = unchecked((int)0x80040064), E_NOTIMPL = unchecked((int)0x80004001), OLE_E_ADVISENOTSUPPORTED = unchecked((int)0x80040003);

    private sealed class VirtualFiles : IComDataObject
    {
        private static readonly short CfDescriptor = (short)RegisterClipboardFormatW("FileGroupDescriptorW"), CfContents = (short)RegisterClipboardFormatW("FileContents");
        private readonly IReadOnlyList<VirtualFile> _files;
        public VirtualFiles(IReadOnlyList<VirtualFile> files) => _files = files;

        private bool IsDescriptor(in System.Runtime.InteropServices.ComTypes.FORMATETC f) => f.cfFormat == CfDescriptor && (f.tymed & System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL) != 0;
        private bool IsContents(in System.Runtime.InteropServices.ComTypes.FORMATETC f) => f.cfFormat == CfContents && (f.tymed & System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM) != 0 && f.lindex >= 0 && f.lindex < _files.Count;

        public void GetData(ref System.Runtime.InteropServices.ComTypes.FORMATETC f, out System.Runtime.InteropServices.ComTypes.STGMEDIUM m)
        {
            m = default;
            if (IsDescriptor(f))
            {
                // FILEGROUPDESCRIPTORW: a count, then a 592-byte FILEDESCRIPTORW per file (attributes at 36, write time at 56, size at 64, name at 72)
                const int size = 592;
                var buf = new byte[4 + size * _files.Count];
                BitConverter.TryWriteBytes(buf.AsSpan(0), _files.Count);
                for (int i = 0; i < _files.Count; i++)
                {
                    var file = _files[i]; int at = 4 + i * size;
                    BitConverter.TryWriteBytes(buf.AsSpan(at), 0x80000000u | 0x4000 | 0x40 | 0x20 | 0x4);   // unicode, progress UI, size, write time, attributes
                    BitConverter.TryWriteBytes(buf.AsSpan(at + 36), 0x80u);   // FILE_ATTRIBUTE_NORMAL
                    BitConverter.TryWriteBytes(buf.AsSpan(at + 56), file.ModifiedUtc == default ? DateTime.UtcNow.ToFileTimeUtc() : file.ModifiedUtc.ToFileTimeUtc());
                    BitConverter.TryWriteBytes(buf.AsSpan(at + 64), (uint)(file.Size >> 32));
                    BitConverter.TryWriteBytes(buf.AsSpan(at + 68), (uint)file.Size);
                    var name = file.Name.Length > 259 ? file.Name[..259] : file.Name;
                    System.Text.Encoding.Unicode.GetBytes(name, buf.AsSpan(at + 72));
                }
                IntPtr h = Marshal.AllocHGlobal(buf.Length);   // LocalAlloc(LMEM_FIXED): a valid fixed HGLOBAL
                Marshal.Copy(buf, 0, h, buf.Length);
                m.tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL; m.unionmember = h;
                return;
            }
            if (IsContents(f))
            {
                m.tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM;
                m.unionmember = Marshal.GetComInterfaceForObject(new FileStreamOnDemand(_files[f.lindex]), typeof(System.Runtime.InteropServices.ComTypes.IStream));
                return;
            }
            Marshal.ThrowExceptionForHR(DV_E_FORMATETC);
        }

        public int QueryGetData(ref System.Runtime.InteropServices.ComTypes.FORMATETC f) => IsDescriptor(f) || (f.cfFormat == CfContents && (f.tymed & System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM) != 0) ? 0 : DV_E_FORMATETC;

        public System.Runtime.InteropServices.ComTypes.IEnumFORMATETC EnumFormatEtc(System.Runtime.InteropServices.ComTypes.DATADIR direction)
        {
            if (direction != System.Runtime.InteropServices.ComTypes.DATADIR.DATADIR_GET) Marshal.ThrowExceptionForHR(E_NOTIMPL);
            return new FormatList(new[]
            {
                new System.Runtime.InteropServices.ComTypes.FORMATETC { cfFormat = CfDescriptor, dwAspect = System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL },
                new System.Runtime.InteropServices.ComTypes.FORMATETC { cfFormat = CfContents, dwAspect = System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM },
            }, 0);
        }

        public void GetDataHere(ref System.Runtime.InteropServices.ComTypes.FORMATETC f, ref System.Runtime.InteropServices.ComTypes.STGMEDIUM m) => Marshal.ThrowExceptionForHR(E_NOTIMPL);
        public int GetCanonicalFormatEtc(ref System.Runtime.InteropServices.ComTypes.FORMATETC i, out System.Runtime.InteropServices.ComTypes.FORMATETC o) { o = i; o.ptd = IntPtr.Zero; return 0x00040130; }   // DATA_S_SAMEFORMATETC
        public void SetData(ref System.Runtime.InteropServices.ComTypes.FORMATETC f, ref System.Runtime.InteropServices.ComTypes.STGMEDIUM m, bool release) => Marshal.ThrowExceptionForHR(E_NOTIMPL);   // the shell's outer object keeps those
        public int DAdvise(ref System.Runtime.InteropServices.ComTypes.FORMATETC f, System.Runtime.InteropServices.ComTypes.ADVF a, System.Runtime.InteropServices.ComTypes.IAdviseSink s, out int c) { c = 0; return OLE_E_ADVISENOTSUPPORTED; }
        public void DUnadvise(int c) => Marshal.ThrowExceptionForHR(OLE_E_ADVISENOTSUPPORTED);
        public int EnumDAdvise(out System.Runtime.InteropServices.ComTypes.IEnumSTATDATA e) { e = null!; return OLE_E_ADVISENOTSUPPORTED; }
    }

    private sealed class FormatList : System.Runtime.InteropServices.ComTypes.IEnumFORMATETC
    {
        private readonly System.Runtime.InteropServices.ComTypes.FORMATETC[] _all; private int _at;
        public FormatList(System.Runtime.InteropServices.ComTypes.FORMATETC[] all, int at) { _all = all; _at = at; }
        public int Next(int celt, System.Runtime.InteropServices.ComTypes.FORMATETC[] rgelt, int[]? fetched)
        {
            int n = 0;
            while (n < celt && _at < _all.Length) rgelt[n++] = _all[_at++];
            if (fetched is { Length: > 0 }) fetched[0] = n;
            return n == celt ? 0 : 1;
        }
        public int Skip(int celt) { _at = Math.Min(_all.Length, _at + celt); return _at < _all.Length ? 0 : 1; }
        public int Reset() { _at = 0; return 0; }
        public void Clone(out System.Runtime.InteropServices.ComTypes.IEnumFORMATETC e) => e = new FormatList(_all, _at);
    }

    /// <summary>One dragged file's bytes: the local copy is made (Fetch) at the first read, not when the drag starts.</summary>
    internal sealed class FileStreamOnDemand : System.Runtime.InteropServices.ComTypes.IStream
    {
        private readonly VirtualFile _file;
        private System.IO.FileStream? _fs;
        private long _pos;
        public FileStreamOnDemand(VirtualFile file) => _file = file;

        private System.IO.FileStream Open()
        {
            if (_fs != null) return _fs;
            string? local = Fetch();
            if (_fs != null) return _fs;   // a second call got here while the messages went on
            if (local == null) { Log.Warn($"Virtual drag: couldn't get {_file.Name}"); Marshal.ThrowExceptionForHR(unchecked((int)0x8003001E)); }   // STG_E_READFAULT
            _fs = new System.IO.FileStream(local!, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete);
            _fs.Position = _pos;
            return _fs;
        }

        /// <summary>Another program's drop reads on the window's thread (the data object was made there) and the copy takes
        /// seconds a video: it's made on a pool thread while the window's messages keep going.</summary>
        private string? Fetch()
        {
            if (Dispatcher.FromThread(Thread.CurrentThread) == null) return _file.Fetch();
            var frame = new DispatcherFrame();
            var copy = Task.Run(_file.Fetch);
            copy.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            return copy.IsCompletedSuccessfully ? copy.Result : null;   // not done = FileHub is closing: the drop gets an error, never part of a file
        }

        public void Read(byte[] pv, int cb, IntPtr pcbRead)
        {
            var fs = Open();
            int n = fs.Read(pv, 0, cb);
            _pos = fs.Position;
            if (_pos >= fs.Length) { fs.Dispose(); _fs = null; }   // done: let the copy be cleaned up later
            if (pcbRead != IntPtr.Zero) Marshal.WriteInt32(pcbRead, n);
        }

        public void Seek(long move, int origin, IntPtr newPos)
        {
            _pos = origin switch { 0 => move, 1 => _pos + move, _ => _file.Size + move };
            if (_fs != null) _fs.Position = _pos;
            if (newPos != IntPtr.Zero) Marshal.WriteInt64(newPos, _pos);
        }

        public void Stat(out System.Runtime.InteropServices.ComTypes.STATSTG s, int flag)
        {
            s = new System.Runtime.InteropServices.ComTypes.STATSTG { type = 2, cbSize = _file.Size, pwcsName = (flag & 1) != 0 ? null! : _file.Name,   // STGTY_STREAM; STATFLAG_NONAME
                mtime = new System.Runtime.InteropServices.ComTypes.FILETIME { dwHighDateTime = (int)(_file.ModifiedUtc.ToFileTimeUtc() >> 32), dwLowDateTime = (int)_file.ModifiedUtc.ToFileTimeUtc() } };
        }

        public void Write(byte[] pv, int cb, IntPtr written) => Marshal.ThrowExceptionForHR(unchecked((int)0x80030005));   // STG_E_ACCESSDENIED
        public void SetSize(long size) => Marshal.ThrowExceptionForHR(unchecked((int)0x80030005));
        public void CopyTo(System.Runtime.InteropServices.ComTypes.IStream to, long cb, IntPtr pcbRead, IntPtr pcbWritten)
        {
            var buf = new byte[1 << 20];
            long done = 0;
            IntPtr n = Marshal.AllocHGlobal(4);
            try
            {
                while (done < cb)
                {
                    Read(buf, (int)Math.Min(buf.Length, cb - done), n);
                    int got = Marshal.ReadInt32(n);
                    if (got <= 0) break;
                    to.Write(buf, got, IntPtr.Zero);
                    done += got;
                }
            }
            finally { Marshal.FreeHGlobal(n); }
            if (pcbRead != IntPtr.Zero) Marshal.WriteInt64(pcbRead, done);
            if (pcbWritten != IntPtr.Zero) Marshal.WriteInt64(pcbWritten, done);
        }
        public void Commit(int flags) { }
        public void Revert() { }
        public void LockRegion(long offset, long cb, int type) => Marshal.ThrowExceptionForHR(unchecked((int)0x80030001));   // STG_E_INVALIDFUNCTION: no locking, as streams usually say
        public void UnlockRegion(long offset, long cb, int type) => Marshal.ThrowExceptionForHR(unchecked((int)0x80030001));
        public void Clone(out System.Runtime.InteropServices.ComTypes.IStream c) => c = new FileStreamOnDemand(_file) { _pos = _pos };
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
        // the net for a picture left behind (a drag that ended with no leave or drop reaching this window): a drag always has a
        // button held, so none held means it's over. Not a timeout: a real drag can sit still over a folder or taskbar button.
        var net = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background, root.Dispatcher) { Interval = TimeSpan.FromMilliseconds(500) };
        net.Tick += (_, _) =>
        {
            if (!entered) { net.Stop(); return; }
            if (Native.IsKeyDown(0x01) || Native.IsKeyDown(0x02) || Native.IsKeyDown(0x04)) return;   // left, right, middle
            net.Stop();
            entered = false; hidden = false; current = null;
            Log.Info("Drop picture: cleared one left behind (no mouse button held)");
            Run(h => h.DragLeave());
        };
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
                net.Start();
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
