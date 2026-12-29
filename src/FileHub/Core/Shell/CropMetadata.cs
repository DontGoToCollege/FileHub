using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace FileHub.Core.Shell;

/// <summary>Carries a picture's camera data, date taken and colour profile over to its cropped file byte for byte: the
/// encoder writes the pixels, these move the original's blocks across (JPEG segments, PNG and WebP chunks). Plain logic.</summary>
public static class CropMetadata
{
    /// <summary>The source's EXIF, XMP, colour profile, IPTC and comment segments in the new JPEG; EXIF says upright, has
    /// the new size and loses its (now wrong) thumbnail.</summary>
    public static byte[] Jpeg(byte[] source, byte[] made, int w, int h, bool keepProfile)
    {
        if (source.Length < 4 || source[0] != 0xFF || source[1] != 0xD8) return made;
        var take = new List<byte[]>();
        foreach (var (marker, seg) in Segments(source))
        {
            if (marker is not (0xE0 or 0xE1 or 0xE2 or 0xED or 0xFE)) continue;
            if (marker == 0xE2 && (!keepProfile || !Starts(seg, 4, "ICC_PROFILE\0"))) continue;   // not MPF: it points at pictures that are gone
            var copy = seg.ToArray();
            if (marker == 0xE1 && Starts(copy, 4, "Exif\0\0")) PatchExif(copy.AsSpan(10), w, h);
            if (marker == 0xE1 && Starts(copy, 4, "http://ns.adobe.com/xap/1.0/\0")) PatchXmp(copy, 1);
            take.Add(copy);
        }
        var o = new MemoryStream();
        o.Write(made, 0, 2);
        foreach (var s in take) o.Write(s);
        int at = 2;
        foreach (var (marker, seg) in Segments(made))
        {
            // the encoder's own APP blocks go when the source's stand in their place
            if (marker is >= 0xE0 and <= 0xEF && take.Count > 0) { at += seg.Length; continue; }
            o.Write(seg); at += seg.Length;
        }
        o.Write(made, at, made.Length - at);
        return o.ToArray();
    }

    /// <summary>The header segments (marker to the end of its data) up to the start of the scan.</summary>
    internal static IEnumerable<(byte marker, byte[] seg)> Segments(byte[] d)
    {
        for (int i = 2; i + 4 <= d.Length && d[i] == 0xFF && d[i + 1] != 0xDA;)
        {
            int len = 2 + (d[i + 2] << 8 | d[i + 3]);
            if (len < 4 || i + len > d.Length) yield break;
            yield return (d[i + 1], d[i..(i + len)]);
            i += len;
        }
    }

    internal static bool Starts(byte[] d, int at, string text)
        => d.Length >= at + text.Length && Encoding.ASCII.GetString(d, at, text.Length) == text;

    /// <summary>In a TIFF block (EXIF): orientation 1, the pixel dimensions, no second (thumbnail) directory.</summary>
    public static void PatchExif(Span<byte> t, int w, int h)
    {
        if (t.Length < 8) return;
        bool le = t[0] == 'I';
        static uint U(Span<byte> d, int at, int n, bool le)
        {
            uint v = 0;
            for (int k = 0; k < n; k++) v |= (uint)d[at + k] << (8 * (le ? k : n - 1 - k));
            return v;
        }
        static void Put(Span<byte> d, int at, int n, uint v, bool le)
        {
            for (int k = 0; k < n; k++) d[at + k] = (byte)(v >> (8 * (le ? k : n - 1 - k)));
        }
        void Directory(Span<byte> d, int at, bool first)
        {
            if (at < 8 || at + 2 > d.Length) return;
            int n = (int)U(d, at, 2, le);
            if (at + 2 + n * 12 > d.Length) return;
            for (int k = 0; k < n; k++)
            {
                int e = at + 2 + k * 12;
                uint tag = U(d, e, 2, le), type = U(d, e + 2, 2, le);
                int size = type == 3 ? 2 : 4;
                if (first && tag == 0x0112) Put(d, e + 8, 2, 1, le);
                if (first && tag == 0x8769) Directory(d, (int)U(d, e + 8, 4, le), false);
                if (!first && tag is 0xA002 or 0xA003) Put(d, e + 8, size, (uint)(tag == 0xA002 ? w : h), le);
            }
            if (first && at + 2 + n * 12 + 4 <= d.Length) Put(d, at + 2 + n * 12, 4, 0, le);
        }
        Directory(t, (int)U(t, 4, 4, le), true);
    }

    /// <summary>Every orientation in a block holding XMP made to say this, byte for byte: attribute or element, either quote,
    /// whatever the file calls the TIFF namespace (Windows reads all of those).</summary>
    internal static void PatchXmp(Span<byte> xmp, ushort orientation)
    {
        var text = Encoding.Latin1.GetString(xmp);   // a char a byte, so the places match
        var names = Regex.Matches(text, @"xmlns:([\w.-]+)\s*=\s*[""']http://ns\.adobe\.com/tiff/1\.0/").Select(m => Regex.Escape(m.Groups[1].Value)).Append("tiff");
        foreach (Match m in Regex.Matches(text, $@"(?<![\w./-])(?:{string.Join('|', names)}):Orientation(?:\s*=\s*[""']|\s*>)\s*([1-8])"))
            xmp[m.Groups[1].Index] = (byte)('0' + orientation);
    }

    private static readonly string[] PngKeep = { "iCCP", "sRGB", "gAMA", "cHRM", "pHYs", "tEXt", "zTXt", "iTXt", "eXIf" };

    /// <summary>The source PNG's colour, size-on-paper, text and EXIF chunks in the new one, replacing the encoder's; EXIF and
    /// XMP say upright.</summary>
    public static byte[] Png(byte[] source, byte[] made, int w, int h)
    {
        var take = PngChunks(source).Where(c => PngKeep.Contains(c.type)).ToList();
        if (take.Count == 0) return made;
        var o = new MemoryStream();
        o.Write(made, 0, 8);
        foreach (var (type, chunk) in PngChunks(made))
        {
            if (PngKeep.Contains(type)) continue;
            o.Write(chunk);
            if (type != "IHDR") continue;
            foreach (var t in take)
            {
                bool xmp = t.type == "iTXt" && Starts(t.chunk, 8, "XML:com.adobe.xmp\0\0");   // second 0: not compressed
                if (t.type != "eXIf" && !xmp) { o.Write(t.chunk); continue; }
                var c = t.chunk.ToArray();
                if (xmp) PatchXmp(c.AsSpan(8, c.Length - 12), 1);
                else PatchExif(c.AsSpan(8, c.Length - 12), w, h);
                uint crc = Crc(c.AsSpan(4, c.Length - 8));
                for (int k = 0; k < 4; k++) c[c.Length - 4 + k] = (byte)(crc >> (24 - 8 * k));
                o.Write(c);
            }
        }
        return o.ToArray();
    }

    internal static IEnumerable<(string type, byte[] chunk)> PngChunks(byte[] d)
    {
        if (d.Length < 8 || d[1] != 'P') yield break;
        for (int p = 8; p + 12 <= d.Length;)
        {
            int len = d[p] << 24 | d[p + 1] << 16 | d[p + 2] << 8 | d[p + 3];
            if (len < 0 || len > d.Length - p - 12) yield break;
            yield return (Encoding.ASCII.GetString(d, p + 4, 4), d[p..(p + len + 12)]);
            p += len + 12;
        }
    }

    /// <summary>CRC-32 as PNG and zip use it; <paramref name="soFar"/> carries on from the data before.</summary>
    public static uint Crc(ReadOnlySpan<byte> d, uint soFar = 0)
    {
        var t = CrcTable;
        uint c = ~soFar;
        for (; d.Length >= 8; d = d[8..])   // eight bytes a step: whole zips go through here
        {
            uint a = BinaryPrimitives.ReadUInt32LittleEndian(d) ^ c, b = BinaryPrimitives.ReadUInt32LittleEndian(d[4..]);
            c = t[7, (byte)a] ^ t[6, (byte)(a >> 8)] ^ t[5, (byte)(a >> 16)] ^ t[4, a >> 24]
              ^ t[3, (byte)b] ^ t[2, (byte)(b >> 8)] ^ t[1, (byte)(b >> 16)] ^ t[0, b >> 24];
        }
        foreach (byte b in d) c = c >> 8 ^ t[0, (byte)(c ^ b)];
        return ~c;
    }

    private static readonly uint[,] CrcTable = MakeCrcTable();
    private static uint[,] MakeCrcTable()
    {
        var t = new uint[8, 256];
        for (int i = 0; i < 256; i++)
        {
            uint c = (uint)i;
            for (int k = 0; k < 8; k++) c = c >> 1 ^ (0xEDB88320 & (uint)-(int)(c & 1));
            t[0, i] = c;
        }
        for (int k = 1; k < 8; k++) for (int i = 0; i < 256; i++) t[k, i] = t[k - 1, i] >> 8 ^ t[0, (byte)t[k - 1, i]];
        return t;
    }

    /// <summary>The source WebP's colour profile and EXIF chunks in the new one (FFmpeg writes neither).</summary>
    public static byte[] WebP(byte[] source, byte[] made, int w, int h)
    {
        var from = RiffChunks(source).ToList();
        var icc = from.FirstOrDefault(c => c.type == "ICCP").data;
        return WebP(icc, from.FirstOrDefault(c => c.type == "EXIF").data, made, w, h);
    }

    /// <summary>This profile and EXIF block (null: none) in a new WebP.</summary>
    internal static byte[] WebP(byte[]? icc, byte[]? exif, byte[] made, int w, int h)
    {
        if (icc == null && exif == null) return made;
        var parts = RiffChunks(made).Where(c => c.type is "VP8 " or "VP8L" or "ALPH").ToList();
        if (parts.Count == 0) return made;
        bool alpha = parts.Any(c => c.type == "ALPH" || c.type == "VP8L" && c.data.Length > 4 && (c.data[4] & 0x10) != 0);
        var x = new byte[10];
        x[0] = (byte)((icc != null ? 0x20 : 0) | (alpha ? 0x10 : 0) | (exif != null ? 0x08 : 0));
        for (int k = 0; k < 3; k++) { x[4 + k] = (byte)((w - 1) >> (8 * k)); x[7 + k] = (byte)((h - 1) >> (8 * k)); }
        var body = new MemoryStream();
        void Chunk(string type, byte[] data)
        {
            body.Write(Encoding.ASCII.GetBytes(type));
            body.Write(BitConverter.GetBytes(data.Length));
            body.Write(data);
            if ((data.Length & 1) != 0) body.WriteByte(0);
        }
        Chunk("VP8X", x);
        if (icc != null) Chunk("ICCP", icc);
        foreach (var (type, data) in parts) Chunk(type, data);
        if (exif != null)
        {
            var e = exif.ToArray();
            PatchExif(e.AsSpan(Starts(e, 0, "Exif\0\0") ? 6 : 0), w, h);
            Chunk("EXIF", e);
        }
        var o = new MemoryStream();
        o.Write("RIFF"u8);
        o.Write(BitConverter.GetBytes((int)body.Length + 4));
        o.Write("WEBP"u8);
        body.WriteTo(o);
        return o.ToArray();
    }

    public static IEnumerable<(string type, byte[] data)> RiffChunks(byte[] d)
    {
        if (d.Length < 12 || !Starts(d, 0, "RIFF") || !Starts(d, 8, "WEBP")) yield break;
        for (int p = 12; p + 8 <= d.Length;)
        {
            int len = BitConverter.ToInt32(d, p + 4);
            if (len < 0 || len > d.Length - p - 8) yield break;
            yield return (Encoding.ASCII.GetString(d, p, 4), d[(p + 8)..(p + 8 + len)]);
            p += 8 + len + (len & 1);
        }
    }
}
