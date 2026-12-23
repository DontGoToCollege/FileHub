using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace FileHub.Core.Shell;

/// <summary>
/// Writes a new .zip: files are read and packed on several threads (a big one in blocks of 1 MB) and written in their order;
/// entries of another zip are carried across byte for byte. Check then reads all of it back.
/// </summary>
internal sealed class ZipWriter : IDisposable
{
    internal const int Block = 1 << 20;
    private static readonly int Threads = Math.Clamp(Environment.ProcessorCount - 1, 1, 16);
    private static readonly UTF8Encoding Utf8 = new(false, true);
    /// <summary>What's packed already: stored as it is.</summary>
    private static readonly HashSet<string> Packed = new(("jpg jpeg jpe jfif png gif webp heic heif avif jxl mp4 m4v mkv webm mov avi wmv mpg mpeg m2ts mts 3gp mp3 m4a aac ogg opus wma flac ape " +
        "zip 7z rar gz tgz bz2 tbz2 xz txz zst lz4 br cab docx xlsx pptx odt ods odp epub jar apk msix appx nupkg whl cbz cbr").Split(' ').Select(e => "." + e), StringComparer.OrdinalIgnoreCase);

    private sealed class Made
    {
        public byte[] Name = Array.Empty<byte>();
        public ushort Flags, Method;
        public uint Crc, Dos, Attributes;
        public long Packed, Size, At, Written, Created;
        public ZipIndex.Entry? Old;          // carried across
        public byte[] Central = Array.Empty<byte>();
    }

    /// <summary>A stretch to check: unpacked (Packed bytes at At, giving Size bytes with this Crc), or compared with the old zip's bytes at OldAt.</summary>
    private readonly record struct Stretch(long At, long Packed, long Size, uint Crc, bool Deflated, bool Open, long OldAt, Made? Carried);

    private readonly FileJob _job;
    private readonly FileStream _out;
    private readonly List<Made> _made = new();
    private readonly List<Stretch> _check = new();
    private readonly bool _proven;
    private byte[] _list = Array.Empty<byte>();
    private bool _closed;

    public string Path { get; }
    /// <summary>Entries that were damaged in the old zip already.</summary>
    public List<string> Damaged { get; } = new();

    /// <param name="proven">it will take an old zip's place, or originals go once it's there: it's put on the disk itself and read back
    /// from there. A plain new zip harms nothing if it's lost, so it isn't (1 GB on a slow SSD: 50 s of waiting for 2 s of work).</param>
    public ZipWriter(FileJob job, string path, bool proven)
    {
        _job = job; Path = path; _proven = proven;
        _out = new FileStream(FastCopy.Long(path), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, Block);
    }

    /// <summary>A name for the file while it's written, beside where it goes.</summary>
    public static string PartBeside(string target) => System.IO.Path.GetDirectoryName(target)!.TrimEnd('\\') + "\\" + Guid.NewGuid().ToString("N")[..16] + Unzip.PartExt;

    // ------------------------------------------------------------------ headers

    private static Made Entry(string name, Found f)
    {
        var m = new Made { Dos = Dos(f.Written), Attributes = (uint)f.Attributes & 0x37, Written = f.Written.ToFileTimeUtc(), Created = f.Created.ToFileTimeUtc() };
        Rename(m, name);
        return m;
    }

    private static void Rename(Made m, string name)
    {
        try { m.Name = Utf8.GetBytes(name); } catch (EncoderFallbackException) { throw new InvalidDataException("its name can't be written in a zip"); }
        if (m.Name.Length > ushort.MaxValue) throw new InvalidDataException("its name is too long for a zip");
        if (!Ascii.IsValid(name)) m.Flags |= 0x800;
    }

    /// <summary>The time in a zip's own form: local, in steps of 2 seconds. (The exact one goes beside it, as 7-Zip does.)</summary>
    private static uint Dos(DateTime utc)
    {
        var t = utc.ToLocalTime();
        if (t.Year < 1980) return 1 << 21 | 1 << 16;
        if (t.Year > 2107) t = new DateTime(2107, 12, 31, 23, 59, 58);
        return (uint)((t.Year - 1980) << 25 | t.Month << 21 | t.Day << 16 | t.Hour << 11 | t.Minute << 5 | t.Second / 2);
    }

    private static uint Low(long n) => n >= uint.MaxValue ? uint.MaxValue : (uint)n;

    private static byte[] Bytes(Action<BinaryWriter> write)
    {
        var m = new MemoryStream();
        write(new BinaryWriter(m));
        return m.ToArray();
    }

    /// <param name="big">room for sizes over 4 GB</param>
    private static byte[] Local(Made m, bool big) => Bytes(w =>
    {
        w.Write(0x04034b50); w.Write((ushort)(big ? 45 : 20)); w.Write(m.Flags); w.Write(m.Method); w.Write(m.Dos); w.Write(m.Crc);
        w.Write(big ? uint.MaxValue : (uint)m.Packed); w.Write(big ? uint.MaxValue : (uint)m.Size);
        w.Write((ushort)m.Name.Length); w.Write((ushort)(big ? 20 : 0)); w.Write(m.Name);
        if (big) { w.Write((ushort)1); w.Write((ushort)16); w.Write(m.Size); w.Write(m.Packed); }
    });

    private static byte[] Central(Made m)
    {
        if (m.Old != null) return Carried(m, m.Old.Central);
        bool size = m.Size >= uint.MaxValue, packed = m.Packed >= uint.MaxValue, at = m.At >= uint.MaxValue;
        int wide = 8 * ((size ? 1 : 0) + (packed ? 1 : 0) + (at ? 1 : 0));
        return Bytes(w =>
        {
            w.Write(0x02014b50); w.Write((ushort)(wide > 0 ? 45 : 20)); w.Write((ushort)(wide > 0 ? 45 : 20)); w.Write(m.Flags); w.Write(m.Method); w.Write(m.Dos); w.Write(m.Crc);
            w.Write(Low(m.Packed)); w.Write(Low(m.Size)); w.Write((ushort)m.Name.Length); w.Write((ushort)((wide > 0 ? 4 + wide : 0) + 36)); w.Write((ushort)0);
            w.Write((ushort)0); w.Write((ushort)0); w.Write(m.Attributes); w.Write(Low(m.At)); w.Write(m.Name);
            if (wide > 0) { w.Write((ushort)1); w.Write((ushort)wide); if (size) w.Write(m.Size); if (packed) w.Write(m.Packed); if (at) w.Write(m.At); }
            w.Write((ushort)10); w.Write((ushort)32); w.Write(0); w.Write((ushort)1); w.Write((ushort)24); w.Write(m.Written); w.Write(m.Written); w.Write(m.Created);   // NTFS times
        });
    }

    /// <summary>A carried entry's record: as it was, but for where it is now and perhaps its name.</summary>
    private static byte[] Carried(Made m, byte[] c)
    {
        int n = ZipIndex.U16(c, 28), extra = ZipIndex.U16(c, 30);
        var (z, zLen) = ZipIndex.Zip64(c);
        bool size = ZipIndex.U32(c, 24) == uint.MaxValue && zLen > 0, packed = ZipIndex.U32(c, 20) == uint.MaxValue && zLen > 0, at = m.At >= uint.MaxValue;
        int wide = 8 * ((size ? 1 : 0) + (packed ? 1 : 0) + (at ? 1 : 0));
        var others = c.AsSpan(46 + n, extra).ToArray();
        if (zLen > 0) others = others[..(z - 46 - n)].Concat(others[(z - 46 - n + zLen)..]).ToArray();
        int newExtra = others.Length + (wide > 0 ? 4 + wide : 0);
        if (newExtra > ushort.MaxValue) throw new InvalidDataException("the zip has more extra data than FileHub can carry across");
        return Bytes(w =>
        {
            w.Write(c, 0, 6);
            w.Write(at ? Math.Max((ushort)45, ZipIndex.U16(c, 6)) : ZipIndex.U16(c, 6));
            w.Write(m.Flags); w.Write(c, 10, 18);
            w.Write((ushort)m.Name.Length); w.Write((ushort)newExtra); w.Write(c, 32, 2); w.Write((ushort)0); w.Write(c, 36, 6); w.Write(Low(m.At)); w.Write(m.Name);
            if (wide > 0) { w.Write((ushort)1); w.Write((ushort)wide); if (size) w.Write(m.Size); if (packed) w.Write(m.Packed); if (at) w.Write(m.At); }
            w.Write(others); w.Write(c, 46 + n + extra, c.Length - 46 - n - extra);
        });
    }

    // ------------------------------------------------------------------ entries

    public void AddFolder(string name, Found f)
    {
        var m = Entry(name + "/", f);
        m.Attributes |= 0x10;
        m.At = _out.Position;
        _out.Write(Local(m, false));
        _made.Add(m);
    }

    /// <summary>Entries of another zip, in its order. Renamed: the new name's bytes, null for the same one; Unicode: they're UTF-8.</summary>
    public void Carry(SafeFileHandle old, IReadOnlyList<(ZipIndex.Entry Entry, byte[]? Renamed, bool Unicode)> entries)
    {
        var buffer = new byte[Block];
        long from = 0, to = 0;   // neighbours go in one piece
        void Out()
        {
            if (to == from) return;
            long at = _out.Position;
            for (long p = from; p < to;)
            {
                _job.Step();
                int n = RandomAccess.Read(old, buffer.AsSpan(0, (int)Math.Min(buffer.Length, to - p)), p);
                if (n == 0) throw new EndOfStreamException("the zip is cut off");
                _out.Write(buffer, 0, n);
                p += n; _job.Add(n);
            }
            for (long p = from; p < to; p += 4 * Block) _check.Add(new(at + p - from, Math.Min(4 * Block, to - p), 0, 0, false, false, p, null));
            from = to = 0;
        }
        foreach (var (e, renamed, unicode) in entries)
        {
            var m = new Made { Old = e, Name = renamed ?? e.NameBytes, Flags = e.Flags, Method = e.Method, Crc = e.Crc, Packed = e.Packed, Size = e.Size };
            if (renamed != null)
            {
                Out();
                var l = ZipIndex.ReadAt(old, e.At, e.DataAt - e.At);
                int n = ZipIndex.U16(l, 26);
                if (unicode) m.Flags |= 0x800;
                BinaryPrimitives.WriteUInt16LittleEndian(l.AsSpan(6), (ushort)(ZipIndex.U16(l, 6) | m.Flags & 0x800));
                BinaryPrimitives.WriteUInt16LittleEndian(l.AsSpan(26), (ushort)renamed.Length);
                m.At = _out.Position;
                _out.Write(l, 0, 30); _out.Write(renamed); _out.Write(l, 30 + n, l.Length - 30 - n);
                (from, to) = (e.DataAt, e.End);
            }
            else
            {
                if (e.At != to) { Out(); from = e.At; }
                to = e.End;
                m.At = _out.Position + (e.At - from);
            }
            if (e.Method is 0 or 8 && !e.Encrypted) _check.Add(new(e.DataAt, e.Packed, e.Size, e.Crc, e.Method == 8, false, 0, m));
            _made.Add(m);
        }
        Out();
    }

    private sealed class Big { public SafeFileHandle? File; public Found Is; public int Left; public volatile bool Dull; }

    /// <summary>A small file, or one block of a big one, on its way from the reader to the writer.</summary>
    private sealed class Piece
    {
        public required ZipSource Source;
        public Big? Big;
        public long At;
        public int Length;
        public bool First = true, Last = true;
        public readonly ManualResetEventSlim Ready = new(false);
        public MemoryStream? Data;
        public uint Crc;
        public ushort Method;
        public string? Error;       // the file can't go in
        public Exception? Broken;   // the whole job stops
    }

    private static SafeFileHandle OpenToRead(string path)   // shared for reading only: nobody can change it while it's read
        => File.OpenHandle(FastCopy.Long(path), FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.SequentialScan);

    /// <summary>What an open file is now: its size can't change any more while it's open.</summary>
    private static Found Now(SafeFileHandle h, Found was) => was with { Size = RandomAccess.GetLength(h), Written = File.GetLastWriteTimeUtc(h) };

    internal static string Why(Exception ex) => (ex.HResult & 0xFFFF) is 32 or 33 ? "It's in use by another program." : ex is UnauthorizedAccessException ? "Windows refused access." : CropFiles.Why(ex);

    /// <summary>Reads, packs and writes files. One that can't be read gets its Error and is left out of the zip.</summary>
    public void AddFiles(IReadOnlyList<ZipSource> files, Action<ZipSource>? added = null)
    {
        if (files.Count == 0) return;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_job.Token);
        using var reads = new SemaphoreSlim(FileJob.FilesAtOnce(files.Select(f => f.Top.From).Distinct().Take(1000)));
        using var todo = new BlockingCollection<Piece>(Threads * 4);
        using var ordered = new BlockingCollection<Piece>(Threads * 8);
        var spare = new ConcurrentBag<MemoryStream>();
        var bigs = new ConcurrentBag<Big>();
        Exception? broken = null;

        void Lay()   // cuts the files into pieces, in order
        {
            try
            {
                foreach (var f in files)
                {
                    if (f.Is.Size <= Block) { Put(new Piece { Source = f }); continue; }
                    var big = new Big();
                    bigs.Add(big);
                    try { big.File = OpenToRead(f.From); big.Is = Now(big.File, f.Is); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Put(new Piece { Source = f, Error = Why(ex) }); continue; }
                    int n = big.Left = (int)Math.Max(1, (big.Is.Size + Block - 1) / Block);
                    for (int i = 0; i < n; i++)
                        Put(new Piece { Source = f, Big = big, At = (long)i * Block, Length = (int)Math.Min(Block, big.Is.Size - (long)i * Block), First = i == 0, Last = i == n - 1 });
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { broken = ex; stop.Cancel(); }
            finally { todo.CompleteAdding(); ordered.CompleteAdding(); }
        }
        void Put(Piece p)
        {
            if (p.Error != null) p.Ready.Set();
            ordered.Add(p, stop.Token);
            if (p.Error == null) todo.Add(p, stop.Token);
        }
        void Pack()
        {
            var raw = new byte[Block];
            try
            {
                foreach (var p in todo.GetConsumingEnumerable(stop.Token))
                {
                    try { _job.Step(); PackOne(p, raw, reads, stop.Token, spare); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { p.Error = Why(ex); }
                    catch (Exception ex) { p.Broken = ex; }
                    finally { if (p.Big is { } b && Interlocked.Decrement(ref b.Left) == 0) b.File?.Dispose(); p.Ready.Set(); }
                }
            }
            catch (OperationCanceledException) { }
        }

        var others = Enumerable.Range(0, Threads + 1).Select(i => new Thread(i == 0 ? Lay : Pack) { IsBackground = true, Name = "Zip " + i, Priority = ThreadPriority.BelowNormal }).ToList();
        others.ForEach(t => t.Start());
        try
        {
            Made? m = null; long start = 0; bool wide = false;
            foreach (var p in ordered.GetConsumingEnumerable(stop.Token))
            {
                p.Ready.Wait(stop.Token);
                if (p.Broken != null) throw p.Broken;
                _job.Step();
                _job.Current = p.Source.From;
                if (p.First)
                {
                    start = _out.Position;
                    m = null;
                    if (p.Error == null)
                        try
                        {
                            m = Entry(p.Source.Name, p.Source.Is = p.Big?.Is ?? p.Source.Is);
                            m.At = start; m.Method = p.Method;
                            wide = p.Source.Is.Size > 0xF0000000;
                            if (p.Last) { m.Crc = p.Crc; m.Size = p.Length; m.Packed = p.Data!.Length; }
                            _out.Write(Local(m, wide));
                        }
                        catch (InvalidDataException ex) { p.Error = ex.Message; }
                }
                if (p.Error != null)
                {
                    p.Source.Error ??= p.Error;
                    if (m != null || p.First)   // out with the half of it that's written
                    {
                        m = null;
                        _out.Position = start; _out.SetLength(start);
                        while (_check.Count > 0 && _check[^1].Carried == null && _check[^1].OldAt < 0 && _check[^1].At >= start) _check.RemoveAt(_check.Count - 1);
                    }
                }
                if (m != null && p.Error == null)
                {
                    _check.Add(new(_out.Position, p.Data!.Length, p.Length, p.Crc, p.Method == 8, !p.Last, -1, null));
                    _out.Write(p.Data.GetBuffer(), 0, (int)p.Data.Length);
                    if (!(p.First && p.Last)) { m.Crc = p.First ? p.Crc : Join(m.Crc, p.Crc, p.Length); m.Size += p.Length; m.Packed += p.Data.Length; }
                    if (p.Last)
                    {
                        if (!p.First)
                        {
                            long end = _out.Position;
                            _out.Position = start; _out.Write(Local(m, wide)); _out.Position = end;
                        }
                        _made.Add(m);
                        p.Source.Done = true;
                        added?.Invoke(p.Source);
                    }
                }
                if (p.Data != null) { spare.Add(p.Data); p.Data = null; }
                _job.Add(p.Length, p.Last ? 1 : 0);
            }
            if (broken != null) throw broken;
            _job.Step();   // cancelled before the first piece: the loop just ended
        }
        catch (OperationCanceledException) when (broken != null) { throw broken; }
        finally
        {
            stop.Cancel();
            others.ForEach(t => t.Join());
            foreach (var b in bigs) b.File?.Dispose();
        }
    }

    private static void PackOne(Piece p, byte[] raw, SemaphoreSlim reads, CancellationToken stop, ConcurrentBag<MemoryStream> spare)
    {
        reads.Wait(stop);
        try
        {
            if (p.Big != null) Fill(p.Big.File!, raw.AsSpan(0, p.Length), p.At);
            else
            {
                using var h = OpenToRead(p.Source.From);
                var now = Now(h, p.Source.Is);
                if (now.Size > Block) throw new IOException("It changed meanwhile.");
                p.Source.Is = now;
                p.Length = (int)now.Size;
                Fill(h, raw.AsSpan(0, p.Length), 0);
            }
        }
        finally { reads.Release(); }
        var bytes = raw.AsSpan(0, p.Length);
        p.Crc = CropMetadata.Crc(bytes);
        var data = p.Data = spare.TryTake(out var s) ? s : new MemoryStream();
        data.SetLength(0);
        if (p.Length > 0 && !Packed.Contains(System.IO.Path.GetExtension(p.Source.From)))
        {
            // a big file whose last block didn't shrink: a look at the middle of this one says whether to try
            bool dull = p.Big?.Dull == true && !Shrinks(bytes.Slice(bytes.Length / 2, Math.Min(bytes.Length / 2, 1 << 15)));
            using (var z = new DeflateStream(data, dull ? CompressionLevel.NoCompression : CompressionLevel.Optimal, leaveOpen: true))
            {
                z.Write(bytes);
                if (!p.Last) { z.Flush(); int whole = (int)data.Length; z.Dispose(); data.SetLength(whole); }   // without its end mark: the next block goes on from here
            }
            // only then can the next block follow it, and the check unpack each by itself
            if (!p.Last && !data.GetBuffer().AsSpan(0, (int)data.Length).EndsWith((ReadOnlySpan<byte>)[0, 0, 0xFF, 0xFF])) throw new InvalidOperationException("Deflate didn't end its block");
            if (p.Big != null && !dull) p.Big.Dull = data.Length > p.Length / 100 * 97;
            p.Method = 8;
            if (p.Big != null || data.Length < p.Length) return;
            data.SetLength(0);
        }
        p.Method = 0;
        data.Write(bytes);
    }

    private static bool Shrinks(ReadOnlySpan<byte> bytes)
    {
        using var z = new MemoryStream();
        using (var d = new DeflateStream(z, CompressionLevel.Fastest, leaveOpen: true)) d.Write(bytes);
        return z.Length < bytes.Length / 100 * 97;
    }

    private static void Fill(SafeFileHandle h, Span<byte> to, long at)
    {
        for (int got = 0, n; got < to.Length; got += n) if ((n = RandomAccess.Read(h, to[got..], at + got)) == 0) throw new IOException("It changed meanwhile.");
    }

    // ------------------------------------------------------------------ the end, and the check

    /// <summary>Writes the list and closes the file.</summary>
    public void Finish(byte[]? comment = null)
    {
        long at = _out.Position;
        var list = new MemoryStream();
        foreach (var m in _made) list.Write(m.Central = Central(m));
        _list = list.ToArray();
        _out.Write(_list);
        long end = _out.Position;
        bool wide = _made.Count >= ushort.MaxValue || at >= uint.MaxValue;
        _out.Write(Bytes(w =>
        {
            if (wide)
            {
                w.Write(0x06064b50); w.Write(44L); w.Write((ushort)45); w.Write((ushort)45); w.Write(0); w.Write(0); w.Write((long)_made.Count); w.Write((long)_made.Count); w.Write((long)_list.Length); w.Write(at);
                w.Write(0x07064b50); w.Write(0); w.Write(end); w.Write(1);
            }
            ushort n = (ushort)Math.Min(_made.Count, ushort.MaxValue);
            w.Write(0x06054b50); w.Write(0); w.Write(n); w.Write(n); w.Write((uint)_list.Length); w.Write(Low(at)); w.Write((ushort)(comment?.Length ?? 0)); w.Write(comment ?? Array.Empty<byte>());
        }));
        Close();
        if (_proven && FastCopy.Patiently(() => DiskFlush.Out(Path, full: true)) is var e and not 0) throw new IOException("the new zip couldn't be written out to the disk: " + FastCopy.Say(e));
    }

    /// <summary>Reads the file back (past Windows' cache when it has to be proven): its list is the one planned, .NET reads the same, and every entry unpacks to its
    /// check value or is byte for byte the old zip's. Throws when not.</summary>
    public void Check(SafeFileHandle? old = null)
    {
        using (var h = File.OpenHandle(FastCopy.Long(Path), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var x = ZipIndex.Read(h);
            x.Locate(h);
            if (!x.List.AsSpan().SequenceEqual(_list) || x.Entries.Count != _made.Count) throw Wrong();
            for (int i = 0; i < _made.Count; i++)
            {
                var (a, m) = (x.Entries[i], _made[i]);
                if (!a.NameBytes.AsSpan().SequenceEqual(m.Name) || a.Flags != m.Flags || a.Method != m.Method || a.Crc != m.Crc || a.Packed != m.Packed || a.Size != m.Size || a.At != m.At
                    || !ZipIndex.ReadAt(h, a.At + 30, m.Name.Length).AsSpan().SequenceEqual(m.Old == null || m.Name != m.Old.NameBytes ? m.Name : ZipIndex.ReadAt(old!, m.Old.At + 30, m.Name.Length))) throw Wrong();
            }
        }
        using (var z = ZipFile.OpenRead(FastCopy.Long(Path)))
            if (z.Entries.Count != _made.Count || z.Entries.Where((e, i) => e.Length != _made[i].Size || e.CompressedLength != _made[i].Packed || e.Crc32 != _made[i].Crc).Any()) throw Wrong();

        // small ones in lots of 1 MB, so each thread reads its own part of the file
        var lots = new List<(int From, int To)>();
        long sum = 0;
        for (int i = 0, from = 0; i < _check.Count; i++)
            if ((sum += _check[i].Packed) >= Block || i == _check.Count - 1) { lots.Add((from, i + 1)); from = i + 1; sum = 0; }
        using var disk = File.OpenHandle(FastCopy.Long(Path), FileMode.Open, FileAccess.Read, FileShare.Read, _proven ? (FileOptions)0x20000000 /* FILE_FLAG_NO_BUFFERING: from the disk, not the cache */ : FileOptions.None);
        int next = -1;
        Exception? failed = null;
        void Work()
        {
            using var fresh = new DiskWindow(disk);
            using var before = old == null ? null : new DiskWindow(old);
            byte[] a = new byte[1 << 16], b = new byte[1 << 16];
            try
            {
                for (int i; Volatile.Read(ref failed) == null && (i = Interlocked.Increment(ref next)) < lots.Count;)
                    foreach (var s in _check[lots[i].From..lots[i].To])
                    {
                        _job.Step();
                        if (s.Carried != null)   // its bytes are compared with the old ones elsewhere in the list; this says whether they were any good
                        {
                            if (!Unpacks(before!, s, a)) lock (Damaged) Damaged.Add(s.Carried.Old!.Name);
                        }
                        else if (s.OldAt >= 0) { if (!Same(fresh.Set(s.At, s.Packed), before!.Set(s.OldAt, s.Packed), a, b)) throw Wrong(); _job.Add(s.Packed); }
                        else if (!Unpacks(fresh, s, a)) throw Wrong();
                        else _job.Add(s.Size);
                    }
            }
            catch (Exception ex) { Interlocked.CompareExchange(ref failed, ex, null); }
        }
        int threads = _proven ? FileJob.FilesAtOnce(new[] { Path }) : Threads;
        var others = Enumerable.Range(1, Math.Max(0, Math.Min(lots.Count, threads) - 1)).Select(i => new Thread(Work) { IsBackground = true, Name = "Zip check " + i }).ToList();
        others.ForEach(t => t.Start());
        Work();
        others.ForEach(t => t.Join());
        if (failed is OperationCanceledException) throw new OperationCanceledException();
        if (failed != null) throw failed is InvalidDataException ? failed : new IOException("the new zip couldn't be read back: " + failed.Message, failed);
        _job.Step();
    }

    private static InvalidDataException Wrong() => new("the new zip didn't read back as it was written, so it wasn't used");

    private bool Unpacks(DiskWindow from, Stretch s, byte[] buffer)
    {
        from.Set(s.At, s.Packed, s.Open && s.Deflated);
        using var z = s.Deflated ? new DeflateStream(from, CompressionMode.Decompress, leaveOpen: true) : null;
        Stream data = z != null ? z : from;
        uint crc = 0; long size = 0;
        try
        {
            for (int n; (n = data.Read(buffer, 0, buffer.Length)) > 0;)
            {
                _job.Step();
                crc = CropMetadata.Crc(buffer.AsSpan(0, n), crc);
                if ((size += n) > s.Size) return false;
            }
        }
        catch (InvalidDataException) { return false; }
        return size == s.Size && crc == s.Crc;
    }

    private bool Same(DiskWindow x, DiskWindow y, byte[] a, byte[] b)
    {
        while (true)
        {
            _job.Step();
            int n = x.ReadAtLeast(a, a.Length, throwOnEndOfStream: false), k = y.ReadAtLeast(b, b.Length, throwOnEndOfStream: false);
            if (n != k || !a.AsSpan(0, n).SequenceEqual(b.AsSpan(0, n))) return false;
            if (n < a.Length) return true;
        }
    }

    private void Close() { if (_closed) return; _closed = true; _out.Dispose(); }

    /// <summary>Lets go of the file; Drop also deletes it.</summary>
    public void Dispose() { try { Close(); } catch (IOException) { } }   // a full disk: what's still in the buffer can't be written
    public void Drop() { Dispose(); CropFiles.Drop(FastCopy.Long(Path)); }

    // ------------------------------------------------------------------ CRC-32 of two stretches from the CRCs of each (zlib's crc32_combine)

    private static uint Times(uint a, uint b)
    {
        uint p = 0;
        for (uint m = 1u << 31; ; m >>= 1)
        {
            if ((a & m) != 0) { p ^= b; if ((a & (m - 1)) == 0) return p; }
            b = (b & 1) != 0 ? b >> 1 ^ 0xEDB88320 : b >> 1;
        }
    }

    internal static uint Join(uint first, uint second, long secondLength)
    {
        uint shift = 1u << 31, x = 1u << 23;   // 1, and x to the 8th: one byte
        for (long n = secondLength; n > 0; n >>= 1, x = Times(x, x)) if ((n & 1) != 0) shift = Times(x, shift);
        return Times(shift, first) ^ second;
    }
}
