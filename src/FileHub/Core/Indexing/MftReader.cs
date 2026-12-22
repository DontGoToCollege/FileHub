using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using FileHub.Platform;
using Microsoft.Win32.SafeHandles;
using static System.Buffers.Binary.BinaryPrimitives;

namespace FileHub.Core.Indexing;

/// <summary>
/// Lists a whole NTFS drive from its file table ($MFT), read straight off the volume (read-only): one long sequential
/// read instead of a seek per folder, which took minutes on a hard drive. Gives the entries the crawler gives; on any
/// doubt it returns null and <see cref="IndexBuilder"/> crawls the drive instead. Needs admin rights.
/// </summary>
internal static class MftReader
{
    private const int ChunkBytes = 4 << 20;
    private const int RootRecord = 5, FirstUserRecord = 16;   // records below are NTFS's own files ($MFT, $LogFile…)

    public static FileIndex? TryRead(string root, IReadOnlyList<string> excludes, IProgress<IndexProgress>? progress, CancellationToken ct, ManualResetEventSlim? runGate)
    {
        if (root.Length != 3 || root[1] != ':') return null;   // a folder added in Settings: crawled
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var table = ReadTable(root, progress, ct, runGate);
            double readSeconds = sw.Elapsed.TotalSeconds;
            var index = table.ToIndex(root, excludes, ct, runGate);
            Log.Info($"Read the file table of {root}: {index.Count:N0} entries in {sw.Elapsed.TotalSeconds:F1}s ({readSeconds:F1}s reading)");
            return index;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { Log.Warn($"File table of {root} not used, listing its folders instead: {e.Message}"); return null; }
    }

    // ------------------------------------------------------------------ reading the volume

    private static unsafe Table ReadTable(string root, IProgress<IndexProgress>? progress, CancellationToken ct, ManualResetEventSlim? runGate)
    {
        using var volume = CreateFileW(@"\\.\" + root[..2], 0x80000000 /* GENERIC_READ */, FileShare.ReadWrite, IntPtr.Zero, FileMode.Open,
            0x20000000 | 0x08000000 /* NO_BUFFERING, SEQUENTIAL_SCAN */, IntPtr.Zero);
        if (volume.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var data = new byte[96];   // NTFS_VOLUME_DATA_BUFFER; fails on anything but NTFS
        if (!DeviceIoControl(volume, 0x00090064 /* FSCTL_GET_NTFS_VOLUME_DATA */, IntPtr.Zero, 0, data, data.Length, out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        int cluster = ReadInt32LittleEndian(data.AsSpan(44)), recordSize = ReadInt32LittleEndian(data.AsSpan(48));
        long length = ReadInt64LittleEndian(data.AsSpan(56)), mftStart = ReadInt64LittleEndian(data.AsSpan(64));
        if (recordSize is < 1024 or > 4096 || cluster < recordSize || cluster > ChunkBytes || length <= 0 || length % recordSize != 0 || length / recordSize > 50_000_000)
            throw new InvalidDataException($"unexpected layout (cluster {cluster}, record {recordSize}, table {length})");

        byte* buffer = (byte*)NativeMemory.AlignedAlloc(ChunkBytes, 4096);
        try
        {
            void Fill(long at, int bytes)
            {
                for (int done = 0; done < bytes;)
                {
                    int got = RandomAccess.Read(volume, new Span<byte>(buffer + done, bytes - done), at + done);
                    if (got <= 0) throw new EndOfStreamException("the volume ended inside the file table");
                    done += got;
                }
            }

            // record 0 is $MFT itself: its data runs say where the rest of the table is (with many fragments, partly in
            // further records that its attribute list names)
            Fill(mftStart * cluster, cluster);
            var first = new Span<byte>(buffer, recordSize).ToArray();
            if (!Fixup(first)) throw new InvalidDataException("record 0 is damaged");
            var runs = new List<(long Vcn, long Lcn, long Count)>();
            var list = Array.Empty<byte>();
            foreach (var a in new Attributes(first))
            {
                if (a.Type == 0x80 && a.NameLength == 0) AddRuns(runs, a.Bytes);
                if (a.Type != 0x20) continue;
                if (!a.NonResident) { list = a.Value.ToArray(); continue; }
                var parts = new List<(long Vcn, long Lcn, long Count)>();
                AddRuns(parts, a.Bytes);
                long size = ReadInt64LittleEndian(a.Bytes[48..]);
                if (size is <= 0 or > ChunkBytes) throw new InvalidDataException("unexpected attribute list");
                var all = new MemoryStream();
                foreach (var (_, lcn, count) in parts)
                {
                    int bytes = checked((int)(count * cluster));
                    if (bytes > ChunkBytes) throw new InvalidDataException("unexpected attribute list");
                    Fill(lcn * cluster, bytes);
                    all.Write(new ReadOnlySpan<byte>(buffer, bytes));
                }
                list = all.ToArray()[..(int)size];
            }
            var more = new List<(long Vcn, long Record)>();
            for (int at = 0; at + 26 <= list.Length;)
            {
                int len = ReadUInt16LittleEndian(list.AsSpan(at + 4));
                if (len < 26) break;
                long record = ReadInt64LittleEndian(list.AsSpan(at + 16)) & 0xFFFF_FFFF_FFFF;
                if (ReadUInt32LittleEndian(list.AsSpan(at)) == 0x80 && list[at + 6] == 0 && record != 0) more.Add((ReadInt64LittleEndian(list.AsSpan(at + 8)), record));
                at += len;
            }
            foreach (var (_, record) in more.OrderBy(m => m.Vcn))
            {
                long offset = record * recordSize;
                var run = runs.FirstOrDefault(r => offset / cluster >= r.Vcn && offset / cluster < r.Vcn + r.Count);
                if (run.Count == 0) throw new InvalidDataException("a fragment of the file table can't be found");
                Fill((run.Lcn + offset / cluster - run.Vcn) * cluster, cluster);
                var extension = new Span<byte>(buffer + offset % cluster, recordSize).ToArray();
                if (!Fixup(extension)) throw new InvalidDataException($"record {record} is damaged");
                foreach (var a in new Attributes(extension))
                    if (a.Type == 0x80 && a.NameLength == 0) AddRuns(runs, a.Bytes);
            }

            var table = new Table((int)(length / recordSize));
            long next = 0, total = length / cluster + (length % cluster == 0 ? 0 : 1);
            int number = 0;
            foreach (var (vcn, lcn, count) in runs.OrderBy(r => r.Vcn))
            {
                if (vcn != next) throw new InvalidDataException("the file table's fragments don't join up");
                next = vcn + count;
                for (long done = 0; done < count && vcn + done < total;)
                {
                    ct.ThrowIfCancellationRequested();
                    runGate?.Wait(ct);
                    int clusters = (int)Math.Min(Math.Min(count - done, total - vcn - done), ChunkBytes / cluster);
                    Fill((lcn + done) * cluster, clusters * cluster);
                    long end = Math.Min((long)clusters * cluster, length - (vcn + done) * cluster);
                    for (int at = 0; at < end; at += recordSize, number++)
                    {
                        var record = new Span<byte>(buffer + at, recordSize);
                        if (table.Add(number, record)) continue;
                        // caught half-written by a live volume: read it again
                        long sector = (lcn + done) * cluster + at / cluster * cluster;
                        int within = at % cluster;
                        bool ok = false;
                        var again = (byte*)NativeMemory.AlignedAlloc((nuint)cluster, 4096);
                        try
                        {
                            for (int attempt = 0; attempt < 3 && !ok; attempt++)
                            {
                                Thread.Sleep(20);
                                if (RandomAccess.Read(volume, new Span<byte>(again, cluster), sector) != cluster) break;
                                ok = table.Add(number, new Span<byte>(again + within, recordSize));
                            }
                        }
                        finally { NativeMemory.AlignedFree(again); }
                        if (!ok) throw new InvalidDataException($"record {number} is damaged");
                    }
                    done += clusters;
                    progress?.Report(new IndexProgress(root, table.Links, false));
                }
            }
            if (number != length / recordSize) throw new InvalidDataException($"only {number:N0} of {length / recordSize:N0} records found");
            return table;
        }
        finally { NativeMemory.AlignedFree(buffer); }
    }

    /// <summary>Puts back the two bytes NTFS swaps out at the end of each 512-byte stride; false when they don't match
    /// (a torn write).</summary>
    private static bool Fixup(Span<byte> record)
    {
        if (!record.StartsWith("FILE"u8)) return false;
        int at = ReadUInt16LittleEndian(record[4..]), count = ReadUInt16LittleEndian(record[6..]);
        if (count < 2 || at + count * 2 > record.Length || (count - 1) * 512 != record.Length) return false;
        for (int i = 1; i < count; i++)
        {
            int end = i * 512 - 2;
            if (record[end] != record[at] || record[end + 1] != record[at + 1]) return false;
            record[end] = record[at + i * 2]; record[end + 1] = record[at + i * 2 + 1];
        }
        return true;
    }

    /// <summary>Decodes a non-resident attribute's run list into (first cluster in the file, cluster on disk, clusters).</summary>
    private static void AddRuns(List<(long Vcn, long Lcn, long Count)> runs, ReadOnlySpan<byte> attribute)
    {
        long vcn = ReadInt64LittleEndian(attribute[16..]), lcn = 0;
        for (int at = ReadUInt16LittleEndian(attribute[32..]); at < attribute.Length && attribute[at] != 0;)
        {
            int countBytes = attribute[at] & 15, offsetBytes = attribute[at] >> 4;
            at++;
            if (countBytes is 0 or > 8 || offsetBytes is 0 or > 8) throw new InvalidDataException("unexpected run in the file table");
            long count = 0, offset = 0;
            for (int i = 0; i < countBytes; i++) count |= (long)attribute[at++] << (8 * i);
            for (int i = 0; i < offsetBytes; i++) offset |= (long)attribute[at++] << (8 * i);
            offset = offset << (64 - 8 * offsetBytes) >> (64 - 8 * offsetBytes);   // signed, from the previous run
            lcn += offset;
            if (count <= 0 || lcn <= 0) throw new InvalidDataException("unexpected run in the file table");
            runs.Add((vcn, lcn, count));
            vcn += count;
        }
    }

    /// <summary>The attributes of one record, each checked to lie inside it.</summary>
    private ref struct Attributes
    {
        private readonly ReadOnlySpan<byte> _record;
        private int _next;
        public Attribute Current { get; private set; }

        public Attributes(ReadOnlySpan<byte> record) { _record = record; _next = ReadUInt16LittleEndian(record[20..]); Current = default; }
        public readonly Attributes GetEnumerator() => this;

        public bool MoveNext()
        {
            if (_next + 4 > _record.Length || ReadUInt32LittleEndian(_record[_next..]) == uint.MaxValue) return false;
            int length = _next + 24 <= _record.Length ? ReadInt32LittleEndian(_record[(_next + 4)..]) : 0;
            if (length < 24 || length > _record.Length - _next) throw new InvalidDataException("unexpected attribute");
            Current = new Attribute(_record.Slice(_next, length));
            _next += length;
            return true;
        }
    }

    private readonly ref struct Attribute(ReadOnlySpan<byte> bytes)
    {
        public readonly ReadOnlySpan<byte> Bytes = bytes;
        public uint Type => ReadUInt32LittleEndian(Bytes);
        public bool NonResident => Bytes[8] != 0;
        public int NameLength => Bytes[9];
        public ReadOnlySpan<byte> Value => NonResident ? default : Bytes.Slice(ReadUInt16LittleEndian(Bytes[20..]), ReadInt32LittleEndian(Bytes[16..]));
    }

    // ------------------------------------------------------------------ what the records say

    internal struct Record
    {
        public long Created, Modified, Size;
        public uint Attributes, ReparseTag;
        public int FirstChild;   // link + 1
        public ushort Sequence;
        public bool InUse, Directory, Emitted;
    }

    internal struct Link
    {
        public int Record, Parent, Next, Name;   // Next: the parent's next child (link + 1); Name: place in the name pool
        public ushort ParentSequence;
        public byte Length;
    }

    /// <summary>Every record of one drive's table, then its tree. Temporary: a few dozen bytes a record.</summary>
    internal sealed class Table(int records)
    {
        private const int Bits = 16, Size = 1 << Bits;
        private readonly Record[] _records = new Record[records];
        private readonly List<Link[]> _links = new();
        private readonly List<char[]> _names = new();
        private int _nameUsed = Size;
        public int Links { get; private set; }

        private ref Link LinkAt(int i) => ref _links[i >> Bits][i & (Size - 1)];
        private ReadOnlySpan<char> NameOf(in Link l) => _names[l.Name >> Bits].AsSpan(l.Name & (Size - 1), l.Length);

        /// <summary>Takes in one record as it lies on disk (changes it: fixups). False when it is damaged.</summary>
        public bool Add(int number, Span<byte> data)
        {
            if (!data.StartsWith("FILE"u8)) return !data.StartsWith("BAAD"u8);   // never used
            if ((data[22] & 1) == 0) return true;                                  // deleted
            if (!Fixup(data)) return false;
            if (ReadUInt16LittleEndian(data[4..]) >= 48 && ReadUInt32LittleEndian(data[44..]) != (uint)number)
                throw new InvalidDataException($"record {number} says it is another one");

            // a record that overflowed: the extra ones point back to it
            long baseRef = ReadInt64LittleEndian(data[32..]) & 0xFFFF_FFFF_FFFF;
            int owner = baseRef == 0 ? number : checked((int)baseRef);
            if (owner >= _records.Length) return true;   // made since the table's length was read
            ref var r = ref _records[owner];
            if (baseRef == 0)
            {
                r.InUse = true;
                r.Sequence = ReadUInt16LittleEndian(data[16..]);
                r.Directory = (data[22] & 2) != 0;
            }

            foreach (var a in new Attributes(data))
            {
                var v = a.Value;
                switch (a.Type)
                {
                    case 0x10 when v.Length >= 36:   // standard information
                        r.Created = Ticks(ReadInt64LittleEndian(v));
                        r.Modified = Ticks(ReadInt64LittleEndian(v[8..]));
                        r.Attributes = ReadUInt32LittleEndian(v[32..]);
                        break;
                    case 0x30 when v.Length >= 66 && v.Length >= 66 + v[64] * 2 && v[65] != 2:   // a name; 2 = the DOS 8.3 one
                        AddLink(owner, v);
                        break;
                    case 0x80 when a.NameLength == 0:   // the file's contents; only its first piece knows the size
                        if (!a.NonResident) r.Size = v.Length;
                        else if (ReadInt64LittleEndian(a.Bytes[16..]) == 0) r.Size = ReadInt64LittleEndian(a.Bytes[48..]);
                        break;
                    case 0xC0 when v.Length >= 4:
                        r.ReparseTag = ReadUInt32LittleEndian(v);
                        break;
                    case 0xC0:
                        r.Attributes |= (uint)FileAttributes.ReparsePoint;
                        break;
                }
            }
            return true;
        }

        private void AddLink(int owner, ReadOnlySpan<byte> v)
        {
            int length = v[64];
            if (_nameUsed + length > Size) { _names.Add(new char[Size]); _nameUsed = 0; }
            MemoryMarshal.Cast<byte, char>(v.Slice(66, length * 2)).CopyTo(_names[^1].AsSpan(_nameUsed));
            if ((Links & (Size - 1)) == 0) _links.Add(new Link[Size]);
            long parent = ReadInt64LittleEndian(v);
            long number = parent & 0xFFFF_FFFF_FFFF;
            LinkAt(Links) = new Link { Record = owner, Parent = number < _records.Length ? (int)number : -1, ParentSequence = (ushort)(parent >>> 48),
                                       Name = (_names.Count - 1) << Bits | _nameUsed, Length = (byte)length };
            _nameUsed += length;
            Links++;
        }

        private static long Ticks(long fileTime) => fileTime is >= 0 and < 2_650_467_743_999_999_999 ? fileTime + 504_911_232_000_000_000 : 0;

        /// <summary>The attributes as a folder listing gives them.</summary>
        private static FileAttributes Seen(in Record r)
        {
            var a = (FileAttributes)(r.Attributes & 0x0FFB_FFFF);   // 0x40000 on disk marks extended attributes; listings don't show it
            if (r.ReparseTag != 0) a |= FileAttributes.ReparsePoint;
            // Windows hides these two kinds: a system file compressed by WOF, and a cloud provider's placeholder
            if (r.ReparseTag == 0x80000017) a &= ~(FileAttributes.ReparsePoint | FileAttributes.SparseFile);
            else if ((r.ReparseTag & 0xFFFF0FFF) == 0x9000001A) a &= ~FileAttributes.ReparsePoint;
            if (r.Directory) a |= FileAttributes.Directory;
            return a == 0 ? FileAttributes.Normal : a;
        }

        /// <summary>The tree from the root folder, folder by folder with names in order, as the crawler adds them (so a
        /// child's id is always above its parent's). Excluded folders and links are listed but not entered.</summary>
        public FileIndex ToIndex(string root, IReadOnlyList<string> excludes, CancellationToken ct, ManualResetEventSlim? runGate)
        {
            if (_records.Length <= RootRecord || !_records[RootRecord].InUse || !_records[RootRecord].Directory)
                throw new InvalidDataException("no root folder");
            int orphans = 0;
            for (int i = 0; i < Links; i++)
            {
                ref var l = ref LinkAt(i);
                if (!_records[l.Record].InUse || l.Record < FirstUserRecord) continue;
                if (l.Parent < 0 || !_records[l.Parent].InUse || !_records[l.Parent].Directory || _records[l.Parent].Sequence != l.ParentSequence) { orphans++; continue; }
                l.Next = _records[l.Parent].FirstChild;
                _records[l.Parent].FirstChild = i + 1;
            }
            // a few are normal on a drive in use (moved or deleted while being read); many mean we misread it
            if (orphans > 1000 + Links / 100) throw new InvalidDataException($"{orphans:N0} of {Links:N0} names have no folder");

            var index = new FileIndex(Links + 16);
            var queue = new Queue<(int Record, int Id, string Path)>();
            queue.Enqueue((RootRecord, index.AddRoot(root), root));
            var children = new List<int>();
            var byName = Comparer<int>.Create((x, y) => NameOf(in LinkAt(x)).CompareTo(NameOf(in LinkAt(y)), StringComparison.OrdinalIgnoreCase));
            long count = 0;
            while (queue.TryDequeue(out var folder))
            {
                children.Clear();
                for (int link = _records[folder.Record].FirstChild; link != 0; link = LinkAt(link - 1).Next) children.Add(link - 1);
                children.Sort(byName);
                foreach (int c in children)
                {
                    if ((++count & 0x3FF) == 0) { ct.ThrowIfCancellationRequested(); runGate?.Wait(ct); }
                    var l = LinkAt(c);
                    ref var r = ref _records[l.Record];
                    var name = NameOf(in l);
                    var attributes = Seen(in r);
                    bool isFolder = r.Directory;
                    int id = index.AppendRaw(name, folder.Id, isFolder ? 0 : r.Size, r.Modified, r.Created, attributes);
                    if (!isFolder) continue;
                    string path = Path.Join(folder.Path, name);
                    index.RegisterDirectory(path, id);
                    if (r.Emitted || (attributes & FileAttributes.ReparsePoint) != 0 || Excluded(path, name, excludes)) continue;
                    r.Emitted = true;   // entered once, whatever a damaged table says
                    queue.Enqueue((l.Record, id, path));
                }
            }
            return index;
        }

        private static bool Excluded(string path, ReadOnlySpan<char> name, IReadOnlyList<string> excludes)
        {
            foreach (var e in excludes)
                if (path.Equals(e, StringComparison.OrdinalIgnoreCase) || (!e.Contains('\\') && name.Equals(e, StringComparison.OrdinalIgnoreCase))) return true;
            return false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, int inSize, byte[] outBuf, int outSize, out int returned, IntPtr overlapped);
}
