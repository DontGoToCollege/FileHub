using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileHub.Core.Search;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>A picture decoded for the viewer: a frozen bitmap (null on failure), the picture's true upright size, its
/// frame count (more than 1: animated) and why it failed.</summary>
public sealed record DecodedPicture(BitmapSource? Image, int Width, int Height, int Frames, string? Error, bool ViaFfmpeg)
{
    public long Bytes => Image == null ? 0 : (long)Image.PixelWidth * Image.PixelHeight * 4;
}

/// <summary>
/// The media viewer's decoder (never on the UI thread). Routed by extension, never "try WIC on everything": WIC for the
/// formats Windows reads (FFmpeg when WIC fails), FFmpeg for the rest. The file is read into memory with sharing that
/// allows rename and delete, then closed; colour profiles and EXIF orientation are applied once, here.
/// </summary>
public static class PictureDecoder
{
    private static readonly HashSet<string> WicExts = new(StringComparer.OrdinalIgnoreCase) { "jpg", "jpeg", "jpe", "jfif", "png", "apng", "gif", "bmp", "tif", "tiff", "webp", "ico", "jxr", "wdp" };
    private static readonly HashSet<string> FfmpegExts = new(StringComparer.OrdinalIgnoreCase) { "heic", "heif", "avif", "jxl", "exr", "hdr", "psd", "tga", "dds", "qoi", "jp2", "pcx", "ppm", "pgm", "sgi" };
    private static readonly HashSet<string> RawExts = new(StringComparer.OrdinalIgnoreCase) { "cr2", "cr3", "nef", "nrw", "arw", "dng", "orf", "rw2", "raf", "pef", "srw" };

    /// <summary>Pictures the viewer decodes itself.</summary>
    public static bool Decodes(string ext) => WicExts.Contains(ext) || FfmpegExts.Contains(ext);
    /// <summary>Opening it (Enter, double-click) shows it in the viewer even when another app is its default: the everyday photo
    /// formats. The rest (psd, exr, tga, dds…) are mostly edited, so they go to their default app and only preview here (owner, 2026-12-21).</summary>
    public static bool ViewerFirst(string ext) => WicExts.Contains(ext) || ext.ToLowerInvariant() is "heic" or "heif" or "avif" or "jxl";
    /// <summary>Camera RAW: shown as the largest JPEG the camera stored in it (RawPreview); the RAW itself is never developed.</summary>
    public static bool IsRaw(string ext) => RawExts.Contains(ext);
    public static bool Handles(string ext) => Decodes(ext) || IsRaw(ext);
    public static bool ViaFfmpeg(string ext) => FfmpegExts.Contains(ext);

    /// <summary>The GPU's largest texture, read once on the UI thread: a bigger bitmap makes WPF draw in software.</summary>
    public static int MaxTexture = 8192;

    /// <summary>Decodes to fit <paramref name="maxLongSide"/> px on the long side (never past <see cref="MaxTexture"/>).
    /// Throws OperationCanceledException when cancelled.</summary>
    public static DecodedPicture Decode(string path, int maxLongSide, CancellationToken ct, bool whole = false)
    {
        string ext = FileTypes.ExtensionOf(path);
        int max = whole ? int.MaxValue : Math.Clamp(maxLongSide, 16, MaxTexture);   // whole: every pixel (cropping), never for the screen
        string? wicError = null;
        if (WicExts.Contains(ext))
        {
            try { return FromWic(ReadAll(path, ct), ext, max, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return Fail("it's gone"); }
            catch (UnauthorizedAccessException) { return Fail("access denied"); }
            catch (Exception e) { wicError = e.Message; }   // Windows' WebP extension can be missing: FFmpeg reads it anyway
        }
        else if (IsRaw(ext))
        {
            try { return FromRaw(path, max, ct); }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { return Fail(e.Message); }
        }
        else if (!FfmpegExts.Contains(ext)) return Fail("not a picture FileHub decodes");
        ct.ThrowIfCancellationRequested();
        if (Library.FFmpeg.MainPath is not { } ffmpeg) return Fail(wicError ?? "FFmpeg isn't installed: Hub → Dependencies");
        DecodedPicture d;
        try { d = FromFfmpeg(ffmpeg, path, max, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { d = Fail(e.Message); }
        return d.Image == null && wicError != null ? Fail(wicError) : d;
    }

    /// <summary>Every pixel, by FFmpeg whatever the kind: for what Windows' codecs can't read, or read only a piece of.</summary>
    internal static DecodedPicture ByFfmpeg(string path, CancellationToken ct)
        => Library.FFmpeg.MainPath is { } ffmpeg ? FromFfmpeg(ffmpeg, path, int.MaxValue, ct) : Fail("FFmpeg isn't installed: Hub → Dependencies");

    /// <summary>A RAW's stored JPEG, turned as the RAW says; the next smaller one when it's damaged.</summary>
    private static DecodedPicture FromRaw(string path, int max, CancellationToken ct)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        string why = "no picture is stored in it";
        foreach (var j in RawPreview.Find(fs, ct).Take(3))
            try
            {
                var data = new byte[j.Length];
                fs.Position = j.At;
                for (int n = 0; n < data.Length; n += 4 << 20) { ct.ThrowIfCancellationRequested(); fs.ReadExactly(data, n, Math.Min(4 << 20, data.Length - n)); }
                return FromWic(data, "jpg", max, ct, turn: j.Turn);
            }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { why = e.Message; }
        return Fail(why);
    }

    private static DecodedPicture Fail(string why) => new(null, 0, 0, 0, why.Trim(), false);

    /// <summary>The whole file, read with sharing that lets the list rename, move or delete it meanwhile; then closed.</summary>
    private static byte[] ReadAll(string path, CancellationToken ct)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        var buf = new byte[fs.Length];
        int n = 0;
        while (n < buf.Length && fs.Read(buf, n, Math.Min(4 << 20, buf.Length - n)) is int r and > 0) { n += r; ct.ThrowIfCancellationRequested(); }
        return n == buf.Length ? buf : buf[..n];   // shorter: written to meanwhile
    }

    private static DecodedPicture FromWic(byte[] data, string ext, int max, CancellationToken ct, bool viaFfmpeg = false, ushort turn = 0)
    {
        var ms = new MemoryStream(data, writable: false);
        var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);   // not IgnoreColorProfile: that hides ColorContexts (the pixels below are decoded with it)
        var frame = dec.Frames[0];
        if (ext.Equals("ico", StringComparison.OrdinalIgnoreCase)) frame = dec.Frames.OrderByDescending(f => f.PixelWidth).First();   // the biggest size, not the first (often 16 px)
        int w = frame.PixelWidth, h = frame.PixelHeight;
        int frames = ext.ToLowerInvariant() switch { "gif" or "webp" => dec.Frames.Count, "png" or "apng" => ApngFrames(data), _ => 1 };
        ushort orientation = 1;
        try { if (frame.Metadata is BitmapMetadata m && m.GetQuery("System.Photo.Orientation") is ushort o) orientation = o; } catch { }
        if (turn > 0) orientation = turn;
        ColorContext? profile = null;
        if (!ext.Equals("ico", StringComparison.OrdinalIgnoreCase)) try { if (frame.ColorContexts is { Count: > 0 } cc) profile = cc.First(); } catch { }
        ct.ThrowIfCancellationRequested();

        BitmapSource bmp;
        bool convert = profile != null && !IsSrgb(profile);
        if (ext.Equals("ico", StringComparison.OrdinalIgnoreCase)) bmp = frame;
        // a full-size buffer is held for a moment (3 bytes a pixel): panoramas past 50 MP decode the usual way
        else if (!convert && JpegExts.Contains(ext) && (long)w * h <= 50_000_000 && ProgressiveScans(data) is var scans and > 1
                 && FromProgressive(data, scans, w, h, max, orientation) is { } fast) bmp = fast;
        else
        {
            ms.Position = 0;
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.StreamSource = ms;
            bi.CacheOption = BitmapCacheOption.OnLoad;
            // colour, once: WIC applies a non-sRGB profile while decoding (ColorConvertedBitmap refuses the decoder's own
            // ColorContext: "not valid"); untagged and sRGB pictures skip the transform
            bi.CreateOptions = convert ? BitmapCreateOptions.None : BitmapCreateOptions.IgnoreColorProfile;
            // the decode size is of the stored (unrotated) image; Rotation turns it after scaling (checked 2026-12-19)
            if (Math.Max(w, h) > max) { if (w >= h) bi.DecodePixelWidth = max; else bi.DecodePixelHeight = max; }
            bi.Rotation = (Rotation)(Degrees(orientation) / 90);
            bi.EndInit();
            bmp = Mirror(bi, orientation);
        }
        // CMYK never reaches the screen as CMYK (WIC's CMYK to sRGB)
        if (bmp.Format == PixelFormats.Cmyk32) bmp = new CachedBitmap(new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        bmp.Freeze();
        bool turned = orientation is 5 or 6 or 7 or 8;
        return new(bmp, turned ? h : w, turned ? w : h, frames, null, viaFfmpeg);
    }

    /// <summary>EXIF orientation as a clockwise turn; the mirrored ones (2, 4, 5, 7) are that turn then a left-right flip
    /// (5, transpose: 90 + flip; 7, transverse: 270 + flip).</summary>
    internal static int Degrees(ushort orientation) => orientation switch { 6 or 5 => 90, 3 or 4 => 180, 8 or 7 => 270, _ => 0 };
    internal static bool Mirrored(ushort orientation) => orientation is 2 or 4 or 5 or 7;

    /// <summary>The left-right flip a mirrored orientation needs after its turn (<see cref="Degrees"/>); others unchanged.</summary>
    internal static BitmapSource Mirror(BitmapSource turned, ushort orientation) => !Mirrored(orientation) ? turned
        : new CachedBitmap(new TransformedBitmap(turned, new ScaleTransform(-1, 1)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

    /// <summary>A progressive JPEG (web downloads, Instagram's): WIC decodes the whole file once just to count its scans
    /// unless the last level is set first, so it's set from our own count: the same pixels in about half the time
    /// (10 MP 130 → 70 ms, 24 MP 625 → 320 ms, measured 2026-12-21). WPF can't reach the level, so this is WIC's own COM.
    /// Scaled and turned upright in WPF afterwards (WIC's scaler pulls rows in strips, which brings the slow decode back).
    /// Null when anything is unusual (not 24-bit BGR, the count refused): the caller decodes the usual way.</summary>
    private static BitmapSource? FromProgressive(byte[] data, int scans, int w, int h, int max, ushort orientation)
    {
        IntPtr stream = IntPtr.Zero;
        IWICBitmapDecoder? dec = null; IWICBitmapFrameDecode? f = null;
        try
        {
            stream = SHCreateMemStream(data, (uint)data.Length);
            if (stream == IntPtr.Zero) return null;
            Wic.Value.CreateDecoderFromStream(stream, IntPtr.Zero, 0, out dec);
            dec.GetFrame(0, out f);
            f.GetPixelFormat(out var pf);
            if (pf != Bgr24) return null;
            Debug.Assert(LevelCount(f) == scans, "scan count differs from WIC's level count");
            ((IWICProgressiveLevelControl)f).SetCurrentLevel((uint)scans - 1);
            var wb = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr24, null);
            wb.Lock();
            try { f.CopyPixels(IntPtr.Zero, (uint)wb.BackBufferStride, (uint)(wb.BackBufferStride * h), wb.BackBuffer); }
            finally { wb.Unlock(); }
            int deg = Degrees(orientation);
            var t = new TransformGroup();
            if (Math.Max(w, h) > max) t.Children.Add(new ScaleTransform((double)max / Math.Max(w, h), (double)max / Math.Max(w, h)));
            if (deg != 0) t.Children.Add(new RotateTransform(deg));
            if (Mirrored(orientation)) t.Children.Add(new ScaleTransform(-1, 1));
            if (t.Children.Count == 0) return wb;
            return new CachedBitmap(new TransformedBitmap(wb, t), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        }
        catch { return null; }
        finally
        {
            // the decoder holds the whole picture's coefficients (~70 MB at 24 MP): let go now, not at the next GC
            if (f != null) Marshal.ReleaseComObject(f);
            if (dec != null) Marshal.ReleaseComObject(dec);
            if (stream != IntPtr.Zero) Marshal.Release(stream);
        }
    }

    private static uint LevelCount(IWICBitmapFrameDecode f) { ((IWICProgressiveLevelControl)f).GetLevelCount(out uint n); return n; }

    /// <summary>A progressive JPEG's scan count (= WIC's progressive levels); 0 for a baseline one. Walks the marker
    /// segments (an EXIF thumbnail's scans sit inside APP1 and are skipped with it) and steps over each scan's entropy
    /// data, where 0xFF is only ever followed by 0x00 or a restart marker.</summary>
    private static int ProgressiveScans(byte[] d)
    {
        bool progressive = false; int scans = 0;
        for (int i = 2; i + 4 <= d.Length;)
        {
            if (d[i] != 0xFF) { i++; continue; }
            byte m = d[i + 1];
            if (m is 0xFF or 0x00 or >= 0xD0 and <= 0xD7) { i += m == 0xFF ? 1 : 2; continue; }   // fill byte, stuffed zero, restart
            if (m == 0xD9) break;   // end of image
            if (m is 0xC0 or 0xC1 or 0xC3) return 0;   // baseline, extended or lossless
            if (m == 0xC2) progressive = true;
            i += 2 + (d[i + 2] << 8 | d[i + 3]);
            if (m != 0xDA) continue;
            if (!progressive) return 0;
            scans++;
            while (i + 1 < d.Length && !(d[i] == 0xFF && d[i + 1] != 0x00 && d[i + 1] is not (>= 0xD0 and <= 0xD7))) i++;
        }
        return progressive ? scans : 0;
    }

    private static readonly HashSet<string> JpegExts = new(StringComparer.OrdinalIgnoreCase) { "jpg", "jpeg", "jpe", "jfif" };
    private static readonly Guid Bgr24 = new("6fddc324-4e03-4bfe-b185-3d77768dc90c");   // GUID_WICPixelFormat24bppBGR
    private static readonly Lazy<IWICImagingFactory> Wic = new(() => (IWICImagingFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("cacaf262-9370-4615-a13b-9f5539da4c0a"))!)!);

    [DllImport("shlwapi.dll")] private static extern IntPtr SHCreateMemStream(byte[] data, uint len);

    [ComImport, Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWICImagingFactory
    {
        void CreateDecoderFromFilename();
        void CreateDecoderFromStream(IntPtr stream, IntPtr vendor, int options, out IWICBitmapDecoder decoder);
    }

    [ComImport, Guid("9EDDE9E7-8DEE-47ea-99DF-E6FAF2ED44BF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWICBitmapDecoder
    {
        void QueryCapability(); void Initialize(); void GetContainerFormat(); void GetDecoderInfo(); void CopyPalette();
        void GetMetadataQueryReader(); void GetPreview(); void GetColorContexts(); void GetThumbnail(); void GetFrameCount();
        void GetFrame(uint index, out IWICBitmapFrameDecode frame);
    }

    [ComImport, Guid("3B16811B-6A43-4ec9-A813-3D930C13B940"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWICBitmapFrameDecode
    {
        void GetSize(out uint w, out uint h);
        void GetPixelFormat(out Guid format);
        void GetResolution(); void CopyPalette();
        void CopyPixels(IntPtr rect, uint stride, uint size, IntPtr buffer);
    }

    [ComImport, Guid("DAAC296F-7AA5-4dbf-8D15-225C5976F891"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWICProgressiveLevelControl
    {
        void GetLevelCount(out uint levels);
        void GetCurrentLevel(out uint level);
        void SetCurrentLevel(uint level);
    }

    /// <summary>An sRGB profile changes nothing: skip the transform (~60 ms on a 24 MP photo at 1920 px). Matched by its
    /// red, green and blue primaries (rXYZ/gXYZ/bXYZ), not its name: a display profile mentioning "sRGB" isn't sRGB.
    /// A profile without them (LUT-based) is transformed.</summary>
    private static bool IsSrgb(ColorContext cc)
    {
        try
        {
            using var s = cc.OpenProfileStream();
            if (s.Length is < 132 or > 1 << 20) return false;
            var b = new byte[s.Length]; s.ReadExactly(b);
            int U(int o) => b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3];
            ReadOnlySpan<double> srgb = [0.4361, 0.2225, 0.0139, 0.3851, 0.7169, 0.0971, 0.1431, 0.0606, 0.7141];   // D50-adapted
            int found = 0;
            for (int i = 0, n = Math.Min(U(128), 200); i < n && 132 + i * 12 + 12 <= b.Length; i++)
            {
                int e = 132 + i * 12, sig = U(e), off = U(e + 4);
                int k = sig switch { 0x7258595A => 0, 0x6758595A => 1, 0x6258595A => 2, _ => -1 };   // rXYZ gXYZ bXYZ
                if (k < 0) continue;
                if (off < 0 || off + 20 > b.Length) return false;
                for (int c = 0; c < 3; c++) if (Math.Abs(U(off + 8 + c * 4) / 65536.0 - srgb[k * 3 + c]) > 0.003) return false;
                found++;
            }
            return found == 3;
        }
        catch { return false; }
    }

    /// <summary>An APNG's frame count (its acTL chunk comes before the first IDAT); 1 for a still PNG.</summary>
    private static int ApngFrames(byte[] d)
    {
        for (int p = 8; p + 12 <= d.Length;)
        {
            int len = d[p] << 24 | d[p + 1] << 16 | d[p + 2] << 8 | d[p + 3];
            var type = d.AsSpan(p + 4, 4);
            if (type.SequenceEqual("IDAT"u8) || len < 0 || len > d.Length - p - 12) return 1;
            if (type.SequenceEqual("acTL"u8) && p + 12 <= d.Length) return Math.Max(1, d[p + 8] << 24 | d[p + 9] << 16 | d[p + 10] << 8 | d[p + 11]);
            p += 12 + len;
        }
        return 1;
    }

    /// <summary>FFmpeg's first frame, unscaled, as a PNG over a pipe (stored, not compressed: encoding is the slow part),
    /// then scaled by WIC, so the true size comes from the PNG itself. FFmpeg 7.1+ joins HEIC/AVIF tile grids when
    /// it picks the stream itself (no -map: 0:V:0 would be one 512 px tile) and turns the picture upright.</summary>
    private static DecodedPicture FromFfmpeg(string ffmpeg, string path, int max, CancellationToken ct)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-nostdin", "-hide_banner", "-v", "error", "-i", path, "-frames:v", "1", "-pix_fmt", "rgba", "-f", "image2pipe", "-c:v", "png", "-compression_level", "0", "-" })
            psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        try { Native.AllowEfficiencyMode(p.Handle, false); } catch { }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(30_000);
        using var kill = limit.Token.Register(() => { try { p.Kill(true); } catch { } });
        var err = p.StandardError.ReadToEndAsync();
        var png = new MemoryStream();
        try { p.StandardOutput.BaseStream.CopyTo(png); } catch (IOException) { }
        p.WaitForExit();
        ct.ThrowIfCancellationRequested();
        if (limit.IsCancellationRequested) return Fail("FFmpeg gave up after 30 s");
        string e = err.Wait(2000) ? err.Result.Trim() : "";
        if (p.ExitCode != 0 || png.Length < 8)
            return Fail(e.Length > 0 ? e.Split('\n')[^1].Trim() : $"FFmpeg couldn't read it (exit code {p.ExitCode})");
        return FromWic(png.ToArray(), "png", max, ct, viaFfmpeg: true) with { Frames = 1 };
    }
}
