using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows.Media.Imaging;
using System.Windows.Media;

namespace FileHub.Core.Shell;

/// <summary>Camera data (one EXIF block, moved whole) and colour profile from one kind of picture into another, and what an animated GIF or WebP says
/// about its timing. Plain logic, but for the tags Windows' codecs read from TIFF and RAW files.</summary>
internal static class ConvertMetadata
{
    /// <summary>The EXIF block (from its "II" or "MM" on) of a JPEG, PNG, WebP, HEIC or AVIF; null without one.</summary>
    public static byte[]? Exif(byte[] d)
    {
        if (d.Length < 16) return null;
        var found = d[0] == 0xFF && d[1] == 0xD8 ? CropMetadata.Segments(d).FirstOrDefault(s => s.marker == 0xE1 && CropMetadata.Starts(s.seg, 4, "Exif\0\0")).seg?[4..]
            : d[1] == 'P' ? CropMetadata.PngChunks(d).FirstOrDefault(c => c.type == "eXIf").chunk is { } c ? c[8..^4] : null
            : CropMetadata.Starts(d, 0, "RIFF") ? CropMetadata.RiffChunks(d).FirstOrDefault(c => c.type == "EXIF").data
            : CropMetadata.Starts(d, 4, "ftyp") ? HeifExif(d) : null;
        if (found != null && CropMetadata.Starts(found, 0, "Exif\0\0")) found = found[6..];
        return found is { Length: > 8 } && (CropMetadata.Starts(found, 0, "II*\0") || CropMetadata.Starts(found, 0, "MM\0*")) ? found : null;
    }

    /// <summary>The "Exif" item of a HEIF file: its number from iinf, its place from iloc.</summary>
    private static byte[]? HeifExif(byte[] d)
    {
        long U(int at, int n) { long v = 0; for (int k = 0; k < n; k++) v = v << 8 | d[at + k]; return v; }
        IEnumerable<(string Type, int At, int End)> Boxes(int at, int end)
        {
            while (at + 8 <= end)
            {
                long size = U(at, 4); int head = 8;
                if (size == 1 && at + 16 <= end) { size = U(at + 8, 8); head = 16; }
                if (size == 0) size = end - at;
                if (size < head || size > end - at) yield break;
                yield return (Encoding.ASCII.GetString(d, at + 4, 4), at + head, (int)(at + size));
                at += (int)size;
            }
        }
        try
        {
            var meta = Boxes(0, d.Length).First(b => b.Type == "meta");
            var inside = Boxes(meta.At + 4, meta.End).ToList();
            var iinf = inside.First(b => b.Type == "iinf"); var iloc = inside.First(b => b.Type == "iloc");
            long item = -1;
            foreach (var e in Boxes(iinf.At + (d[iinf.At] == 0 ? 6 : 8), iinf.End))
                if (e.Type == "infe" && d[e.At] is 2 or 3 && (d[e.At] == 2 ? 2 : 4) is var wide && Encoding.ASCII.GetString(d, e.At + 4 + wide + 2, 4) == "Exif") { item = U(e.At + 4, wide); break; }
            if (item < 0) return null;
            int version = d[iloc.At], at = iloc.At + 4, offsets = d[at] >> 4, lengths = d[at] & 15, bases = d[at + 1] >> 4, indexes = version > 0 ? d[at + 1] & 15 : 0, id = version < 2 ? 2 : 4;
            at += 2;
            long count = U(at, id); at += id;
            for (; count > 0; count--)
            {
                long number = U(at, id); at += id;
                int how = version > 0 ? (int)U(at, 2) & 15 : 0; if (version > 0) at += 2;
                at += 2;   // which file: this one
                long from = U(at, bases); at += bases;
                int extents = (int)U(at, 2); at += 2;
                if (number != item) { at += extents * (indexes + offsets + lengths); continue; }
                at += indexes;
                from += U(at, offsets); int length = (int)U(at + offsets, lengths);
                if (how == 1 && inside.FirstOrDefault(b => b.Type == "idat") is { Type: not null } idat) from += idat.At;
                if (extents != 1 || how > 1 || length < 12) return null;
                var block = d.AsSpan((int)from, length);
                return block[(4 + (int)BinaryPrimitives.ReadUInt32BigEndian(block))..].ToArray();   // it starts with how far on the EXIF begins
            }
        }
        catch (Exception e) when (e is InvalidOperationException or IndexOutOfRangeException or ArgumentException or OverflowException) { }   // not as it should be: no camera data then
        return null;
    }

    /// <summary>The same block made of what Windows' codec read (TIFF, RAW): the basic tags, then the camera's and the place's own lists.</summary>
    public static byte[]? Exif(BitmapMetadata? from)
    {
        if (from == null) return null;
        var m = new BitmapMetadata("jpg");
        int took = 0;
        void Take(string query, string to) { try { if (from.GetQuery(query) is { } v) { m.SetQuery(to, v); took++; } } catch (Exception e) when (e is not OutOfMemoryException) { } }   // some cameras' tags can't be written back: the others still go
        foreach (int tag in new[] { 270, 271, 272, 305, 306, 315, 33432 }) Take($"/ifd/{{ushort={tag}}}", $"/app1/ifd/{{ushort={tag}}}");
        foreach (string list in new[] { "/ifd/exif", "/ifd/gps" })   // one by one: a whole list isn't taken
        {
            var tags = new List<string>();
            try { if (from.GetQuery(list) is BitmapMetadata inside) tags.AddRange(inside); } catch (Exception e) when (e is not OutOfMemoryException) { }
            foreach (string tag in tags) Take(list + tag, "/app1" + list + tag);
        }
        if (took == 0) return null;
        try
        {
            var enc = new JpegBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgr24, null, new byte[4], 4), null, m, null));
            var ms = new MemoryStream();
            enc.Save(ms);
            return Exif(ms.ToArray());
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    private static byte[] Upright(byte[] exif, int w, int h) { var e = exif.ToArray(); CropMetadata.PatchExif(e, w, h); return e; }

    /// <summary>EXIF and profile right after a new JPEG's first block. A block over 64 KB doesn't fit in one, so it's left out.</summary>
    public static byte[] IntoJpeg(byte[] made, byte[]? exif, byte[]? icc, int w, int h)
    {
        int at = CropMetadata.Segments(made).FirstOrDefault() is { marker: 0xE0 } first ? 2 + first.seg.Length : 2;
        var o = new MemoryStream();
        o.Write(made, 0, at);
        void Segment(byte marker, params byte[][] parts)
        {
            int n = 2 + parts.Sum(p => p.Length);
            o.Write([0xFF, marker, (byte)(n >> 8), (byte)n]);
            foreach (var p in parts) o.Write(p);
        }
        if (exif is { Length: <= 65527 }) Segment(0xE1, "Exif\0\0"u8.ToArray(), Upright(exif, w, h));
        if (icc is { Length: < 255 * 65519 })
        {
            var parts = icc.Chunk(65519).ToList();
            for (int k = 0; k < parts.Count; k++) Segment(0xE2, "ICC_PROFILE\0"u8.ToArray(), [(byte)(k + 1), (byte)parts.Count], parts[k]);
        }
        o.Write(made, at, made.Length - at);
        return o.ToArray();
    }

    /// <summary>EXIF and profile in a new PNG, right after its header. The profile replaces what the encoder says about colour.</summary>
    public static byte[] IntoPng(byte[] made, byte[]? exif, byte[]? icc, int w, int h)
    {
        var o = new MemoryStream();
        o.Write(made, 0, 8);
        void Chunk(string type, byte[] data)
        {
            var c = new byte[data.Length + 12];
            BinaryPrimitives.WriteInt32BigEndian(c, data.Length);
            Encoding.ASCII.GetBytes(type, c.AsSpan(4));
            data.CopyTo(c, 8);
            BinaryPrimitives.WriteUInt32BigEndian(c.AsSpan(8 + data.Length), CropMetadata.Crc(c.AsSpan(4, data.Length + 4)));
            o.Write(c);
        }
        foreach (var (type, chunk) in CropMetadata.PngChunks(made))
        {
            if (icc != null && type is "iCCP" or "sRGB" or "gAMA" or "cHRM") continue;
            o.Write(chunk);
            if (type != "IHDR") continue;
            if (icc != null)
            {
                var z = new MemoryStream();
                z.Write("icc\0\0"u8);   // its name, and "deflate"
                using (var pack = new ZLibStream(z, CompressionLevel.Optimal, leaveOpen: true)) pack.Write(icc);
                Chunk("iCCP", z.ToArray());
            }
            if (exif != null) Chunk("eXIf", Upright(exif, w, h));
        }
        return o.ToArray();
    }

    /// <summary>The file ends before its picture does: Windows' codecs and FFmpeg show grey for the rest, without a word.</summary>
    public static bool EndsEarly(byte[] d)
        => d.Length < 16 || (d[0] == 0xFF && d[1] == 0xD8 ? d.AsSpan(2 + CropMetadata.Segments(d).Sum(s => s.seg.Length)).IndexOf(new byte[] { 0xFF, 0xD9 }) < 0
        : CropMetadata.Starts(d, 1, "PNG") ? !CropMetadata.PngChunks(d).Any(c => c.type == "IEND")
        : CropMetadata.Starts(d, 0, "GIF8") ? Animation(d) == null
        : CropMetadata.Starts(d, 0, "RIFF") && BitConverter.ToUInt32(d, 4) + 7L > d.Length);

    // ------------------------------------------------------------------ animations

    /// <param name="Plays">how often it plays, 0 for ever</param>
    public sealed record Moves(int W, int H, int Frames, int Ms, int Plays);

    /// <summary>What a GIF or WebP says about its frames (null: neither, or damaged). A GIF's delays under 0.02 s count as 0.1, as every program shows them.</summary>
    public static Moves? Animation(byte[] d)
    {
        int U16(int at) => d[at] | d[at + 1] << 8;
        int frames = 0, ms = 0, plays = 1;
        try
        {
            if (CropMetadata.Starts(d, 0, "RIFF"))
            {
                int w = 0, h = 0;
                foreach (var (type, c) in CropMetadata.RiffChunks(d))
                {
                    int At(int at) => c[at] | c[at + 1] << 8 | c[at + 2] << 16;
                    if (type == "VP8X") { w = At(4) + 1; h = At(7) + 1; }
                    else if (type == "ANIM") plays = c[4] | c[5] << 8;
                    else if (type == "ANMF") { frames++; ms += At(12); }
                }
                return new(w, h, frames, ms, plays);
            }
            if (!CropMetadata.Starts(d, 0, "GIF8")) return null;
            int at = 13 + ((d[10] & 0x80) != 0 ? 3 << (d[10] & 7) + 1 : 0), delay = 10;
            void Skip() { while (d[at] != 0) at += d[at] + 1; at++; }   // a row of blocks, each with its length first
            while (at < d.Length && d[at] != 0x3B)
            {
                if (d[at] == 0x2C)
                {
                    frames++; ms += delay * 10; delay = 10;
                    at += 10 + ((d[at + 9] & 0x80) != 0 ? 3 << (d[at + 9] & 7) + 1 : 0) + 1;
                    Skip();
                }
                else if (d[at] == 0x21)
                {
                    byte kind = d[at + 1];
                    if (kind == 0xF9) delay = U16(at + 4) is >= 2 and var hundredths ? hundredths : 10;
                    if (kind == 0xFF && CropMetadata.Starts(d, at + 3, "NETSCAPE2.0") && d[at + 14] == 3) plays = U16(at + 16) is > 0 and var again ? again + 1 : 0;
                    at += 2;
                    Skip();
                }
                else return null;
            }
            return new(U16(6), U16(8), frames, ms, plays);
        }
        catch (IndexOutOfRangeException) { return null; }
    }
}
