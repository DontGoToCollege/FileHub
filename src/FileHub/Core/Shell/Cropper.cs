using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileHub.Core.Search;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>Crops a picture's own pixels (never the screen-sized decode) and writes it in the same format where FileHub
/// can, keeping its camera data and colour profile. Blocks: <see cref="Start"/> runs it on a thread of its own.</summary>
public static class Cropper
{
    /// <summary><paramref name="Box"/> is in the picture as shown: upright, then flipped and turned by the viewer.</summary>
    public sealed record Plan(string Path, CropBox Box, int Rot, bool FlipX, bool FlipY, bool AsCopy);

    internal const int JpegQuality = 95;

    /// <summary>Why a crop of this file can only be a copy, or null when it can be written back. Reads a TIFF's header.</summary>
    public static string? CopyOnly(string path)
    {
        string ext = FileTypes.ExtensionOf(path).ToLowerInvariant();
        if (ext is "jpg" or "jpeg" or "jpe" or "jfif" or "png" or "bmp") return null;
        if (ext == "webp") return Library.FFmpeg.Installed ? null : "Writing WebP needs FFmpeg (Hub → Dependencies), so the crop is saved as a PNG copy.";
        if (ext is "tif" or "tiff")
        {
            try
            {
                using var f = File.OpenRead(path);
                return BitmapDecoder.Create(f, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames.Count > 1
                    ? "This TIFF has several pages: replacing it would drop the others." : null;
            }
            catch { return null; }
        }
        return $"FileHub can't write .{ext} files, so the crop is saved as a JPEG or PNG copy.";
    }

    /// <summary>A camera RAW's largest stored JPEG, upright, as the viewer shows it; null when Windows has a codec for the RAW itself. Without
    /// one, Windows' TIFF codec takes a RAW's small preview for the picture (0.3.249).</summary>
    private static BitmapSource? StoredJpeg(string path, byte[] data)
    {
        try { if (Frame(data, BitmapCreateOptions.DelayCreation).Decoder is not (null or TiffBitmapDecoder)) return null; } catch (Exception e) when (e is not OutOfMemoryException) { }
        return Whole(path);
    }

    private static BitmapSource Whole(string path)
    {
        var d = PictureDecoder.Decode(path, int.MaxValue, default, whole: true);
        return d.Image ?? throw new InvalidDataException("It can't be decoded: " + d.Error);
    }

    /// <summary>A camera RAW file's picture (<see cref="StoredJpeg"/>, or Windows' codec's), upright and no bigger than <paramref name="side"/>, with its real size.</summary>
    public static (BitmapSource frame, int w, int h) Preview(string path, int side)
    {
        var data = File.ReadAllBytes(path);
        BitmapSource frame = StoredJpeg(path, data) ?? Frame(data, BitmapCreateOptions.PreservePixelFormat);
        ushort orientation = 1;
        try { if ((frame.Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation") is ushort o) orientation = o; } catch { }
        bool turned = PictureDecoder.Degrees(orientation) % 180 != 0;
        int w = turned ? frame.PixelHeight : frame.PixelWidth, h = turned ? frame.PixelWidth : frame.PixelHeight;
        BitmapSource b = Cut(frame, new(0, 0, w, h), 0, false, false, orientation);
        double s = Math.Min(1, (double)side / Math.Max(w, h));
        if (s < 1) b = new CachedBitmap(new TransformedBitmap(b, new ScaleTransform(s, s)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        b.Freeze();
        return (b, w, h);
    }

    private static int _running;

    /// <summary>FileHub is closing: a save already running gets a moment to finish.</summary>
    public static void WaitForSaves() { for (int i = 0; i < 40 && Volatile.Read(ref _running) > 0; i++) Thread.Sleep(50); }

    /// <summary>The save on its own STA thread below normal priority (the Recycle Bin needs one).</summary>
    public static Task<CropResult> Start(Plan plan, Func<string, bool> withoutBin)
    {
        var done = new TaskCompletionSource<CropResult>();
        Interlocked.Increment(ref _running);
        var t = new Thread(() =>
        {
            CropResult r;
            try { r = Save(plan, withoutBin); }
            catch (Exception e) { Log.Warn($"Crop of {plan.Path} failed: {e}"); r = new(null, CropFiles.Why(e)); }
            Interlocked.Decrement(ref _running);
            done.SetResult(r);
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Crop" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return done.Task;
    }

    private static CropResult Save(Plan plan, Func<string, bool> withoutBin)
    {
        var clock = Stopwatch.StartNew();
        string path = plan.Path;
        bool copy = plan.AsCopy || CopyOnly(path) != null;
        if (!copy && CropFiles.Blocked(path) is { } why) return new(null, why);
        var stamp = Stamp(path);
        string srcExt = FileTypes.ExtensionOf(path).ToLowerInvariant();
        var data = File.ReadAllBytes(path);
        var (pixels, profile, meta, lossless) = Pixels(path, data, srcExt, plan);
        int w = pixels.PixelWidth, h = pixels.PixelHeight;
        string ext = CopyOnly(path) == null ? Path.GetExtension(path) : srcExt is "heic" or "heif" or "avif" or "jxr" or "wdp" || PictureDecoder.IsRaw(srcExt) || !HasAlpha(pixels) && srcExt is not ("gif" or "ico") ? ".jpg" : ".png";
        string temp = CropFiles.Temp(path, ext);
        try
        {
            Write(temp, ext.TrimStart('.').ToLowerInvariant(), data, pixels, profile, meta, lossless);
            data = null!;
            Check(temp, w, h);
            // the turn is in the pixels now: one Windows still reads (XMP in a form PatchXmp doesn't know) would turn them again
            if (PictureTurn.Orientation(Frame(File.ReadAllBytes(temp), BitmapCreateOptions.DelayCreation)) != 1)
                return new(null, "This picture's saved turn can't be cleared, so nothing was saved.");
            if (!copy && Stamp(path) != stamp) return new(null, "The file changed meanwhile, so nothing was replaced.");
            var result = copy ? CropFiles.AsCopy(path, temp) : CropFiles.Replace(path, temp, withoutBin);
            if (result.Saved != null) Log.Info($"Crop: {Path.GetFileName(path)} {plan.Box} → {Path.GetFileName(result.Saved)} {w}x{h}, {clock.ElapsedMilliseconds} ms");
            return result;
        }
        finally { if (File.Exists(temp)) CropFiles.Drop(temp); }
    }

    private static (long, DateTime) Stamp(string path) { var i = new FileInfo(path); return (i.Length, i.LastWriteTimeUtc); }

    /// <summary>The cropped pixels, upright and as the viewer had them turned, with what goes back into the file.</summary>
    /// <param name="plan">null: the whole picture, upright</param>
    /// <param name="srgb">converted to sRGB, for a format that can't hold the profile</param>
    internal static (BitmapSource pixels, ColorContext? profile, BitmapMetadata? meta, bool lossless) Pixels(string path, byte[] data, string ext, Plan? plan, bool srgb = false)
    {
        BitmapSource Kept(BitmapSource b, ushort turned) => plan != null ? Cut(b, plan.Box, plan.Rot, plan.FlipX, plan.FlipY, turned)
            : Cut(b, PictureDecoder.Degrees(turned) % 180 != 0 ? new(0, 0, b.PixelHeight, b.PixelWidth) : new(0, 0, b.PixelWidth, b.PixelHeight), 0, false, false, turned);
        if ((PictureDecoder.ViaFfmpeg(ext) || ext == "ico" ? Whole(path)   // (an icon: its biggest picture, as the viewer shows it)
            : plan != null && PictureDecoder.IsRaw(ext) ? StoredJpeg(path, data) : null) is { } whole)
        {
            var cut = Kept(whole, 1);
            BitmapMetadata? tags = null;
            try { tags = Frame(data, BitmapCreateOptions.DelayCreation).Metadata as BitmapMetadata; } catch { }   // Windows' HEIF codec, where it's installed
            return (cut, null, tags, false);
        }
        var frame = Frame(data, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile);
        ushort orientation = 1;
        BitmapMetadata? meta = null;
        try { meta = frame.Metadata as BitmapMetadata; if (meta?.GetQuery("System.Photo.Orientation") is ushort o) orientation = o; } catch { }
        ColorContext? profile = null;
        try { if (frame.ColorContexts is { Count: > 0 } cc) profile = cc[0]; } catch { }
        BitmapSource source = frame;
        if (srgb && profile != null || frame.Format == PixelFormats.Cmyk32)
        {
            // CMYK can't go back as CMYK here: converted through its profile, which then no longer applies
            var through = new BitmapImage();   // (a frame never applies its profile, this does)
            through.BeginInit(); through.StreamSource = new MemoryStream(data, false); through.CacheOption = BitmapCacheOption.OnLoad; through.EndInit();
            source = new FormatConvertedBitmap(through, frame.Format == PixelFormats.Cmyk32 ? PixelFormats.Bgr24 : PixelFormats.Bgra32, null, 0);
            profile = null;
        }
        bool lossless = CropMetadata.RiffChunks(data).Any(c => c.type == "VP8L");
        return (Kept(source, orientation), profile, meta, lossless);
    }

    internal static BitmapFrame Frame(byte[] data, BitmapCreateOptions options)
        => BitmapDecoder.Create(new MemoryStream(data, false), options, BitmapCacheOption.None).Frames[0];

    /// <summary>The box (as shown) cut out of the stored pixels first, so a turn only moves the part that's kept.</summary>
    public static BitmapSource Cut(BitmapSource stored, CropBox box, int rot, bool flipX, bool flipY, ushort orientation)
    {
        int w = stored.PixelWidth, h = stored.PixelHeight, deg = PictureDecoder.Degrees(orientation);
        bool mirrored = PictureDecoder.Mirrored(orientation), turned = deg % 180 != 0;
        var upright = CropMath.ToSource(box, turned ? h : w, turned ? w : h, rot, flipX, flipY);
        // the camera's "turn, then mirror" as "flip the stored pixels, then turn"
        var s = CropMath.ToSource(upright, w, h, deg, mirrored && !turned, mirrored && turned);
        s = new(Math.Clamp(s.X, 0, w - 1), Math.Clamp(s.Y, 0, h - 1), Math.Clamp(s.W, 1, w), Math.Clamp(s.H, 1, h));
        BitmapSource b = Keep(new CroppedBitmap(stored, new System.Windows.Int32Rect(s.X, s.Y, Math.Min(s.W, w - s.X), Math.Min(s.H, h - s.Y))));
        void Turn(Transform t) => b = Keep(new TransformedBitmap(b, t));
        if (deg != 0) Turn(new RotateTransform(deg));
        if (mirrored) Turn(new ScaleTransform(-1, 1));
        if (flipX || flipY) Turn(new ScaleTransform(flipX ? -1 : 1, flipY ? -1 : 1));
        if (rot % 360 != 0) Turn(new RotateTransform((rot % 360 + 360) % 360));
        b.Freeze();
        return b;
        static BitmapSource Keep(BitmapSource x) => new CachedBitmap(x, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
    }

    internal static bool HasAlpha(BitmapSource b)
    {
        if (b.Format.Masks.Count < 4 && b.Palette == null) return false;
        var c = new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0);
        var row = new byte[c.PixelWidth * 4];
        for (int y = 0; y < c.PixelHeight; y++)
        {
            c.CopyPixels(new System.Windows.Int32Rect(0, y, c.PixelWidth, 1), row, row.Length, 0);
            for (int i = 3; i < row.Length; i += 4) if (row[i] != 255) return true;
        }
        return false;
    }

    private static void Write(string temp, string ext, byte[] source, BitmapSource pixels, ColorContext? profile, BitmapMetadata? meta, bool lossless)
    {
        int w = pixels.PixelWidth, h = pixels.PixelHeight;
        byte[] Encode(BitmapEncoder enc, BitmapFrame frame)
        {
            enc.Frames.Add(frame);
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }
        var profiles = profile == null ? null : new System.Collections.ObjectModel.ReadOnlyCollection<ColorContext>(new[] { profile });
        switch (ext)
        {
            case "jpg" or "jpeg" or "jpe" or "jfif":
            {
                bool fromJpeg = source.Length > 2 && source[0] == 0xFF && source[1] == 0xD8;
                var made = Encode(new JpegBitmapEncoder { QualityLevel = JpegQuality }, BitmapFrame.Create(pixels, null, fromJpeg ? null : Basics(meta, "jpg"), null));
                File.WriteAllBytes(temp, fromJpeg ? CropMetadata.Jpeg(source, made, w, h, keepProfile: profile != null) : made);
                break;
            }
            case "png":
                File.WriteAllBytes(temp, CropMetadata.Png(source, Encode(new PngBitmapEncoder(), BitmapFrame.Create(pixels)), w, h));
                break;
            case "bmp":
                File.WriteAllBytes(temp, Encode(new BmpBitmapEncoder(), BitmapFrame.Create(pixels)));
                break;
            case "tif" or "tiff":
            {
                byte[] made;
                try
                {
                    var m = meta?.Clone();
                    try { m?.SetQuery("/ifd/{ushort=274}", (ushort)1); } catch { }
                    try { if (m?.ContainsQuery("/ifd/xmp/tiff:Orientation") == true) m.SetQuery("/ifd/xmp/tiff:Orientation", "1"); } catch { }
                    made = Encode(new TiffBitmapEncoder { Compression = TiffCompressOption.Lzw }, BitmapFrame.Create(pixels, null, m, profiles));
                }
                catch (Exception e)   // some cameras' tags can't be written back as they are: the date and camera still go
                {
                    Log.Info("Crop: TIFF tags not copied whole: " + e.Message);
                    made = Encode(new TiffBitmapEncoder { Compression = TiffCompressOption.Lzw }, BitmapFrame.Create(pixels, null, Basics(meta, "tiff"), profiles));
                }
                File.WriteAllBytes(temp, made);
                break;
            }
            case "webp":
                WebP(temp, pixels, lossless);
                File.WriteAllBytes(temp, CropMetadata.WebP(source, File.ReadAllBytes(temp), w, h));
                break;
            default: throw new NotSupportedException("FileHub can't write ." + ext);
        }
    }

    /// <summary>Date taken and camera, for a file that can't take the source's blocks as they are.</summary>
    private static BitmapMetadata? Basics(BitmapMetadata? from, string format)
    {
        if (from == null) return null;
        try
        {
            var m = new BitmapMetadata(format);
            if (from.DateTaken is { } date) m.DateTaken = date;
            if (from.CameraManufacturer is { } maker) m.CameraManufacturer = maker;
            if (from.CameraModel is { } model) m.CameraModel = model;
            return m;
        }
        catch { return null; }
    }

    internal static void WebP(string to, BitmapSource pixels, bool lossless)
    {
        string png = CropFiles.Temp(to, ".png");
        try
        {
            using (var f = File.Create(png)) { var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(pixels)); enc.Save(f); }
            var psi = new ProcessStartInfo(Library.FFmpeg.MainPath!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            foreach (var a in new[] { "-y", "-v", "error", "-nostdin", "-i", png, "-c:v", "libwebp", "-lossless", lossless ? "1" : "0", "-quality", lossless ? "75" : "92", "-f", "webp", to })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            MpvPlayer.KeepInJob(p.Handle);
            string err = p.StandardError.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0) throw new IOException("FFmpeg couldn't write the WebP: " + err.Trim());
        }
        finally { CropFiles.Drop(png); }
    }

    /// <summary>The new file opens at the expected size, or nothing is swapped.</summary>
    internal static void Check(string temp, int w, int h)
    {
        using var f = File.OpenRead(temp);
        var frame = BitmapDecoder.Create(f, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        if (frame.PixelWidth != w || frame.PixelHeight != h) throw new InvalidDataException($"The new file came out {frame.PixelWidth}×{frame.PixelHeight} instead of {w}×{h}.");
        f.Position = 0;
        var small = new BitmapImage();
        small.BeginInit(); small.StreamSource = f; small.CacheOption = BitmapCacheOption.OnLoad; small.DecodePixelWidth = Math.Min(64, w); small.EndInit();
    }
}
