using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileHub.Core.Database;
using FileHub.Core.Search;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>
/// Icons and thumbnails via IShellItemImageFactory, with an in-memory LRU and a persistent PNG cache
/// (thumbs.db, one 256 px image per file shown at every view size) so thumbnails survive restarts like Windows' thumbcache.
/// </summary>
public sealed partial class ShellImaging
{
    private readonly ThumbDb _thumbs;
    private readonly Dictionary<string, (BitmapSource bmp, long bytes, LinkedListNode<string> node)> _mem = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _lru = new();
    private readonly object _lock = new();
    private long _memBytes;

    /// <summary>RAM limit (Hub → Index &amp; database): by total pixel bytes, or by how many pictures.</summary>
    public bool LimitBySize { get; private set; } = true;
    public int LimitCount { get; private set; } = 4000;
    public long LimitBytes { get; private set; } = 200L << 20;

    /// <summary>Pictures in the RAM cache and their pixel bytes, for the Hub's estimate.</summary>
    public (int count, long bytes) MemoryUse { get { lock (_lock) return (_mem.Count, _memBytes); } }

    public void SetMemoryLimit(bool bySize, int count, int mb)
    {
        lock (_lock) { LimitBySize = bySize; LimitCount = count; LimitBytes = (long)mb << 20; TrimNoLock(); }
    }

    private void TrimNoLock()
    {
        // the newest picture always stays, so one bigger than the whole limit still shows
        while (_lru.Count > 1 && (LimitBySize ? _memBytes > LimitBytes : _lru.Count > LimitCount))
        {
            var last = _lru.Last!.Value; _lru.RemoveLast();
            if (_mem.Remove(last, out var old)) _memBytes -= old.bytes;
        }
    }

    private static long PixelBytes(BitmapSource b) => (long)b.PixelWidth * b.PixelHeight * Math.Max(1, (b.Format.BitsPerPixel + 7) / 8);
    private static readonly Dictionary<string, string> _typeNames = new(StringComparer.OrdinalIgnoreCase);
    public bool DiskCacheEnabled { get; set; } = true;

    public ShellImaging(ThumbDb thumbs) => _thumbs = thumbs;

    /// <summary>The saved 256 px thumbnail of a file as stored (null when there's none, or the file has none).</summary>
    public byte[]? StoredThumb(string path, long modifiedTicks) => _thumbs.Get(path, modifiedTicks) is { Length: > 1 } b ? b : null;

    /// <summary>
    /// A 64-bit difference hash of a picture (from its thumbnail's bytes): shrunk to 9×8 greys, one bit per neighbour
    /// pair. Resized, re-saved or lightly edited copies differ in a few bits; different pictures in about half.
    /// </summary>
    public static ulong? DHash(byte[] image)
    {
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.StreamSource = new MemoryStream(image); bi.DecodePixelWidth = 9; bi.DecodePixelHeight = 8; bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.EndInit();
            var gray = new FormatConvertedBitmap(bi, PixelFormats.Gray8, null, 0);
            if (gray.PixelWidth != 9 || gray.PixelHeight != 8) return null;
            var px = new byte[72];
            gray.CopyPixels(px, 9, 0);
            ulong h = 0;
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++)
                    h = h << 1 | (px[y * 9 + x] < px[y * 9 + x + 1] ? 1UL : 0);
            return h;
        }
        catch { return null; }
    }

    /// <summary>Cache key for an item: generic per-extension for ordinary files, per-path for folders, executables, shortcuts and
    /// thumbnails. A file's own picture carries its modified time, so a file saved again never shows its old picture.</summary>
    public static string KeyFor(string path, bool isDirectory, int size, bool thumbnail, long modified)
    {
        // a device (MTP/WPD) object: its thumbnail by its path, its icon by its file name's type (the path is an object
        // id with no extension), shared with ordinary files of that type
        if (WpdService.IsWpd(path))
            return isDirectory ? "d|" + size + "|<device folder>"
                 : thumbnail ? "t|" + size + "|" + modified + "|" + path
                 : "e|" + size + "|" + FileTypes.ExtensionOf(WpdService.NameOf(path));
        // folders in icon views get Windows' content-preview thumbnail (pictures peeking out), like Explorer
        if (isDirectory) return (thumbnail ? "t|" : "d|") + size + "|" + path;
        string ext = FileTypes.ExtensionOf(path);
        if (thumbnail && FileTypes.HasThumbnail(ext)) return "t|" + size + "|" + modified + "|" + path;
        if (ext.Equals("exe", StringComparison.OrdinalIgnoreCase) || ext.Equals("lnk", StringComparison.OrdinalIgnoreCase) || ext.Equals("ico", StringComparison.OrdinalIgnoreCase)
            || ext.Equals("url", StringComparison.OrdinalIgnoreCase) || ext.Equals("cur", StringComparison.OrdinalIgnoreCase) || ext.Equals("dll", StringComparison.OrdinalIgnoreCase))
            return "p|" + size + "|" + modified + "|" + path;
        return "e|" + size + "|" + ext;
    }

    public BitmapSource? TryGetCached(string key)
    {
        lock (_lock)
        {
            if (_mem.TryGetValue(key, out var hit)) { _lru.Remove(hit.node); _lru.AddFirst(hit.node); return hit.bmp; }
        }
        return null;
    }

    private void Put(string key, BitmapSource bmp)
    {
        lock (_lock)
        {
            if (_mem.Remove(key, out var old)) { _lru.Remove(old.node); _memBytes -= old.bytes; }
            long bytes = PixelBytes(bmp);
            _mem[key] = (bmp, bytes, _lru.AddFirst(key)); _memBytes += bytes;
            TrimNoLock();
        }
    }

    /// <summary>Blocking: gets an icon or thumbnail. Call from a background thread.</summary>
    public BitmapSource? GetImage(string path, bool isDirectory, int size, bool thumbnail, long modifiedTicks) => GetImage(path, isDirectory, size, thumbnail, modifiedTicks, out _);

    /// <param name="retryLater">No thumbnail from a file written moments ago (Photoshop took 70 s over a GIF): nothing
    /// was stored or cached, so asking again later can still get it.</param>
    public BitmapSource? GetImage(string path, bool isDirectory, int size, bool thumbnail, long modifiedTicks, out bool retryLater)
    {
        retryLater = false;
        string key = KeyFor(path, isDirectory, size, thumbnail, modifiedTicks);
        // folders are stamped apart since 0.3.67 drew their previews itself (Windows' older, soft ones no longer match and
        // are redrawn), stamp 2 since 0.3.183 decodes the picture inside with FileHub's own decoders (a .psd showed Photoshop's icon)
        if (isDirectory) modifiedTicks ^= 2;
        var cached = TryGetCached(key);
        if (cached != null) return cached;

        // a device (MTP/WPD) object: its thumbnail comes from the device once, then from thumbs.db under a key that
        // survives reconnects and restarts (name + size, not the object id); everything else gets its type's icon, found
        // by the file's name (the path is an object id with no extension: that gave every file a blank page)
        if (WpdService.IsWpd(path))
        {
            BitmapSource? img = null;
            string name = WpdService.NameOf(path);
            if (!isDirectory && thumbnail && FileTypes.HasThumbnail(FileTypes.ExtensionOf(name)))
            {
                string? stable = WpdService.ThumbKey(path);
                byte[]? bytes = stable != null && DiskCacheEnabled ? _thumbs.Get(stable, modifiedTicks) : null;
                if (bytes is not { Length: > 1 })
                {
                    bytes = WpdService.Thumbnail(path);
                    // only real thumbnails are kept: a miss while the phone was locked must not stick
                    if (bytes is { Length: > 1 } && stable != null && DiskCacheEnabled)
                        try { _thumbs.Put(new[] { (stable, modifiedTicks, bytes) }); } catch (Exception ex) { Log.Warn("Device thumbnail save failed: " + ex.Message); }
                }
                if (bytes is { Length: > 1 }) try { img = FromStream(new MemoryStream(bytes), size, upright: true); } catch { }
            }
            img ??= TypeIcon(isDirectory ? "folder" : name, isDirectory, size);
            if (img != null) Put(key, img);
            return img;
        }

        bool isThumbKey = key[0] == 't';
        if (isThumbKey && DiskCacheEnabled && _thumbs.Get(path, modifiedTicks) is { } stored)
        {
            // stored at 256 px and scaled to this view's size while decoding; empty = the file has no thumbnail: its icon
            if (stored.Length == 0) isThumbKey = false;
            else if (stored.Length > 1 && FromStream(new MemoryStream(stored), size, upright: false) is { } bmp) { Put(key, bmp); return bmp; }
        }

        // a sleeping hard drive: its file type's icon, from Windows' icon cache, without reading the file (or waking the drive)
        if (DriveState.IsAsleep(path))
        {
            // what it looked like when last seen awake (a folder's preview from before 0.3.183's stamp still counts), else a
            // folder's preview drawn from the index and its first picture's saved thumbnail: either way no disk read
            if (isThumbKey && DiskCacheEnabled && _thumbs.GetAnyVersion(path) is { Length: > 1 } last && FromStream(new MemoryStream(last), size, upright: false) is { } lastBmp)
            { Put(key, lastBmp); return lastBmp; }
            if (isDirectory && isThumbKey && IndexedFolderPreview(path) is { } fp) { var fit = Fit(fp, size); Put(key, fit); return fit; }
            return TypeIcon(path, isDirectory, size);
        }

        BitmapSource? result = null;
        if (isThumbKey)
        {
            if (path.Length > 1 && path[1] == ':' && char.ToUpperInvariant(path[0]) is >= 'A' and <= 'Z' and var d) Volatile.Write(ref _viewedAt[d - 'A'], Environment.TickCount64);
            var big = MakeThumb(path, isDirectory);
            if (big != null) result = Fit(big, size);
            retryLater = big == null && !isDirectory && WrittenJustNow(path);
            if (DiskCacheEnabled && !retryLater && !ZipFolder.IsTemp(path + "\\"))   // out of an archive, maybe one with a password: in memory only
            {
                // stored after the image is handed back, so the encode (~3 ms) doesn't delay it showing
                long modified = modifiedTicks;
                Task.Run(() =>
                {
                    try { _thumbs.Put(new[] { (path, modified, big == null ? ThumbDb.Failed : Encode(big)) }); }
                    catch (Exception ex) { Log.Warn("Thumbnail save failed: " + ex.Message); }
                });
            }
        }
        result ??= FromShell(path, size, Native.SIIGBF_ICONONLY | Native.SIIGBF_BIGGERSIZEOK);
        result ??= FromShell(path, size, Native.SIIGBF_RESIZETOFIT);
        if (result == null) return null;
        if (!retryLater) Put(key, result);
        return result;
    }

    public const int SharpSize = 512;
    private static string SharpKey(SharpRequest r) => KeyFor(r.Path, r.IsDirectory, SharpSize, true, r.Modified);
    public BitmapSource? CachedSharp(SharpRequest r) => TryGetCached(SharpKey(r));

    /// <summary>Blocking: a 512 px picture for a tile shown bigger than the stored 256. Kept in memory only, never in
    /// thumbs.db; null on a sleeping drive (nothing is read) or when there's none.</summary>
    public BitmapSource? GetSharp(SharpRequest r)
    {
        if (CachedSharp(r) is { } cached) return cached;
        string path = r.Path;
        if (DriveState.IsAsleep(path) || WpdService.IsWpd(path)) return null;
        // known to have none (tried and failed before): the file isn't read again
        if (DiskCacheEnabled && _thumbs.Get(path, r.IsDirectory ? r.Modified ^ 2 : r.Modified) is { Length: <= 1 }) return null;
        if (path.Length > 1 && path[1] == ':' && char.ToUpperInvariant(path[0]) is >= 'A' and <= 'Z' and var d) Volatile.Write(ref _viewedAt[d - 'A'], Environment.TickCount64);
        var b = r.IsDirectory ? FolderPreview(path, SharpSize) : FileThumb(path, SharpSize);
        if (b == null) return null;
        b = Fit(b, SharpSize);
        Put(SharpKey(r), b);
        return b;
    }

    /// <summary>What is already made for this item: the memory cache, else thumbs.db, else its type's icon. Nothing is read
    /// from the file (drag pictures: instant, and a sleeping drive stays asleep).</summary>
    public BitmapSource? Stored(string path, bool isDirectory, int size, long modifiedTicks)
    {
        string key = KeyFor(path, isDirectory, size, true, modifiedTicks);
        if (isDirectory) modifiedTicks ^= 2;   // as in GetImage
        if (TryGetCached(key) is { } cached) return cached;
        try
        {
            // asleep: an older look beats none (a PDF still to be drawn again has its stamp negated)
            if (DiskCacheEnabled && (_thumbs.Get(path, modifiedTicks) ?? (DriveState.IsAsleep(path) ? _thumbs.GetAnyVersion(path) : null)) is { Length: > 1 } stored
                && FromStream(new MemoryStream(stored), size, upright: false) is { } bmp)
                return bmp;
        }
        catch (Exception e) { Log.Warn("Stored thumbnail: " + e.Message); }
        return TypeIcon(path, isDirectory, size);
    }

    /// <summary>Written in the last 2 minutes, so it may still be being written. Read from the file itself: while a program
    /// holds it open, the folder listing's time (the item's) lags behind.</summary>
    private static bool WrittenJustNow(string path)
    {
        try { return DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < TimeSpan.FromMinutes(2); }
        catch { return false; }
    }

    /// <summary>
    /// A file's or folder's thumbnail at up to 256 px (what thumbs.db stores), or null when it has none. The shell part
    /// wants an STA thread.
    /// </summary>
    /// <summary>True when FileHub decodes this file itself (pictures), so a hard drive's reads can run apart from decoding.</summary>
    public static bool DecodesItself(string path) => WicExts.Contains(FileTypes.ExtensionOf(path));

    /// <summary>MakeThumb for a picture already read into memory: on a hard drive one thread reads while others decode.</summary>
    public static BitmapSource? MakeThumb(string path, byte[] data)
    {
        var b = FromStream(new MemoryStream(data), ThumbDb.Size, upright: true)
                ?? FromShell(path, ThumbDb.Size, Native.SIIGBF_THUMBNAILONLY | Native.SIIGBF_BIGGERSIZEOK);
        return b == null ? null : Fit(b, ThumbDb.Size);
    }

    /// <summary>When a thumbnail was last made for a folder being viewed, per drive letter: the background pass gives that
    /// hard drive to the folder on screen for a moment, so its thumbnails don't queue behind the pass's reads.</summary>
    private static readonly long[] _viewedAt = new long[26];
    public static bool RecentlyViewed(string path) =>
        path.Length > 1 && path[1] == ':' && char.ToUpperInvariant(path[0]) is >= 'A' and <= 'Z' and var d && Environment.TickCount64 - Volatile.Read(ref _viewedAt[d - 'A']) < 1500;

    /// <summary>MPEG-TS packets start with sync byte 0x47 every 188 bytes (192 with a 4-byte timecode, as Blu-ray .m2ts).</summary>
    static bool IsMpegTs(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            var h = new byte[200];
            int n = f.ReadAtLeast(h, h.Length, throwOnEndOfStream: false);
            return n >= 197 && (h[0] == 0x47 && h[188] == 0x47 || h[4] == 0x47 && h[196] == 0x47);
        }
        catch { return false; }
    }

    public static BitmapSource? MakeThumb(string path, bool isDirectory)
    {
        BitmapSource? b = isDirectory ? FolderPreview(path, ThumbDb.Size) : null;
        if (b != null) return b;
        b = isDirectory ? FromShell(path, ThumbDb.Size, Native.SIIGBF_THUMBNAILONLY | Native.SIIGBF_BIGGERSIZEOK) : FileThumb(path, ThumbDb.Size);
        return b == null ? null : Fit(b, ThumbDb.Size);
    }

    /// <summary>A file's picture at about <paramref name="size"/> px: FileHub's own decoders first (Hub → Dependencies),
    /// so no file type depends on what Windows has installed, then Windows' thumbnailer.</summary>
    private static BitmapSource? FileThumb(string path, int size)
    {
        string ext = FileTypes.ExtensionOf(path);
        BitmapSource? b = WicExts.Contains(ext) ? FromWic(path, size) : null;
        if (b == null && ext.Equals("pdf", StringComparison.OrdinalIgnoreCase)) b = Pdfium.FirstPage(path, size);
        // .ts is also TypeScript: only a real MPEG transport stream goes to FFmpeg (623 .d.ts files failed there on 2026-12-11)
        bool video = FileTypes.IsIn("video", ext) && (!ext.Equals("ts", StringComparison.OrdinalIgnoreCase) || IsMpegTs(path));
        // pictures WIC reads but couldn't are damaged or not pictures at all (game files named .png): FFmpeg can't either
        if (b == null && (video || FileTypes.IsIn("picture", ext) && !WicExts.Contains(ext))) b = FromFfmpeg(path, size);
        // a video FFmpeg can't read has no picture to give: Windows' thumbnailer would only chew on it (up to minutes)
        if (b == null && video && Library.FFmpeg.Installed) return null;
        return b ?? FromShell(path, size, Native.SIIGBF_THUMBNAILONLY | Native.SIIGBF_BIGGERSIZEOK);
    }

    // Windows 11's folder, measured off its own 256 px previews: the back, the picture's window, the front flap
    private static readonly Geometry FolderBack = Frozen(Geometry.Parse("M17,44 Q17,34 27,34 L88,34 Q94,34 98,39 L110,56 Q114,62 122,62 L232,62 Q240,62 240,70 L240,201 Q240,209 232,209 L25,209 Q17,209 17,201 Z"));
    private static readonly Geometry FolderFront = Frozen(Geometry.Parse("M17,152 Q17,142 27,142 L94,142 Q102,142 108,137 L116,131 Q120,128 128,128 L232,128 Q240,128 240,136 L240,197 Q240,205 232,205 L25,205 Q17,205 17,197 Z"));
    private static readonly Rect FolderWindow = new(22, 64, 214, 141);
    private static readonly Brush BackBrush = Frozen(new LinearGradientBrush(new GradientStopCollection
        { new(Color.FromRgb(0xFD, 0xBE, 0x18), 0), new(Color.FromRgb(0xF1, 0xB2, 0x20), 0.6), new(Color.FromRgb(0xE6, 0xA9, 0x28), 1) }, 90));
    private static readonly Brush FrontBrush = Frozen(new LinearGradientBrush(new GradientStopCollection
        { new(Color.FromRgb(0xFF, 0xE9, 0xA4), 0), new(Color.FromRgb(0xFF, 0xD6, 0x66), 0.6), new(Color.FromRgb(0xFF, 0xC9, 0x3F), 1) }, new Point(0, 0), new Point(0.4, 1)));
    private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    private static readonly object _contentFolderLock = new();
    private static readonly HashSet<string> WicExts = new(StringComparer.OrdinalIgnoreCase) { "jpg", "jpeg", "jpe", "jfif", "png", "bmp", "gif", "tif", "tiff", "webp" };
    /// <summary>
    /// A video's frame at 10% of its length, or a picture Windows can't decode (HEIC, AVIF…), made by FFmpeg from FileHub's
    /// library (<see cref="Library.FFmpeg"/>); null without it. Each is its own process, so lanes run truly side by side
    /// (Windows' thumbnailer funnels every program's requests through one helper), and a stuck one is ended at 15 s.
    /// </summary>
    /// <summary>Video lengths in seconds the thumbnail pass looked up ahead (taken once used), so FFmpeg needn't probe.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, double> KnownLengths = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, BitmapSource?> TypeIcons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The icon Windows shows for this kind of item (by extension, or a plain folder), with no access to the item itself.</summary>
    public static BitmapSource? TypeIcon(string path, bool isDirectory, int size)
    {
        int list = size <= 16 ? 1 /* SHIL_SMALL */ : size <= 32 ? 0 /* SHIL_LARGE */ : size <= 48 ? 2 /* SHIL_EXTRALARGE */ : 4 /* SHIL_JUMBO */;
        string ext = isDirectory ? "" : FileTypes.ExtensionOf(path);
        // a drive root: Windows' stock drive icon (GetDriveType reads no disk)
        int stock = isDirectory && path.Length is 2 or 3 && path[1] == ':' ? (new DriveInfo(path[..1]).DriveType == DriveType.Removable ? 7 /* SIID_DRIVEREMOVE */ : 8 /* SIID_DRIVEFIXED */) : -1;
        string key = list + "|" + (stock >= 0 ? "<drive" + stock + ">" : isDirectory ? "<dir>" : ext);
        lock (TypeIcons) if (TypeIcons.TryGetValue(key, out var known)) return known;
        BitmapSource? bmp = null;
        try
        {
            var info = new Native.SHFILEINFO();
            Native.SHGetFileInfoW(isDirectory ? "folder" : "x." + ext, isDirectory ? Native.FILE_ATTRIBUTE_DIRECTORY : Native.FILE_ATTRIBUTE_NORMAL, ref info,
                (uint)Marshal.SizeOf<Native.SHFILEINFO>(), 0x4000 /* SHGFI_SYSICONINDEX */ | Native.SHGFI_USEFILEATTRIBUTES);
            var si = new SHSTOCKICONINFO { cbSize = (uint)Marshal.SizeOf<SHSTOCKICONINFO>() };
            if (stock >= 0 && SHGetStockIconInfo(stock, 0x4000 /* SHGSI_SYSICONINDEX */, ref si) == 0) info.iIcon = si.iSysImageIndex;
            var iid = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");
            // a raw pointer used as an HIMAGELIST: an IImageList wrapper made on the UI thread fails on worker threads (E_NOINTERFACE)
            if (SHGetImageList(list, ref iid, out IntPtr images) == 0 && images != IntPtr.Zero)
            {
                IntPtr hicon = ImageList_GetIcon(images, info.iIcon, 1 /* ILD_TRANSPARENT */);
                Marshal.Release(images);
                if (hicon != IntPtr.Zero)
                    try { bmp = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(hicon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); bmp.Freeze(); }
                    finally { Native.DestroyIcon(hicon); }
            }
        }
        catch (Exception e) { Log.Warn($"Type icon for {key}: {e.Message}"); return null; }   // not kept: the next ask tries again
        lock (TypeIcons) TypeIcons[key] = bmp;
        return bmp;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHSTOCKICONINFO { public uint cbSize; public IntPtr hIcon; public int iSysImageIndex; public int iIcon; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szPath; }
    [DllImport("shell32.dll")] private static extern int SHGetStockIconInfo(int siid, uint flags, ref SHSTOCKICONINFO info);
    [DllImport("shell32.dll")] private static extern int SHGetImageList(int list, ref Guid iid, out IntPtr images);
    [DllImport("comctl32.dll")] private static extern IntPtr ImageList_GetIcon(IntPtr himl, int i, int flags);

    public static BitmapSource? FromShell(string path, int size, int flags)
    {
        IntPtr hbmp = IntPtr.Zero;
        try
        {
            var iid = Native.IID_IShellItemImageFactory;
            int hr = Native.SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var factory);
            if (hr != 0 || factory == null) return null;
            try
            {
                hr = factory.GetImage(new Native.SIZE(size, size), flags, out hbmp);
                if (hr != 0 || hbmp == IntPtr.Zero) return null;
                return HBitmapToSource(hbmp);
            }
            finally { Marshal.ReleaseComObject(factory); }
        }
        catch (Exception ex) { Log.Warn("Shell image failed for " + path + ": " + ex.Message); return null; }
        finally { if (hbmp != IntPtr.Zero) Native.DeleteObject(hbmp); }
    }

    /// <summary>Converts a 32bpp HBITMAP (premultiplied BGRA) to a frozen BitmapSource keeping alpha.</summary>
    internal static BitmapSource? HBitmapToSource(IntPtr hbmp)
    {
        if (Native.GetObject(hbmp, Marshal.SizeOf<Native.BITMAP>(), out var bm) == 0) return null;
        int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
        if (w <= 0 || h <= 0) return null;
        var bi = new Native.BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>(),
            biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32, biCompression = Native.BI_RGB,
        };
        int stride = w * 4;
        var buffer = Marshal.AllocHGlobal(stride * h);
        IntPtr hdc = Native.GetDC(IntPtr.Zero);
        try
        {
            int lines = Native.GetDIBits(hdc, hbmp, 0, (uint)h, buffer, ref bi, Native.DIB_RGB_COLORS);
            if (lines == 0) return null;
            // if the source had no alpha channel at all (all zero), treat as opaque
            bool anyAlpha = false, straight = false;
            unsafe
            {
                byte* p = (byte*)buffer;
                for (int i = 3; i < stride * h; i += 4) if (p[i] != 0) { anyAlpha = true; break; }
                if (!anyAlpha) for (int i = 3; i < stride * h; i += 4) p[i] = 255;
                // some providers (folder previews at 256 px) hand back straight, not premultiplied, alpha: a see-through
                // pixel still white. Read as premultiplied, that white is painted on: a white square behind the folder
                else for (int i = 3; i < stride * h; i += 4) if (p[i - 1] > p[i] || p[i - 2] > p[i] || p[i - 3] > p[i]) { straight = true; break; }
            }
            var bmp = BitmapSource.Create(w, h, 96, 96, straight ? PixelFormats.Bgra32 : PixelFormats.Pbgra32, null, buffer, stride * h, stride);
            bmp.Freeze();
            return bmp;
        }
        finally
        {
            Native.ReleaseDC(IntPtr.Zero, hdc);
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _typeOverlay = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether Explorer badges this type's thumbnails with its icon (the default program's, e.g. VLC's cone on videos):
    /// yes unless the type's ProgID sets an empty TypeOverlay. Cached per extension.
    /// </summary>
    public static bool ShowsTypeOverlay(string ext) => _typeOverlay.GetOrAdd(ext, e =>
    {
        try
        {
            var sb = new System.Text.StringBuilder(260); uint n = 260;
            if (Native.AssocQueryStringW(0, Native.ASSOCSTR_PROGID, "." + e, null, sb, ref n) != 0 || sb.Length == 0) return true;
            using var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(sb.ToString());
            return !(key?.GetValue("TypeOverlay") is string s && s.Length == 0);
        }
        catch { return true; }
    });

    /// <summary>Friendly type name ("Text Document") from the shell, cached per extension.</summary>
    public static string GetTypeName(string nameOrPath, bool isDirectory)
    {
        if (isDirectory) return "File folder";
        string ext = FileTypes.ExtensionOf(nameOrPath);
        lock (_typeNames)
        {
            if (_typeNames.TryGetValue(ext, out var cached)) return cached;
        }
        string result;
        try
        {
            var info = new Native.SHFILEINFO();
            var r = Native.SHGetFileInfoW("x." + ext, Native.FILE_ATTRIBUTE_NORMAL, ref info, (uint)Marshal.SizeOf<Native.SHFILEINFO>(), Native.SHGFI_TYPENAME | Native.SHGFI_USEFILEATTRIBUTES);
            result = r != IntPtr.Zero && !string.IsNullOrWhiteSpace(info.szTypeName) ? info.szTypeName : (ext.Length > 0 ? ext.ToUpperInvariant() + " File" : "File");
        }
        catch { result = ext.Length > 0 ? ext.ToUpperInvariant() + " File" : "File"; }
        lock (_typeNames) _typeNames[ext] = result;
        return result;
    }

    public void ClearMemory()
    {
        lock (_lock) { _mem.Clear(); _lru.Clear(); _memBytes = 0; }
    }
}

/// <summary>A tile on screen wanting its 512 px picture; the callback gets it (or null) on the UI thread.</summary>
public sealed record SharpRequest(string Path, bool IsDirectory, long Modified, Action<BitmapSource?> Callback);

/// <summary>
/// Background icon/thumbnail loader. LIFO so the most recently requested (= currently visible) items
/// load first. Completed images are delivered on the UI dispatcher.
/// </summary>
public sealed class ImageLoader : IDisposable
{
    private readonly ShellImaging _imaging;
    private readonly Stack<LoadRequest> _stack = new();
    // one load per image; a second request while it waits joins it (it used to be dropped, and that item never got its
    // picture: a folder's thumbnails stayed missing until a new window asked again)
    private readonly Dictionary<string, LoadRequest> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Thread> _threads = new();

    // what each view's tiles on screen want sharper, replaced whole each time: what scrolled away is never made
    private readonly Dictionary<object, Queue<SharpRequest>> _sharp = new();
    private readonly HashSet<string> _sharpRunning = new(StringComparer.OrdinalIgnoreCase);
    private int _sharpMax;

    private sealed record LoadRequest(string Key, string Path, bool IsDirectory, int Size, bool Thumbnail, long Modified)
    {
        public int Attempt { get; init; }
        public Action<BitmapSource?>? Callback;
        public string Id => Key + "|" + Path;
    }

    public ImageLoader(ShellImaging imaging, int workers = 0)
    {
        _imaging = imaging;
        if (workers <= 0) workers = Math.Clamp(Environment.ProcessorCount / 2, 3, 8);   // picture thumbnails decode in parallel
        _sharpMax = Math.Max(1, workers / 2);   // the rest stay free for the tiles scrolled to next
        for (int i = 0; i < workers; i++)
        {
            var t = new Thread(Worker) { IsBackground = true, Name = "FileHub.ImageLoader" + i };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            _threads.Add(t);
        }
    }

    /// <summary>Returns a cached image immediately, otherwise queues a load and returns null. On a sleeping drive the type's
    /// icon comes back at once; a thumbnail still loads and replaces it through the callback.</summary>
    public BitmapSource? Request(string path, bool isDirectory, int size, bool thumbnail, long modified, Action<BitmapSource?> callback)
    {
        string key = ShellImaging.KeyFor(path, isDirectory, size, thumbnail, modified);
        var cached = _imaging.TryGetCached(key);
        if (cached != null) return cached;
        // a sleeping drive's plain icons are never cached under their own path (they'd outlive the sleep), so loading them
        // in the background drew every row blank, then one by one, on each visit
        var standIn = DriveState.IsAsleep(path) ? ShellImaging.TypeIcon(path, isDirectory, size) : null;
        if (standIn != null && key[0] != 't') return standIn;
        lock (_lock)
        {
            if (_pending.TryGetValue(key + "|" + path, out var req)) req.Callback += callback;   // joins the waiting load, which moves up (it's in view again)
            else _pending[key + "|" + path] = req = new LoadRequest(key, path, isDirectory, size, thumbnail, modified) { Callback = callback };
            _stack.Push(req);
            if (_stack.Count > 2000)
            {
                // drop the oldest requests (scrolled out of view long ago); they're told so (null), so they ask again when seen
                var keep = _stack.Take(1000).ToArray();
                var kept = new HashSet<LoadRequest>(keep, ReferenceEqualityComparer.Instance);
                foreach (var r in _stack.Skip(1000))
                    if (!kept.Contains(r) && _pending.Remove(r.Id)) Deliver(r.Callback, null);
                _stack.Clear();
                foreach (var r in Enumerable.Reverse(keep)) _stack.Push(r);
            }
            _signal.Release();
        }
        return standIn;
    }

    /// <summary>The 512 px pictures <paramref name="view"/> wants now, in place of what it wanted before. Loaded after
    /// every ordinary picture waiting; ones in memory are handed over at once.</summary>
    public void Sharpen(object view, IReadOnlyList<SharpRequest> wanted)
    {
        var queue = new Queue<SharpRequest>();
        foreach (var r in wanted)
            if (_imaging.CachedSharp(r) is { } hit) r.Callback(hit); else queue.Enqueue(r);
        lock (_lock)
        {
            if (queue.Count == 0) { _sharp.Remove(view); return; }
            _sharp[view] = queue;
            _signal.Release(queue.Count);
        }
    }

    private SharpRequest? NextSharpNoLock()
    {
        while (_sharp.Count > 0 && _sharpRunning.Count < _sharpMax)
        {
            var (view, queue) = _sharp.First();
            var r = queue.Dequeue();
            if (queue.Count == 0) _sharp.Remove(view);
            if (_sharpRunning.Add(r.Path)) return r;   // already being made: that one answers it
        }
        return null;
    }

    private void Worker()
    {
        var ct = _cts.Token;
        while (!ct.IsCancellationRequested)
        {
            try { _signal.Wait(ct); } catch (OperationCanceledException) { return; }
            LoadRequest? req = null;
            SharpRequest? sharp = null;
            lock (_lock)
            {
                // the same request can be on the stack twice (asked again): only its first pop loads it
                if (_stack.Count > 0) { req = _stack.Pop(); if (!(_pending.TryGetValue(req.Id, out var cur) && cur == req && _pending.Remove(req.Id))) req = null; }
                else sharp = NextSharpNoLock();
            }
            if (sharp != null)
            {
                BitmapSource? big = null;
                try { big = _imaging.GetSharp(sharp); }
                catch (Exception ex) { Log.Warn("Image load failed: " + ex.Message); }
                Deliver(sharp.Callback, big);
                // one that had to wait for a free turn gave up its signal
                lock (_lock) { _sharpRunning.Remove(sharp.Path); if (_sharp.Count > 0) _signal.Release(); }
                continue;
            }
            if (req == null) continue;
            BitmapSource? img = null; bool retry = false;
            try { img = _imaging.GetImage(req.Path, req.IsDirectory, req.Size, req.Thumbnail, req.Modified, out retry); }
            catch (Exception ex) { Log.Warn("Image load failed: " + ex.Message); }
            Deliver(req.Callback, img);
            // the icon shows meanwhile; the thumbnail is asked for again after 3, 6, 12, 24, 48 and 96 s
            if (retry && req.Attempt < 6)
                _ = Task.Delay(3000 << req.Attempt, ct).ContinueWith(_ => Requeue(req with { Attempt = req.Attempt + 1 }), TaskContinuationOptions.OnlyOnRanToCompletion);
        }
    }

    private void Requeue(LoadRequest req)
    {
        lock (_lock)
        {
            if (_pending.TryGetValue(req.Id, out var cur)) { cur.Callback += req.Callback; return; }   // asked again meanwhile: that load answers both
            _pending[req.Id] = req;
            _stack.Push(req);
            _signal.Release();
        }
    }

    private static void Deliver(Action<BitmapSource?>? cb, BitmapSource? img)
    {
        if (cb == null) return;
        try { Application.Current?.Dispatcher.Post(() => cb(img), System.Windows.Threading.DispatcherPriority.Background); } catch { }
    }

    public void Dispose() => _cts.Cancel();
}
