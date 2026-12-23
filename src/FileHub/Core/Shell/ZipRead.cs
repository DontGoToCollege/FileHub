using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace FileHub.Core.Shell;

/// <summary>
/// A .zip's own list, read down to the byte: where each entry starts and ends in the file, so an edit can carry entries
/// across as they are (.NET's ZipArchive doesn't tell). Anything it can't account for is refused, with why.
/// </summary>
internal sealed class ZipIndex
{
    internal sealed class Entry
    {
        /// <summary>Its record in the zip's list, as it is.</summary>
        public required byte[] Central;
        public required byte[] NameBytes;
        /// <summary>As .NET (and so FileHub's listing) reads it, with "/" between folders.</summary>
        public required string Name;
        public ushort Flags, Method;
        public uint Crc;
        public long Packed, Size;
        /// <summary>Where its local header, its data and whatever follows it (exclusive) are; the last two after <see cref="Locate"/>.</summary>
        public long At, DataAt, End;
        public bool IsFolder => Name.EndsWith('/');
        /// <summary>Its name without the "/" that marks a folder.</summary>
        public string Path => Name.TrimEnd('/');
        /// <summary>For the window that asks about taken names: size and date as a listing shows them.</summary>
        public Found Is
        {
            get
            {
                uint t = U32(Central, 12);
                DateTime when = default;
                try { when = new DateTime(1980 + (int)(t >> 25), (int)(t >> 21 & 15), (int)(t >> 16 & 31), (int)(t >> 11 & 31), (int)(t >> 5 & 63), (int)(t & 31) * 2, DateTimeKind.Local).ToUniversalTime(); } catch (ArgumentOutOfRangeException) { }
                return new(IsFolder ? FileAttributes.Directory : FileAttributes.Normal, IsFolder ? 0 : Size, when, when);
            }
        }
        public bool Encrypted => (Flags & 0x2041) != 0;
    }

    public List<Entry> Entries { get; } = new();
    public byte[] Comment { get; private set; } = Array.Empty<byte>();
    /// <summary>Where the list starts, and its bytes.</summary>
    public long ListAt { get; private set; }
    public byte[] List { get; private set; } = Array.Empty<byte>();

    internal static ushort U16(ReadOnlySpan<byte> d, int at) => BinaryPrimitives.ReadUInt16LittleEndian(d[at..]);
    internal static uint U32(ReadOnlySpan<byte> d, int at) => BinaryPrimitives.ReadUInt32LittleEndian(d[at..]);
    internal static long I64(ReadOnlySpan<byte> d, int at) => BinaryPrimitives.ReadInt64LittleEndian(d[at..]);
    private static InvalidDataException No(string why) => new(why);

    internal static byte[] ReadAt(SafeFileHandle h, long at, long count)
    {
        if (at < 0 || count < 0 || count > Array.MaxLength || at + count > RandomAccess.GetLength(h)) throw No("the zip is damaged or cut off");
        var d = new byte[count];
        for (int got = 0, n; got < d.Length; got += n) if ((n = RandomAccess.Read(h, d.AsSpan(got), at + got)) == 0) throw No("the zip is damaged or cut off");
        return d;
    }

    public static ZipIndex Read(SafeFileHandle h)
    {
        var x = new ZipIndex();
        long length = RandomAccess.GetLength(h);
        int tail = (int)Math.Min(length, 22 + 65535);
        var d = ReadAt(h, length - tail, tail);
        int e = tail - 22;
        while (e >= 0 && !(U32(d, e) == 0x06054b50 && U16(d, e + 20) == tail - e - 22)) e--;
        if (e < 0) throw No("the zip is damaged, or has something after its end");
        x.Comment = d[(e + 22)..];
        long endAt = length - tail + e, count = U16(d, e + 10), size = U32(d, e + 12), at = U32(d, e + 16);
        bool parts = U16(d, e + 4) is not (0 or 0xFFFF) || U16(d, e + 6) is not (0 or 0xFFFF);
        if (endAt >= 20 && ReadAt(h, endAt - 20, 20) is var l && U32(l, 0) == 0x07064b50)   // zip64: the real numbers are in a record of their own
        {
            long z = I64(l, 8);
            var r = ReadAt(h, z, 56);
            if (U32(r, 0) != 0x06064b50) throw No("the zip is damaged");
            if (I64(r, 4) != 44 || z + 56 != endAt - 20) throw No("the zip has something in it that FileHub doesn't know");
            parts |= U32(r, 16) != 0 || U32(r, 20) != 0;
            (count, size, at, endAt) = (I64(r, 32), I64(r, 40), I64(r, 48), z);
        }
        if (parts) throw No("the zip is one of several parts");
        if (at + size != endAt) throw No("the zip has a digital signature, or something in front of it");
        (x.ListAt, x.List) = (at, ReadAt(h, at, size));
        int p = 0;
        for (long i = 0; i < count; i++)
        {
            if (p + 46 > x.List.Length || U32(x.List, p) != 0x02014b50) throw No("the zip's list is damaged");
            int n = U16(x.List, p + 28), extra = U16(x.List, p + 30), all = 46 + n + extra + U16(x.List, p + 32);
            if (p + all > x.List.Length) throw No("the zip's list is damaged");
            var c = x.List[p..(p + all)];
            var name = c[46..(46 + n)];
            var it = new Entry
            {
                Central = c, NameBytes = name, Name = Encoding.UTF8.GetString(name).Replace('\\', '/'),
                Flags = U16(c, 8), Method = U16(c, 10), Crc = U32(c, 16), Packed = U32(c, 20), Size = U32(c, 24), At = U32(c, 42),
            };
            if (Zip64(c) is var (from, len) && len > 0)
            {
                int q = from + 4;
                long Next() { if (q + 8 > from + len) throw No("the zip's list is damaged"); q += 8; return I64(c, q - 8); }
                if (it.Size == uint.MaxValue) it.Size = Next();
                if (it.Packed == uint.MaxValue) it.Packed = Next();
                if (it.At == uint.MaxValue) it.At = Next();
            }
            if (U16(c, 34) is not (0 or 0xFFFF)) throw No("the zip is one of several parts");
            if (it.Size < 0 || it.Packed < 0 || it.At < 0) throw No("the zip's list is damaged");
            x.Entries.Add(it);
            p += all;
        }
        if (p != x.List.Length) throw No("the zip has a digital signature, or something else after its list");
        return x;
    }

    /// <summary>Where the zip64 block is in a list record's extra data (with its 4 bytes of heading), or nothing.</summary>
    internal static (int At, int Length) Zip64(ReadOnlySpan<byte> central)
    {
        int at = 46 + U16(central, 28), end = at + U16(central, 30);
        while (at + 4 <= end)
        {
            int len = 4 + U16(central, at + 2);
            if (at + len > end) break;
            if (U16(central, at) == 1) return (at, len);
            at += len;
        }
        return default;
    }

    /// <summary>Finds each entry's exact place in the file. Throws when something there isn't what the list says.</summary>
    public void Locate(SafeFileHandle h)
    {
        foreach (var e in Entries)
        {
            var l = ReadAt(h, e.At, 30);
            if (U32(l, 0) != 0x04034b50 || U16(l, 8) != e.Method || ((U16(l, 6) ^ e.Flags) & 1) != 0) throw No($"\"{e.Name}\" isn't where the zip's list says");
            e.DataAt = e.At + 30 + U16(l, 26) + U16(l, 28);
            e.End = e.DataAt + e.Packed;
            if (e.End > ListAt || e.End < e.DataAt) throw No($"\"{e.Name}\" isn't where the zip's list says");
            if ((U16(l, 6) & 8) == 0) continue;
            int more = Descriptor(ReadAt(h, e.End, Math.Min(24, ListAt - e.End)), e);
            if (more < 0) throw No($"\"{e.Name}\" is stored in a way FileHub doesn't know");
            e.End += more;
        }
        long last = 0;
        foreach (var e in Entries.OrderBy(e => e.At)) { if (e.At < last) throw No("entries in the zip lie over each other"); last = e.End; }
        if (ListAt > 0 && U32(ReadAt(h, 0, 4), 0) != 0x04034b50) throw No("the zip has something in front of its files (a program?)");
        if (ListAt - last >= 16 && Encoding.ASCII.GetString(ReadAt(h, ListAt - 16, 16)) == "APK Sig Block 42") throw No("the zip has a digital signature, which an edit would break");
    }

    /// <summary>How long the size-and-check record behind an entry's data is: with or without its mark, 4 or 8 bytes a size. -1: none that fits.</summary>
    private static int Descriptor(ReadOnlySpan<byte> d, Entry e)
    {
        for (int mark = 4; mark >= 0; mark -= 4)
        {
            if (mark > 0 && (d.Length < 4 || U32(d, 0) != 0x08074b50) || d.Length < mark + 12) continue;
            var r = d[mark..];
            if (U32(r, 0) != e.Crc) continue;
            if (r.Length >= 20 && I64(r, 4) == e.Packed && I64(r, 12) == e.Size) return mark + 20;
            if (U32(r, 4) == (uint)e.Packed && U32(r, 8) == (uint)e.Size) return mark + 12;
        }
        return -1;
    }
}

/// <summary>Reads stretches of a file through a 1 MB window on a page boundary, as reading past Windows' cache needs.</summary>
internal sealed unsafe class DiskWindow(SafeFileHandle file) : Stream
{
    private const int Size = 1 << 20;
    private byte* _buffer = (byte*)NativeMemory.AlignedAlloc(Size, 4096);
    private long _from, _at, _end;
    private int _have, _tail;

    /// <param name="open">a stretch of deflate that isn't the last of its file: an empty last block is added, so it can be unpacked by itself</param>
    public DiskWindow Set(long at, long count, bool open = false) { _at = at; _end = at + count; _tail = open ? 2 : 0; return this; }

    public override int Read(Span<byte> to)
    {
        if (to.Length == 0) return 0;
        if (_at >= _end)
        {
            if (_tail == 0) return 0;
            to[0] = (byte)(_tail-- == 2 ? 3 : 0);
            return 1;
        }
        if (_at < _from || _at >= _from + _have)
        {
            _from = _at / 4096 * 4096;
            _have = RandomAccess.Read(file, new Span<byte>(_buffer, Size), _from);
            if (_at >= _from + _have) throw new EndOfStreamException("the zip is cut off");
        }
        int n = (int)Math.Min(Math.Min(to.Length, _end - _at), _from + _have - _at);
        new ReadOnlySpan<byte>(_buffer + (_at - _from), n).CopyTo(to);
        _at += n;
        return n;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { NativeMemory.AlignedFree(_buffer); _buffer = null; base.Dispose(disposing); }
}
