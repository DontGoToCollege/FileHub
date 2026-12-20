using System.IO;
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
    /// <summary>Camera RAW: shown as its stored thumbnail (a preview) until RAW previews come.</summary>
    public static bool IsRaw(string ext) => RawExts.Contains(ext);
    public static bool Handles(string ext) => Decodes(ext) || IsRaw(ext);
    public static bool ViaFfmpeg(string ext) => FfmpegExts.Contains(ext);

    /// <summary>The GPU's largest texture, read once on the UI thread: a bigger bitmap makes WPF draw in software.</summary>
    public static int MaxTexture = 8192;

    /// <summary>Decodes to fit <paramref name="maxLongSide"/> px on the long side (never past <see cref="MaxTexture"/>).
    /// Throws OperationCanceledException when cancelled.</summary>
    public static DecodedPicture Decode(string path, int maxLongSide, CancellationToken ct)
    {
        string ext = FileTypes.ExtensionOf(path);
        int max = Math.Clamp(maxLongSide, 16, MaxTexture);
        string? wicError = null;
        if (WicExts.Contains(ext))
        {
            // shortcut: progressive JPEGs (web downloads) take WIC ~500 ms at any size (DCT scaling doesn't help them);
            // FFmpeg is ~280 ms but ignores ICC profiles. Route them there only if the Slow viewer lines show it matters.
            try { return FromWic(ReadAll(path, ct), ext, max, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return Fail("it's gone"); }
            catch (UnauthorizedAccessException) { return Fail("access denied"); }
            catch (Exception e) { wicError = e.Message; }   // Windows' WebP extension can be missing: FFmpeg reads it anyway
        }
        else if (!FfmpegExts.Contains(ext)) return Fail("not a picture FileHub decodes");
        ct.ThrowIfCancellationRequested();
        if (Library.FFmpeg.MainPath is not { } ffmpeg) return Fail(wicError ?? "FFmpeg isn't installed: Hub → Dependencies");
        DecodedPicture d;
        try { d = FromFfmpeg(ffmpeg, path, max, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { d = Fail(e.Message); }
        return d.Image == null && wicError != null ? Fail(wicError) : d;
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

    private static DecodedPicture FromWic(byte[] data, string ext, int max, CancellationToken ct, bool viaFfmpeg = false)
    {
        var ms = new MemoryStream(data, writable: false);
        var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);   // not IgnoreColorProfile: that hides ColorContexts (the pixels below are decoded with it)
        var frame = dec.Frames[0];
        if (ext.Equals("ico", StringComparison.OrdinalIgnoreCase)) frame = dec.Frames.OrderByDescending(f => f.PixelWidth).First();   // the biggest size, not the first (often 16 px)
        int w = frame.PixelWidth, h = frame.PixelHeight;
        int frames = ext.ToLowerInvariant() switch { "gif" or "webp" => dec.Frames.Count, "png" or "apng" => ApngFrames(data), _ => 1 };
        ushort orientation = 1;
        try { if (frame.Metadata is BitmapMetadata m && m.GetQuery("System.Photo.Orientation") is ushort o) orientation = o; } catch { }
        ColorContext? profile = null;
        if (!ext.Equals("ico", StringComparison.OrdinalIgnoreCase)) try { if (frame.ColorContexts is { Count: > 0 } cc) profile = cc.First(); } catch { }
        ct.ThrowIfCancellationRequested();

        BitmapSource bmp;
        if (ext.Equals("ico", StringComparison.OrdinalIgnoreCase)) bmp = frame;
        else
        {
            ms.Position = 0;
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.StreamSource = ms;
            bi.CacheOption = BitmapCacheOption.OnLoad;
            // colour, once: WIC applies a non-sRGB profile while decoding (ColorConvertedBitmap refuses the decoder's own
            // ColorContext: "not valid"); untagged and sRGB pictures skip the transform
            bi.CreateOptions = profile != null && !IsSrgb(profile) ? BitmapCreateOptions.None : BitmapCreateOptions.IgnoreColorProfile;
            // the decode size is of the stored (unrotated) image; Rotation turns it after scaling (checked 2026-12-19)
            if (Math.Max(w, h) > max) { if (w >= h) bi.DecodePixelWidth = max; else bi.DecodePixelHeight = max; }
            // shortcut: mirrored EXIF orientations (2, 4, 5, 7) show unmirrored, as thumbnails do; add a flip if one turns up
            bi.Rotation = orientation switch { 6 or 5 => Rotation.Rotate90, 3 or 4 => Rotation.Rotate180, 8 or 7 => Rotation.Rotate270, _ => Rotation.Rotate0 };
            bi.EndInit();
            bmp = bi;
        }
        // CMYK never reaches the screen as CMYK (WIC's CMYK to sRGB)
        if (bmp.Format == PixelFormats.Cmyk32) bmp = new CachedBitmap(new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        bmp.Freeze();
        bool turned = orientation is 5 or 6 or 7 or 8;
        return new(bmp, turned ? h : w, turned ? w : h, frames, null, viaFfmpeg);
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
