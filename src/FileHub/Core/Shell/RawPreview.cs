using System.Buffers.Binary;
using System.IO;

namespace FileHub.Core.Shell;

/// <summary>
/// Finds the JPEGs a camera stored inside its RAW file, usually one at full size, without developing the RAW. Most RAWs are TIFF-shaped
/// (.rw2 and .orf with a magic number of their own), .cr3 is a box file like an MP4, .raf has a header of its own. Nothing in the file is
/// believed: every place is checked against the file's length, a JPEG counts only when it says so itself, and loops and long chains end.
/// </summary>
internal sealed class RawPreview
{
    /// <param name="Turn">the RAW's own EXIF orientation; 0 when it has none (then the JPEG's counts)</param>
    public readonly record struct Jpeg(long At, int Length, int Width, int Height, ushort Turn);

    private const int MaxFolders = 64, MaxEntries = 2000, MaxBoxes = 500, Smallest = 257;   // up to 256 px the stored thumbnail is as good
    private readonly Stream _file;
    private readonly long _length;
    private readonly CancellationToken _ct;
    private readonly HashSet<long> _seen = new();
    private readonly List<Jpeg> _found = new();
    private ushort _turn;
    private int _boxes;

    private RawPreview(Stream file, CancellationToken ct) { _file = file; _length = file.Length; _ct = ct; }

    /// <summary>The stored JPEGs worth showing, the largest first.</summary>
    public static List<Jpeg> Find(Stream file, CancellationToken ct = default)
    {
        var r = new RawPreview(file, ct);
        r.Look();
        return r._found.Select(j => j with { Turn = r._turn }).OrderByDescending(j => (long)j.Width * j.Height).ThenByDescending(j => j.Length).ToList();
    }

    private void Look()
    {
        Span<byte> head = stackalloc byte[92];
        if (!Read(0, head)) return;
        if (head.StartsWith("FUJIFILMCCD-RAW"u8)) Offer(BinaryPrimitives.ReadUInt32BigEndian(head[84..]), BinaryPrimitives.ReadUInt32BigEndian(head[88..]));
        else if (head[4..8].SequenceEqual("ftyp"u8)) Boxes(0, _length, 0);
        else Tiff(0);
    }

    private bool Read(long at, Span<byte> to)
    {
        if (at < 0 || at > _length - to.Length) return false;
        _ct.ThrowIfCancellationRequested();
        _file.Position = at;
        return _file.ReadAtLeast(to, to.Length, throwOnEndOfStream: false) == to.Length;   // (shorter: cut off meanwhile)
    }

    /// <summary>Notes a stretch of the file down, if it really is a JPEG the screen can show (a RAW's own pixels can be a lossless JPEG).</summary>
    private void Offer(long at, long length)
    {
        if (at <= 0 || length is < 100 or > 256 << 20 || at > _length - length || _found.Any(f => f.At == at)) return;
        Span<byte> b = stackalloc byte[10];
        if (!Read(at, b[..3]) || b[0] != 0xFF || b[1] != 0xD8 || b[2] != 0xFF) return;
        long p = at + 2, end = at + length;
        for (int i = 0; i < 200 && p + 10 <= end && Read(p, b) && b[0] == 0xFF; i++)
        {
            if (b[1] == 0xFF) { p++; continue; }   // a fill byte
            if (b[1] is 0xC0 or 0xC1 or 0xC2)
            {
                int h = b[5] << 8 | b[6], w = b[7] << 8 | b[8];
                if (b[4] == 8 && Math.Max(w, h) >= Smallest && Math.Min(w, h) > 0) _found.Add(new(at, (int)length, w, h, 0));
                return;
            }
            if (b[1] is >= 0xC3 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC) or 0xD9 or 0xDA) return;   // lossless and the like, or no size before the picture
            p += 2 + Math.Max(2, b[2] << 8 | b[3]);
        }
    }

    // ------------------------------------------------------------------ TIFF

    private readonly record struct Entry(ushort Tag, ushort Type, uint Count, long ValueAt);

    private ushort U16(ReadOnlySpan<byte> b, bool big) => big ? BinaryPrimitives.ReadUInt16BigEndian(b) : BinaryPrimitives.ReadUInt16LittleEndian(b);
    private uint U32(ReadOnlySpan<byte> b, bool big) => big ? BinaryPrimitives.ReadUInt32BigEndian(b) : BinaryPrimitives.ReadUInt32LittleEndian(b);

    /// <param name="start">where the TIFF begins in the file: its offsets count from there</param>
    private void Tiff(long start)
    {
        Span<byte> h = stackalloc byte[8];
        if (!Read(start, h)) return;
        bool big = h[0] == 'M' && h[1] == 'M';
        if (!big && !(h[0] == 'I' && h[1] == 'I')) return;
        if (U16(h[2..], big) is not (42 or 0x55 or 0x4F52 or 0x5352)) return;   // TIFF, Panasonic, Olympus twice
        long next = start + U32(h[4..], big);
        for (bool first = true; next > start; first = false) next = Folder(start, next, big, first, 0);
    }

    /// <summary>Reads one of a TIFF's folders and those in it; gives back where the next one in the chain is, 0 at its end.</summary>
    private long Folder(long start, long at, bool big, bool first, int depth, bool olympus = false)
    {
        if (depth > 4 || _seen.Count >= MaxFolders || !_seen.Add(at)) return 0;
        Span<byte> two = stackalloc byte[2];
        if (!Read(at, two)) return 0;
        int count = U16(two, big);
        if (count is 0 or > MaxEntries) return 0;
        var all = new byte[count * 12];
        if (!Read(at + 2, all)) return 0;

        long jpegAt = 0, jpegLength = 0, stripAt = 0, stripLength = 0, noteAt = 0;
        uint packed = 0, noteLength = 0;
        for (int i = 0; i < count; i++)
        {
            var e = all.AsSpan(i * 12, 12);
            ushort tag = U16(e, big), type = U16(e[2..], big);
            uint n = U32(e[4..], big), value = type == 3 ? U16(e[8..], big) : U32(e[8..], big);
            switch (tag)
            {
                case 0x101 when olympus: jpegAt = start + value; break;
                case 0x102 when olympus: jpegLength = value; break;
                case 0x2020 when olympus && depth == 2: Folder(start, start + value, big, false, depth + 1, olympus: true); break;   // Olympus' camera settings
                case 0x103 when !olympus: packed = value; break;
                case 0x111 when n == 1: stripAt = start + value; break;
                case 0x117 when n == 1: stripLength = value; break;
                case 0x201 when !olympus: jpegAt = start + value; break;
                case 0x202 when !olympus: jpegLength = value; break;
                case 0x112 when first && value is >= 1 and <= 8: _turn = (ushort)value; break;
                case 0x2E when first && type == 7: Offer(start + value, n); break;   // Panasonic's JpgFromRaw
                case 0x14A:   // SubIFDs: one is in the entry itself, more are in a list
                {
                    if (n == 1) { Folder(start, start + value, big, false, depth + 1); break; }
                    var list = new byte[Math.Min(n, 16) * 4];
                    if (Read(start + value, list)) for (int k = 0; k < list.Length; k += 4) Folder(start, start + U32(list.AsSpan(k), big), big, false, depth + 1);
                    break;
                }
                case 0x8769 when first: Folder(start, start + value, big, false, depth + 1); break;   // EXIF, for the maker's note in it
                case 0x927C when depth == 1: (noteAt, noteLength) = (start + value, n); break;
            }
        }
        if (jpegAt > 0) Offer(jpegAt, jpegLength);
        if (packed is 6 or 7 && stripAt > 0) Offer(stripAt, stripLength);
        if (noteAt > 0 && noteLength > 32) Olympus(noteAt);
        return Read(at + 2 + all.Length, all.AsSpan(0, 4)) && U32(all, big) is > 0 and var next ? start + next : 0;
    }

    /// <summary>An .orf keeps its JPEG's place in the maker's note, counted from the note's start.</summary>
    private void Olympus(long at)
    {
        Span<byte> h = stackalloc byte[16];
        if (!Read(at, h)) return;
        int skip = h.StartsWith("OLYMPUS\0"u8) ? 8 : h.StartsWith("OM SYSTEM\0"u8) ? 12 : 0;
        if (skip > 0) Folder(at, at + skip + 4, h[skip] == 'M', false, 2, olympus: true);
    }

    // ------------------------------------------------------------------ .cr3

    private static ReadOnlySpan<byte> CanonInfo => [0x85, 0xC0, 0xB6, 0x87, 0x82, 0x0F, 0x11, 0xE0, 0x81, 0x11, 0xF4, 0xCE, 0x46, 0x2B, 0x6A, 0x48];
    private static ReadOnlySpan<byte> CanonPreview => [0xEA, 0xF4, 0x2B, 0x5E, 0x1C, 0x98, 0x4B, 0x88, 0xB9, 0xFB, 0xB7, 0xDC, 0x40, 0x6E, 0x4D, 0x16];

    private void Boxes(long at, long end, int depth)
    {
        if (depth > 6) return;
        long sampleAt = 0, sampleLength = 0;
        Span<byte> h = stackalloc byte[16], b = stackalloc byte[16];
        while (at <= end - 8 && _boxes++ < MaxBoxes && Read(at, h[..8]))
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(h), body = at + 8;
            if (size == 1) { if (!Read(body, h[8..])) return; size = BinaryPrimitives.ReadInt64BigEndian(h[8..]); body += 8; }
            else if (size == 0) size = end - at;
            if (size < body - at || size > end - at) return;
            var type = h[4..8];
            if (type.SequenceEqual("moov"u8) || type.SequenceEqual("trak"u8) || type.SequenceEqual("mdia"u8) || type.SequenceEqual("minf"u8) || type.SequenceEqual("stbl"u8)) Boxes(body, at + size, depth + 1);
            else if (type.SequenceEqual("uuid"u8) && Read(body, b)) { if (b.SequenceEqual(CanonInfo)) Boxes(body + 16, at + size, depth + 1); else if (b.SequenceEqual(CanonPreview)) Boxes(body + 24, at + size, depth + 1); }
            else if (type.SequenceEqual("CMT1"u8)) Tiff(body);   // the RAW's own tags
            else if (type.SequenceEqual("PRVW"u8)) { if (Read(body + 12, b[..4])) Offer(body + 16, BinaryPrimitives.ReadUInt32BigEndian(b)); }
            // a track's one sample: the full-size JPEG is one of them
            else if (type.SequenceEqual("stsz"u8)) { if (Read(body, b)) sampleLength = BinaryPrimitives.ReadUInt32BigEndian(b[4..]) is > 0 and var all ? all : BinaryPrimitives.ReadUInt32BigEndian(b[12..]); }
            else if (type.SequenceEqual("co64"u8)) { if (Read(body, b)) sampleAt = BinaryPrimitives.ReadInt64BigEndian(b[8..]); }
            else if (type.SequenceEqual("stco"u8)) { if (Read(body, b[..12])) sampleAt = BinaryPrimitives.ReadUInt32BigEndian(b[8..]); }
            at += size;
        }
        if (sampleAt > 0) Offer(sampleAt, sampleLength);
    }
}
