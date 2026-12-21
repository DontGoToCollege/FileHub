using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileHub.Core.Database;
using FileHub.Core.Search;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>Thumbnail encoding (thumbs.db JPEG/PNG/WebP) and the WIC and FFmpeg decoders.</summary>
public sealed partial class ShellImaging
{
    /// <summary>For thumbs.db: JPEG at the chosen quality (photos: 14 KB against 88 KB as PNG), or PNG when the image has see-through pixels.
    /// <paramref name="lossless"/>: always PNG, colour type RGB when opaque and RGBA when see-through (for <see cref="ToWebp"/>).</summary>
    public static byte[] Encode(BitmapSource b, bool lossless = false)
    {
        var bgra = b.Format == PixelFormats.Bgra32 || b.Format == PixelFormats.Pbgra32 ? b : new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0);
        int stride = bgra.PixelWidth * 4;
        var px = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(px, stride, 0);
        bool clear = false;
        for (int i = 3; i < px.Length; i += 4) if (px[i] != 255) { clear = true; break; }
        int q = Settings.AppSettings.Current.Index.ThumbQuality;
        // shortcut: Windows' JPEG encoder makes quality 75 about a third bigger than 74 or 76 (measured 2026-12-13), so 75 is
        // written as 74; recheck if the encoder changes
        if (q == 75) q = 74;
        BitmapEncoder enc = clear || lossless ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = q };
        enc.Frames.Add(BitmapFrame.Create(clear ? b : new FormatConvertedBitmap(b, PixelFormats.Bgr24, null, 0)));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// Thumbnails made with <c>Encode(b, lossless: true)</c> turned into WebP by one FFmpeg process per 100 (one each cost
    /// ~60 ms to start; batched ~5 ms each, 2026-12-13): opaque ones lossy at <paramref name="quality"/>, see-through ones
    /// lossless. Windows can't write WebP but reads it. Rows FFmpeg couldn't convert are left out.
    /// </summary>
    public static List<(string path, long modified, byte[] img)> ToWebp(List<(string path, long modified, byte[] img)> rows, int quality)
    {
        var done = new List<(string, long, byte[])>();
        if (Library.FFmpeg.MainPath is not { } ffmpeg) return done;
        string dir = Path.Combine(Path.GetTempPath(), $"FileHub-webp-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            for (int from = 0; from < rows.Count; from += 100)
            {
                int n = Math.Min(100, rows.Count - from);
                // names relative to the working folder keep 100 of them far below the 32K command line
                var args = new List<string> { "-y", "-loglevel", "error", "-nostdin" };
                for (int k = 0; k < n; k++) { File.WriteAllBytes(Path.Combine(dir, $"{k}.png"), rows[from + k].img); args.Add("-i"); args.Add($"{k}.png"); }
                for (int k = 0; k < n; k++)
                {
                    bool clear = rows[from + k].img.Length > 25 && rows[from + k].img[25] == 6;   // PNG colour type 6 = RGBA
                    args.AddRange(new[] { "-map", $"{k}", "-c:v", "libwebp", "-lossless", clear ? "1" : "0", "-quality", clear ? "75" : $"{quality}", $"{k}.webp" });
                }
                var (_, err) = Run(ffmpeg, args, 120_000, dir);
                for (int k = 0; k < n; k++)
                {
                    var f = Path.Combine(dir, $"{k}.webp");
                    if (File.Exists(f)) { done.Add((rows[from + k].path, rows[from + k].modified, File.ReadAllBytes(f))); File.Delete(f); }
                }
                if (done.Count == 0 && err.Length > 0) Log.Warn("WebP conversion failed: " + err);
            }
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
        return done;
    }

    /// <summary>True when Windows can show a WebP thumbnail (its WebP codec; part of Windows 11, an add-on before).</summary>
    public static bool CanShow(byte[] webp) => FromStream(new MemoryStream(webp), 16, upright: false) != null;

    /// <summary>
    /// Common picture formats decoded straight with WIC. The shell's thumbnailer does one image at a time (~23 ms each
    /// however many threads ask); WIC runs on every loader thread at once and scales JPEGs while decoding: a folder of
    /// 210 new photos 4.9 s → 0.7 s. Null on any failure, so the shell still handles the odd file.
    /// </summary>
    private static BitmapSource? FromWic(string path, int size)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return FromStream(fs, size, upright: true);
        }
        catch { return null; }
    }

    /// <summary>One video's length from the metadata index (set by the app), for thumbnails made as a folder is shown.</summary>
    public static Func<string, double?>? LengthOf;

    /// <summary>Seconds from a stored length ("24:24", "1:02:03"); null if it doesn't read.</summary>
    public static double? ParseLength(string text) =>
        TimeSpan.TryParseExact(text, new[] { @"h\:mm\:ss", @"m\:ss", @"mm\:ss" }, System.Globalization.CultureInfo.InvariantCulture, out var ts) ? ts.TotalSeconds : null;

    public static BitmapSource? FromFfmpeg(string path, int size)
    {
        if (Library.FFmpeg.MainPath is not { } ffmpeg) return null;
        double length = 0;
        try
        {
            string seek = "";
            if ((KnownLengths.TryRemove(path, out double known) ? known : FileTypes.IsIn("video", FileTypes.ExtensionOf(path)) ? LengthOf?.Invoke(path) ?? 0 : 0) is > 1 and var len)
                { length = len; seek = At(0.1); }
            else if (FileTypes.IsIn("video", FileTypes.ExtensionOf(path)))
            {
                string probe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe");
                var (dur, _) = Run(probe, new[] { "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", path }, 10_000);
                if (dur != null && double.TryParse(System.Text.Encoding.ASCII.GetString(dur).Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double secs) && secs > 1)
                    { length = secs; seek = At(0.1); }
            }
            string At(double share) => (length * share).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            var b = Frame(seek);
            // a fade, a white flash or a black frame tells nothing: look a third and then half way in instead
            if (b != null && length > 0 && IsFlat(b)) b = Frame(At(0.33)) is { } b2 && !IsFlat(b2) ? b2 : Frame(At(0.5)) ?? b;
            return b;
        }
        catch (Exception ex) { Log.Warn("FFmpeg thumbnail failed for " + path + ": " + ex.Message); return null; }

        // the keyframe at or before the spot, decoded alone: 2.2x faster than decoding on to the exact frame (D:, 8 lanes,
        // 26 → 58 a second, 2026-12-11). Only for videos of a minute or more: a fifth of short clips (phone videos) give
        // nothing that way, and the second read made F:'s hard drive slower (22.7 → 13.1 a second, 0.3.113)
        BitmapSource? Frame(string seek) => seek.Length > 0 && length >= 60 ? Grab(seek, keyframe: true) ?? Grab(seek, keyframe: false) : Grab(seek, keyframe: false);

        BitmapSource? Grab(string seek, bool keyframe)
        {
            var args = new List<string> { "-nostdin", "-hide_banner", "-v", "error", "-threads", "2" };
            if (keyframe) args.AddRange(new[] { "-skip_frame", "nokey", "-noaccurate_seek" });
            if (seek.Length > 0) { args.Add("-ss"); args.Add(seek); }
            // V (not v): the first real video stream, never an attached cover picture
            args.AddRange(new[] { "-i", path, "-map", "0:V:0", "-frames:v", "1",
                "-vf", $"scale={size}:{size}:force_original_aspect_ratio=decrease", "-f", "image2pipe", "-c:v", "bmp", "-" });
            var (bmp, _) = Run(ffmpeg, args, 15_000);
            if (bmp == null || bmp.Length < 54) return null;   // not logged: a damaged file isn't news, and there can be thousands
            return FromStream(new MemoryStream(bmp), size, upright: false);
        }
    }

    /// <summary>True when nearly every pixel is the same shade (a blank frame): samples a 16x16 grid of the image.</summary>
    private static bool IsFlat(BitmapSource b)
    {
        var bgr = new FormatConvertedBitmap(b, PixelFormats.Gray8, null, 0);
        int w = bgr.PixelWidth, h = bgr.PixelHeight;
        if (w < 16 || h < 16) return false;
        var px = new byte[w * h];
        bgr.CopyPixels(px, w, 0);
        double sum = 0, sq = 0; int n = 0;
        for (int y = 0; y < 16; y++) for (int x = 0; x < 16; x++) { double v = px[(y * h / 16) * w + x * w / 16]; sum += v; sq += v * v; n++; }
        double mean = sum / n;
        return sq / n - mean * mean < 64;   // standard deviation under 8 grey levels
    }

    /// <summary>Runs a console program hidden, below normal priority; its output, or null if it failed or ran past the limit.</summary>
    private static (byte[]? output, string error) Run(string exe, IEnumerable<string> args, int limitMs, string? workDir = null)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = workDir ?? "" };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        try { p.PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal; Native.AllowEfficiencyMode(p.Handle, false); } catch { }
        var ms = new MemoryStream();
        var copy = p.StandardOutput.BaseStream.CopyToAsync(ms);
        var err = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(limitMs)) { try { p.Kill(true); } catch { } return (null, $"gave up after {limitMs / 1000} s"); }
        copy.Wait(2000); err.Wait(2000);
        string e = err.IsCompletedSuccessfully ? err.Result.Trim() : "";
        return (p.ExitCode == 0 && ms.Length > 0 ? ms.ToArray() : null, e.Length > 300 ? e[..300] : e);
    }

    /// <summary>An image decoded to fit a <paramref name="size"/> square (JPEGs scale while decoding), optionally turned upright from its camera tag.</summary>
    private static BitmapSource? FromStream(Stream s, int size, bool upright)
    {
        try
        {
            var frame = BitmapDecoder.Create(s, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            int w = frame.PixelWidth, h = frame.PixelHeight;
            ushort orientation = 1;
            if (upright) try { if (frame.Metadata is BitmapMetadata m && m.GetQuery("System.Photo.Orientation") is ushort o) orientation = o; } catch { }
            s.Position = 0;
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.StreamSource = s;
            bi.CacheOption = BitmapCacheOption.OnLoad;
            if (w >= h) bi.DecodePixelWidth = Math.Min(size, w); else bi.DecodePixelHeight = Math.Min(size, h);
            bi.Rotation = (Rotation)(PictureDecoder.Degrees(orientation) / 90);
            bi.EndInit();
            var pic = PictureDecoder.Mirror(bi, orientation);
            pic.Freeze();
            return pic;
        }
        catch { return null; }
    }
}
