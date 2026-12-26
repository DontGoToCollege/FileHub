using System.IO;
using System.IO.Compression;

namespace FileHub.Core.Shell;

/// <summary>Unpacking a .zip's protected files: 7-Zip unpacks them in one run, FileHub writes them as it does the others, and none gets its name before it's known to be right.</summary>
public static partial class Unzip
{
    /// <summary>Unpacks protected entries to exactly these new places (their folders exist); throws when one doesn't come out.</summary>
    internal static void Locked(string zip, IReadOnlyList<(int Index, string To)> files, Func<bool, string?>? ask) => FileJob.Run("Extracting " + Path.GetFileName(zip), files.Select(f => f.To).Take(1).Append(zip), job =>
    {
        using var archive = ZipFile.OpenRead(zip);
        var items = files.Select(f => new Item(f.Index, archive.Entries[f.Index].FullName, f.To, archive.Entries[f.Index].Length)).ToList();
        string password = Password(job, zip, archive, items, ask);
        (job.TotalItems, job.TotalBytes) = (items.Count, items.Sum(i => i.Size));
        var problems = new List<string>();
        Locked(job, zip, archive, items, password, (_, _) => { }, problems);
        return problems.Count == 0 ? true : throw new IOException(problems[0]);
    });

    private static string Password(FileJob job, string zip, ZipArchive archive, List<Item> locked, Func<bool, string?>? ask)
        => ZipPassword.For(zip, locked.Select(f => archive.Entries[f.Index]).ToList(), ask == null ? null : wrong => job.Ask(() => ask(wrong)));

    private static void Locked(FileJob job, string zip, ZipArchive archive, List<Item> files, string password, Action<Item, DateTime> made, List<string> problems)
    {
        var buffer = new byte[256 * 1024];
        Go(files.OrderBy(f => f.Index).ToList());

        void Go(List<Item> some)
        {
            if (some.Count == 0) return;
            var left = Batch(some);
            if (left.Count > 0 && some.Count == 1) { problems.Add($"{some[0].Name}: it's damaged, or it has another password"); job.Add(some[0].Size, 1); ZipPassword.Forget(zip); return; }
            // one bad file spoils what comes after it in the run, so the rest is tried again in halves
            Go(left.Take((left.Count + 1) / 2).ToList());
            Go(left.Skip((left.Count + 1) / 2).ToList());
        }

        // gives back what isn't known to be right, of which nothing stays
        List<Item> Batch(List<Item> some)
        {
            var held = new List<(Item File, string Part)>();   // AES files carry no checksum of their own: only 7-Zip can say they're right, at the end
            using var run = new ZipPassword.Unpacking(zip, some.Select(f => archive.Entries[f.Index]), password);
            try
            {
                int k = 0;
                for (bool whole = true; k < some.Count && whole; k++)
                {
                    var f = some[k]; var e = archive.Entries[f.Index];
                    job.Step();
                    job.Current = f.Name;
                    long told = 0;
                    using var from = new Stretch(run.Output, f.Size);
                    try { if (WriteOne(job, e, f.To, buffer, ref told, from) is { } part) held.Add((f, part)); else { made(f, e.LastWriteTime.DateTime); job.Add(0, 1); } }
                    catch (InvalidDataException) { job.Add(-told); break; }
                    catch (Exception ex) when (ex is not OperationCanceledException && !DiskFull(ex))   // it can't be written there: past it
                    {
                        problems.Add($"{f.Name}: {CropFiles.Why(ex)}");
                        while ((whole = from.Left == 0) == false && from.Read(buffer) > 0) job.Step();
                        job.Add(f.Size - told, 1);
                    }
                }
                var left = some.Skip(k).ToList();
                if (left.Count == 0 && run.Sound())
                    while (held.Count > 0)
                    {
                        var (f, part) = held[^1];
                        try { Name(part, f.To); made(f, archive.Entries[f.Index].LastWriteTime.DateTime); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CropFiles.Drop(part); problems.Add($"{f.Name}: {CropFiles.Why(ex)}"); }
                        job.Add(0, 1);
                        held.RemoveAt(held.Count - 1);
                    }
                foreach (var (f, _) in held) job.Add(-f.Size);
                return held.Select(h => h.File).Concat(left).OrderBy(f => f.Index).ToList();
            }
            finally { foreach (var (_, part) in held) CropFiles.Drop(part); }
        }
    }

    /// <summary>The next so many bytes of a stream, which stays open.</summary>
    private sealed class Stretch(Stream from, long length) : Stream
    {
        public long Left { get; private set; } = length;
        public override int Read(Span<byte> to)
        {
            int n = from.Read(to[..(int)Math.Min(to.Length, Left)]);
            Left -= n;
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
    }
}
