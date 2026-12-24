using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileHub.Core.Search;

namespace FileHub.Core.Shell;

/// <summary>Converts one picture to JPEG, PNG, WebP or GIF: every pixel, upright, in its own colours (its profile comes along, or sRGB where the format holds
/// none), with its camera data. Animated GIF and WebP stay animated into each other. JPEG and PNG need only Windows' codecs.</summary>
internal static class ConvertPicture
{
    /// <summary>Two at once at most of the really big ones: each is held in memory a few times over.</summary>
    private static readonly SemaphoreSlim Big = new(2);

    /// <summary>Writes <paramref name="part"/>; the answer is what's good to know about it (null: nothing). Throws with the reason when it can't.</summary>
    /// <param name="disk">how many files the drives take at once</param>
    public static string? Write(FileJob job, string path, string ext, string part, SemaphoreSlim disk)
    {
        var ct = job.Token;
        byte[] data;
        disk.Wait(ct);
        try { data = File.ReadAllBytes(path); } finally { disk.Release(); }
        if (data.Length == 0) throw new InvalidDataException("It's empty.");
        if (ConvertMetadata.EndsEarly(data)) throw new InvalidDataException("It's damaged: the file ends before the picture does.");
        void Put(byte[] made) { disk.Wait(ct); try { File.WriteAllBytes(part, made); } finally { disk.Release(); } }

        string from = FileTypes.ExtensionOf(path).ToLowerInvariant();
        var moves = from is "gif" or "webp" ? ConvertMetadata.Animation(data) : null;
        if (ext is "gif" or "webp" && moves is { Frames: > 1 }) { Animated(job, path, ext, part, moves); return null; }

        bool big = data.Length > 30 << 20;
        int pages = 1;
        BitmapFrame? frame = null;
        if (!PictureDecoder.ViaFfmpeg(from)) try { frame = Cropper.Frame(data, BitmapCreateOptions.DelayCreation); } catch (Exception e) when (e is not OutOfMemoryException) { }   // FFmpeg may still read it
        // without Windows' RAW codec, its TIFF one shows a RAW file's small preview as if it were the picture
        if (PictureDecoder.IsRaw(from) && frame?.Decoder is null or TiffBitmapDecoder) throw new NotSupportedException("Windows can't read this camera's RAW files (its Raw Image Extension is in the Microsoft Store).");
        if (frame != null)
        {
            big |= (long)frame.PixelWidth * frame.PixelHeight > 40_000_000;
            if (from is "tif" or "tiff") pages = frame.Decoder.Frames.Count;
        }
        if (big) Big.Wait(ct);
        try
        {
            job.Step();
            // Windows gives a GIF's first frame alone, which may cover only a piece of the picture
            bool piece = frame != null && moves is { W: > 0 } && (frame.PixelWidth, frame.PixelHeight) != (moves.W, moves.H);
            Still(job, path, data, from, ext, Put, part, piece);
        }
        finally { if (big) Big.Release(); }
        return pages > 1 ? $"only the first of its {pages} pages is in it" : null;
    }

    private static void Still(FileJob job, string path, byte[] data, string from, string ext, Action<byte[]> put, string part, bool piece)
    {
        BitmapSource pixels; BitmapMetadata? tags; bool lossless; byte[]? icc;
        try
        {
            if (piece) throw new NotSupportedException("only a piece of it was read");
            (pixels, var profile, tags, lossless) = Cropper.Pixels(path, data, from, null, srgb: ext == "gif");
            icc = profile == null ? null : Profile(profile);
            // a grey profile only fits grey pixels, which WebP hasn't; what can't be read as a profile is applied instead of carried
            if (profile != null && (icc == null || !Fits(icc, pixels.Format, ext))) { (pixels, _, tags, lossless) = Cropper.Pixels(path, data, from, null, srgb: true); icc = null; }
        }
        catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
        {
            // Windows' codec is missing or strict: FFmpeg, as the viewer does it
            if (PictureDecoder.IsRaw(from) || PictureDecoder.ByFfmpeg(path, job.Token).Image is not { } image) throw new InvalidDataException("It's damaged, or it can't be read: " + e.Message.Trim());
            (pixels, icc, tags, lossless) = (image, null, null, false);
        }
        int w = pixels.PixelWidth, h = pixels.PixelHeight, most = ext == "webp" ? 16383 : 65535;
        if (w > most || h > most) throw new InvalidDataException($"It's {w:N0}×{h:N0}, and {(ext == "webp" ? "WebP" : ext == "gif" ? "GIF" : "JPEG")} takes at most {most:N0} a side.");
        job.Step();

        var exif = ext == "gif" ? null : ConvertMetadata.Exif(data) ?? ConvertMetadata.Exif(tags);
        bool clear = pixels.Format.BitsPerPixel != 24 && Cropper.HasAlpha(pixels);
        if (ext == "jpg")
        {
            var enc = new JpegBitmapEncoder { QualityLevel = Cropper.JpegQuality };
            put(ConvertMetadata.IntoJpeg(Encode(enc, clear ? OnWhite(pixels) : pixels), exif, icc, w, h));
        }
        else
        {
            var png = Encode(new PngBitmapEncoder(), pixels);
            if (ext == "png") put(ConvertMetadata.IntoPng(png, exif, icc, w, h));
            else
            {
                // drawings and screenshots stay exact; photos (and WebP's own lossy kind) don't gain from it
                lossless |= from is "png" or "apng" or "gif" or "bmp" or "ico" or "tga" or "qoi" or "pcx" or "dds";
                var (code, _, says) = VideoCropper.Tool("ffmpeg.exe", ["-y", "-nostdin", "-v", "error", "-f", "png_pipe", "-i", "pipe:0", .. ext == "webp"
                    ? new[] { "-c:v", "libwebp", "-lossless", lossless ? "1" : "0", "-quality", lossless ? "75" : "92", "-f", "webp", part }
                    : new[] { "-filter_complex", Palette(clear), "-gifflags", "-offsetting", "-f", "gif", part }], job.Token, job: job, input: png);
                job.Token.ThrowIfCancellationRequested();
                if (code != 0) throw new IOException(ConvertMedia.Why(says, code));
                if (ext == "webp" && (icc ?? exif) != null) put(CropMetadata.WebP(icc, exif, File.ReadAllBytes(part), w, h));
            }
        }
        Cropper.Check(part, w, h);
    }

    private static string Palette(bool clear) => $"split[a][b];[a]palettegen=reserve_transparent={(clear ? 1 : 0)}[p];[b][p]paletteuse=alpha_threshold=128";

    private static void Animated(FileJob job, string path, string ext, string part, ConvertMetadata.Moves moves)
    {
        var (code, _, says) = VideoCropper.Tool("ffmpeg.exe", ["-y", "-nostdin", "-v", "error", "-i", path, "-fps_mode", "passthrough", .. ext == "webp"
            ? new[] { "-c:v", "libwebp_anim", "-lossless", "1", "-loop", $"{moves.Plays}", "-f", "webp", part }
            : new[] { "-filter_complex", Palette(true), "-loop", $"{(moves.Plays == 0 ? 0 : moves.Plays == 1 ? -1 : moves.Plays - 1)}", "-f", "gif", part }], job.Token, job: job);
        job.Token.ThrowIfCancellationRequested();
        if (code != 0) throw new IOException(ConvertMedia.Why(says, code));
        var made = ConvertMetadata.Animation(File.ReadAllBytes(part));   // (frames that are the same become one, so only the time counts)
        if (made == null || Math.Abs(made.Ms - moves.Ms) > Math.Max(100, moves.Ms / 50)) throw new InvalidDataException($"The new file didn't pass the check, so it wasn't kept: it lasts {(made?.Ms ?? 0) / 1000.0:0.0} s instead of {moves.Ms / 1000.0:0.0} s.");
        if ((made.W, made.H) != (moves.W, moves.H)) throw new InvalidDataException($"The new file didn't pass the check, so it wasn't kept: it came out {made.W}×{made.H}.");
        (code, _, says) = VideoCropper.Tool("ffmpeg.exe", ["-nostdin", "-v", "error", "-i", part, "-f", "null", "-"], job.Token, job: job);
        if (code != 0) throw new IOException(ConvertMedia.Why(says, code));
    }

    private static byte[] Encode(BitmapEncoder enc, BitmapSource b)
    {
        enc.Frames.Add(BitmapFrame.Create(b));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static byte[]? Profile(ColorContext c)
    {
        try { using var s = c.OpenProfileStream(); var m = new MemoryStream(); s.CopyTo(m); return m.Length > 128 ? m.ToArray() : null; }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    private static bool Fits(byte[] icc, PixelFormat f, string ext)
    {
        bool grey = f == PixelFormats.Gray2 || f == PixelFormats.Gray4 || f == PixelFormats.Gray8 || f == PixelFormats.Gray16 || f == PixelFormats.BlackWhite || f == PixelFormats.Gray32Float;
        return System.Text.Encoding.ASCII.GetString(icc, 16, 4) switch { "RGB " => !grey, "GRAY" => grey && ext != "webp", _ => false };
    }

    /// <summary>See-through parts on white, for a JPEG.</summary>
    internal static BitmapSource OnWhite(BitmapSource b)
    {
        var from = new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0);
        int w = b.PixelWidth, h = b.PixelHeight, stride = (w * 3 + 3) & ~3;
        var to = new byte[(long)stride * h];
        var row = new byte[w * 4];
        for (int y = 0; y < h; y++)
        {
            from.CopyPixels(new System.Windows.Int32Rect(0, y, w, 1), row, row.Length, 0);
            for (int x = 0, i = 0, o = y * stride; x < w; x++, i += 4, o += 3)
                for (int c = 0, a = row[i + 3]; c < 3; c++) to[o + c] = (byte)((row[i + c] * a + 255 * (255 - a) + 127) / 255);
        }
        var made = BitmapSource.Create(w, h, b.DpiX, b.DpiY, PixelFormats.Bgr24, null, to, stride);
        made.Freeze();
        return made;
    }
}
