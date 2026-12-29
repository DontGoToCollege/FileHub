using System.Buffers.Binary;
using System.IO;
using FileHub.Platform;
using System.Windows.Media.Imaging;
using FileHub.Core.Search;

namespace FileHub.Core.Shell;

/// <summary>Writes the viewer's turn into a picture without loss: JPEG and TIFF get a new EXIF orientation (their picture data isn't
/// touched), PNG, BMP and lossless WebP are written again from the same pixels, turned. Everything else is left alone. Blocks.</summary>
public static class PictureTurn
{
    public static (long Length, DateTime Modified) Stamp(string path) { var i = new FileInfo(path); return (i.Length, i.LastWriteTimeUtc); }

    /// <summary>Turns the file by quarter turns, clockwise. Null and the file's new stamp, or why nothing was written.</summary>
    /// <param name="seen">false for a stamp that isn't the file the turn was meant for</param>
    public static (string? Why, (long, DateTime) Left) Save(string path, int quarters, Func<(long, DateTime), bool> seen)
    {
        string? temp = null;
        try
        {
            quarters = ((quarters % 4) + 4) % 4;
            string ext = FileTypes.ExtensionOf(path).ToLowerInvariant();
            if (ext is not ("jpg" or "jpeg" or "jpe" or "jfif" or "png" or "bmp" or "tif" or "tiff" or "webp"))
                return ($".{ext} files can't be turned without loss.", default);
            if (CropFiles.Blocked(path) is { } blocked) return (blocked, default);
            var stamp = Stamp(path);
            if (!seen(stamp)) return ("The file changed meanwhile.", default);
            var data = File.ReadAllBytes(path);
            temp = CropFiles.Temp(path, Path.GetExtension(path));
            var verify = Make(temp, data, quarters);
            using (var f = new FileStream(temp, FileMode.Open, FileAccess.ReadWrite)) f.Flush(flushToDisk: true);
            verify();
            if (Stamp(path) != stamp) return ("The file changed meanwhile.", default);
            if (Swap(temp, path) is { } kept) { temp = null; return (kept, default); }
            return (null, Stamp(path));
        }
        catch (NotSupportedException e) { return (e.Message, default); }
        catch (Exception e)
        {
            Log.Warn($"Rotate of {path} failed: {e}");
            return (CropFiles.Why(e), default);
        }
        finally { if (temp != null) CropFiles.Drop(temp); }
    }

    /// <summary>The temp file takes the picture's place in one step, keeping the created date and attributes. Null, or what to tell
    /// when the picture only exists under the temp file's name now (which must then stay).</summary>
    /// <param name="replace">the self-test's failing stand-in for File.Replace</param>
    public static string? Swap(string temp, string path, Action<string, string>? replace = null)
    {
        var created = File.GetCreationTimeUtc(path);
        try
        {
            if (replace != null) replace(temp, path);
            else File.Replace(temp, path, null, ignoreMetadataErrors: true);
        }
        // a drive that can't do that: the same swap as a plain rename. Without a backup name, a failed Replace (error 1176) can leave
        // the picture gone and only the temp file, so a missing picture is no reason to give up (one deleted meanwhile is "not found")
        catch (Exception e) when (e is IOException or PlatformNotSupportedException && e is not FileNotFoundException && File.Exists(temp))
        {
            try { File.Move(temp, path, overwrite: true); }
            catch when (!File.Exists(path))
            {
                CropFiles.Keep(temp);
                return $"The picture is now called \"{Path.GetFileName(temp)}\".";
            }
            try { File.SetCreationTimeUtc(path, created); } catch { }
        }
        return null;
    }

    private static NotSupportedException No(string why) => new(why);

    /// <summary>Writes the turned picture to <paramref name="temp"/>; the answer reads it back and throws unless it is right.</summary>
    private static Action Make(string temp, byte[] data, int quarters)
    {
        var decoder = BitmapDecoder.Create(new MemoryStream(data, false), BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        var frame = decoder.Frames[0];
        ushort orientation = Orientation(frame);
        int w = frame.PixelWidth, h = frame.PixelHeight;
        bool jpeg = data is [0xFF, 0xD8, ..], tiff = data is [(byte)'I', (byte)'I', ..] or [(byte)'M', (byte)'M', ..];
        if (jpeg || tiff)
        {
            if (tiff && decoder.Frames.Count > 1) throw No("This TIFF has several pages.");
            ushort to = Turned(orientation, quarters);
            var made = jpeg ? Jpeg(data, to) : WithOrientation(data, to) ?? throw No("This TIFF can't take a turn without being rewritten.");
            File.WriteAllBytes(temp, made);
            return () =>
            {
                var back = File.ReadAllBytes(temp);
                var now = Cropper.Frame(back, BitmapCreateOptions.DelayCreation);
                if (!back.AsSpan().SequenceEqual(made) || Orientation(now) != to) throw new InvalidDataException("The new file didn't take the turn.");
                Cropper.Check(temp, w, h);
            };
        }
        bool png = data is [0x89, (byte)'P', ..], bmp = data is [(byte)'B', (byte)'M', ..], webp = CropMetadata.Starts(data, 0, "RIFF");
        if (png && CropMetadata.PngChunks(data).Any(c => c.type == "acTL")) throw No("Animated pictures can't be turned in the file.");
        if (webp)
        {
            var types = CropMetadata.RiffChunks(data).Select(c => c.type).ToList();
            if (!types.Contains("VP8L") || types.Any(t => t is not ("VP8X" or "VP8L" or "ICCP" or "EXIF"))) throw No("This WebP can't be turned without loss.");
            if (orientation != 1) throw No("This WebP can't be turned without loss.");
            if (Library.FFmpeg.MainPath == null) throw No("Writing WebP needs FFmpeg (Hub → Dependencies).");
        }
        else if (!png && !bmp) throw No("This picture can't be turned without loss.");
        if (bmp && frame.ColorContexts is { Count: > 0 }) throw No("This BMP's colour profile would be lost.");
        if (decoder.Frames.Count > 1) throw No("Animated pictures can't be turned in the file.");
        if (Mirrored(orientation)) throw No("This picture is stored mirrored.");
        int total = (PictureDecoder.Degrees(orientation) / 90 + quarters) % 4;
        var (pixels, stride) = Pixels(frame);
        var turned = Rotate(pixels, w, h, frame.Format.BitsPerPixel, total);
        int tw = total % 2 == 0 ? w : h, th = total % 2 == 0 ? h : w;
        var source = BitmapSource.Create(tw, th, total % 2 == 0 ? frame.DpiX : frame.DpiY, total % 2 == 0 ? frame.DpiY : frame.DpiX,
            frame.Format, frame.Palette, turned, (tw * frame.Format.BitsPerPixel + 7) / 8);
        BitmapEncoder encoder = bmp ? new BmpBitmapEncoder() : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        var ms = new MemoryStream();
        encoder.Save(ms);
        if (png) File.WriteAllBytes(temp, Png(data, ms.ToArray(), total % 2 != 0, orientation != 1));
        else if (bmp)
        {
            var made = ms.ToArray();
            if (made.Length < 30 || data.Length < 30 || data[14] >= 40 && BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(28)) != BinaryPrimitives.ReadUInt16LittleEndian(made.AsSpan(28)))
                throw No("This BMP can't be written back as it is.");
            File.WriteAllBytes(temp, made);
        }
        else
        {
            Cropper.WebP(temp, source, lossless: true);
            File.WriteAllBytes(temp, CropMetadata.WebP(data, File.ReadAllBytes(temp), tw, th));
        }
        // the proof: read back from the disk, the new file holds exactly the old pixels, turned
        return () =>
        {
            var now = Cropper.Frame(File.ReadAllBytes(temp), BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile);
            // (an orientation left anywhere, say in a PNG's XMP, would turn it a second time)
            if (Orientation(now) != 1 || now.PixelWidth != tw || now.PixelHeight != th || now.Format != frame.Format || !SameColours(now.Palette, frame.Palette) || !Pixels(now).Pixels.AsSpan().SequenceEqual(turned))
                throw No("This picture can't be written back without changing it.");
        };
    }

    private static bool SameColours(BitmapPalette? a, BitmapPalette? b) => a == null ? b == null : b != null && a.Colors.SequenceEqual(b.Colors);

    private static (byte[] Pixels, int Stride) Pixels(BitmapSource b)
    {
        int stride = (b.PixelWidth * b.Format.BitsPerPixel + 7) / 8;
        var pixels = new byte[checked(stride * b.PixelHeight)];
        b.CopyPixels(pixels, stride, 0);
        // the unused bits at the end of a 1, 2 or 4 bit row are nothing
        int used = b.PixelWidth * b.Format.BitsPerPixel % 8;
        if (used != 0) for (int y = 0; y < b.PixelHeight; y++) pixels[y * stride + stride - 1] &= (byte)(0xFF << (8 - used));
        return (pixels, stride);
    }

    /// <summary>Raw pixel rows turned clockwise, whatever their format (1 to 128 bits a pixel).</summary>
    public static byte[] Rotate(byte[] pixels, int w, int h, int bpp, int quarters)
    {
        int nw = quarters % 2 == 0 ? w : h, nh = quarters % 2 == 0 ? h : w;
        int from = (w * bpp + 7) / 8, to = (nw * bpp + 7) / 8, n = bpp / 8, mask = (1 << Math.Min(bpp, 8)) - 1;
        var o = new byte[checked(to * nh)];
        for (int y = 0; y < nh; y++)
            for (int x = 0; x < nw; x++)
            {
                var (sx, sy) = quarters switch { 1 => (y, h - 1 - x), 2 => (w - 1 - x, h - 1 - y), 3 => (w - 1 - y, x), _ => (x, y) };
                if (bpp >= 8) for (int k = 0; k < n; k++) o[y * to + x * n + k] = pixels[sy * from + sx * n + k];
                else o[y * to + x * bpp / 8] |= (byte)(((pixels[sy * from + sx * bpp / 8] >> (8 - bpp - sx * bpp % 8)) & mask) << (8 - bpp - x * bpp % 8));
            }
        return o;
    }

    /// <summary>The source PNG, every chunk as it was, with the new picture's size, palette and data in place of the old.</summary>
    private static byte[] Png(byte[] source, byte[] made, bool sideways, bool upright)
    {
        var from = CropMetadata.PngChunks(source).ToList();
        var now = CropMetadata.PngChunks(made).ToList();
        byte[] Of(string type) => now.FirstOrDefault(c => c.type == type).chunk;
        var head = from.First(c => c.type == "IHDR").chunk;
        var newHead = Of("IHDR");
        if (head[16] != newHead[16] || head[17] != newHead[17]) throw No("This PNG can't be written back as it is.");   // bit depth, colour type
        var o = new MemoryStream();
        o.Write(source, 0, 8);
        bool written = false, palette = false;
        void Colours() { if (Of("PLTE") is { } p) o.Write(p); if (Of("tRNS") is { } t) o.Write(t); palette = true; }
        foreach (var (type, chunk) in from)
            switch (type)
            {
                case "IHDR": o.Write(newHead); break;
                case "PLTE": Colours(); break;
                case "tRNS": break;
                case "iDOT": break;   // Apple's offsets into the old picture data
                case "IDAT":
                    if (written) break;
                    if (!palette) Colours();
                    foreach (var c in now) if (c.type == "IDAT") o.Write(c.chunk);
                    written = true;
                    break;
                case "pHYs" when sideways && chunk.Length == 21:
                    var phys = chunk.ToArray();
                    chunk.AsSpan(12, 4).CopyTo(phys.AsSpan(8));
                    chunk.AsSpan(8, 4).CopyTo(phys.AsSpan(12));
                    o.Write(Sealed(phys));
                    break;
                case "eXIf" when upright:   // the turn it asked for is in the pixels now
                    var exif = chunk.ToArray();
                    CropMetadata.PatchExif(exif.AsSpan(8, exif.Length - 12), BinaryPrimitives.ReadInt32BigEndian(newHead.AsSpan(8)), BinaryPrimitives.ReadInt32BigEndian(newHead.AsSpan(12)));
                    o.Write(Sealed(exif));
                    break;
                default: o.Write(chunk); break;
            }
        int end = 8 + from.Sum(c => c.chunk.Length);   // whatever some program put after the last chunk
        o.Write(source, end, source.Length - end);
        return o.ToArray();
    }

    private static byte[] Sealed(byte[] chunk)
    {
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(chunk.Length - 4), CropMetadata.Crc(chunk.AsSpan(4, chunk.Length - 8)));
        return chunk;
    }

    // ------------------------------------------------------------------ the orientation tag

    private static ushort Orientation(BitmapFrame frame)
    {
        try { if (frame.Metadata is BitmapMetadata m && m.GetQuery("System.Photo.Orientation") is ushort o && o is >= 1 and <= 8) return o; } catch { }
        return 1;
    }

    private static bool Mirrored(ushort orientation) => PictureDecoder.Mirrored(orientation);

    /// <summary>The EXIF orientation that shows the picture as <paramref name="orientation"/> did, then turned clockwise.</summary>
    public static ushort Turned(ushort orientation, int quarters)
    {
        bool mirrored = Mirrored(orientation);   // turned then mirrored: a later turn goes the other way round underneath
        int deg = ((PictureDecoder.Degrees(orientation) + (mirrored ? -90 : 90) * quarters) % 360 + 360) % 360;
        return (ushort)(mirrored ? deg switch { 0 => 2, 90 => 5, 180 => 4, _ => 7 } : deg switch { 0 => 1, 90 => 6, 180 => 3, _ => 8 });
    }

    /// <summary>A TIFF block (a whole TIFF, or EXIF's) saying this orientation: the tag's two bytes where it has one, else a new first
    /// directory with it added at the end, everything else where it was. Null when it isn't a block that can take it.</summary>
    public static byte[]? WithOrientation(byte[] t, ushort orientation)
    {
        if (t.Length < 8 || t[0] != t[1] || t[0] is not ((byte)'I' or (byte)'M')) return null;
        bool le = t[0] == 'I';
        ushort U16(long at) => le ? BinaryPrimitives.ReadUInt16LittleEndian(t.AsSpan((int)at)) : BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan((int)at));
        uint U32(long at) => le ? BinaryPrimitives.ReadUInt32LittleEndian(t.AsSpan((int)at)) : BinaryPrimitives.ReadUInt32BigEndian(t.AsSpan((int)at));
        void W16(byte[] d, int at, ushort v) { if (le) BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(at), v); else BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(at), v); }
        void W32(byte[] d, int at, uint v) { if (le) BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(at), v); else BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(at), v); }
        if (U16(2) != 42) return null;   // BigTIFF
        long first = U32(4);
        if (first < 8 || first + 2 > t.Length) return null;
        int n = U16(first);
        if (first + 2 + n * 12 + 4 > t.Length) return null;
        int before = 0;
        for (int k = 0; k < n; k++)
        {
            int e = (int)first + 2 + k * 12;
            ushort tag = U16(e);
            if (tag < 0x0112) before = k + 1;
            if (tag != 0x0112) continue;
            if (U16(e + 2) != 3 || U32(e + 4) != 1) return null;
            var same = t.ToArray();
            W16(same, e + 8, orientation);
            return same;
        }
        int at = (t.Length + 1) & ~1;
        var o = new byte[checked(at + 2 + (n + 1) * 12 + 4)];
        t.CopyTo(o, 0);
        W16(o, at, (ushort)(n + 1));
        t.AsSpan((int)first + 2, before * 12).CopyTo(o.AsSpan(at + 2));
        int added = at + 2 + before * 12;
        W16(o, added, 0x0112); W16(o, added + 2, 3); W32(o, added + 4, 1); W16(o, added + 8, orientation);
        t.AsSpan((int)first + 2 + before * 12, (n - before) * 12 + 4).CopyTo(o.AsSpan(added + 12));
        W32(o, 4, (uint)at);
        return o;
    }

    /// <summary>A JPEG whose EXIF says this orientation (XMP's too, where it has one); nothing else changes, the picture data least of all.</summary>
    private static byte[] Jpeg(byte[] d, ushort orientation)
    {
        var segments = CropMetadata.Segments(d).ToList();
        var o = new MemoryStream();
        o.Write(d, 0, 2);
        bool exif = segments.Any(s => s.marker == 0xE1 && CropMetadata.Starts(s.seg, 4, "Exif\0\0"));
        void Exif(byte[] tiff)
        {
            int len = tiff.Length + 8;
            if (len > 0xFFFF) throw No("This picture's camera data has no room for the turn.");
            o.Write([0xFF, 0xE1, (byte)(len >> 8), (byte)len, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0]);
            o.Write(tiff);
        }
        void Fresh() => Exif(WithOrientation([(byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0], orientation)!);
        int at = 2;
        bool done = false;
        for (int i = 0; i < segments.Count; i++)
        {
            var (marker, seg) = segments[i];
            at += seg.Length;
            if (!exif && !done && !(i == 0 && marker == 0xE0)) { Fresh(); done = true; }
            if (marker == 0xE1 && !done && CropMetadata.Starts(seg, 4, "Exif\0\0"))
            {
                Exif(WithOrientation(seg[10..], orientation) ?? throw No("This picture's camera data can't take the turn."));
                done = true;
                continue;
            }
            if (marker == 0xE1 && CropMetadata.Starts(seg, 4, "http://ns.adobe.com/xap/1.0/\0")) PatchXmp(seg, orientation);
            o.Write(seg);
        }
        if (!done) Fresh();
        o.Write(d, at, d.Length - at);
        return o.ToArray();
    }

    private static void PatchXmp(byte[] seg, ushort orientation)
    {
        foreach (var lead in new[] { "tiff:Orientation=\"", "tiff:Orientation>" })
        {
            int i = seg.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(lead));
            if (i >= 0 && i + lead.Length < seg.Length && seg[i + lead.Length] is >= (byte)'1' and <= (byte)'8') seg[i + lead.Length] = (byte)('0' + orientation);
        }
    }
}
