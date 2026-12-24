using System.Collections.Concurrent;
using System.IO;
using FileHub.Core.Search;

namespace FileHub.Core.Shell;

/// <summary>
/// "Convert to": one run for the whole selection, several pictures or sounds at once, one video at a time. Each new file is written under a temporary name beside
/// the original, checked, then given its name; a taken name gets a number. The originals are only ever read, and nothing is ever replaced.
/// </summary>
internal static class Converter
{
    /// <param name="Made">the new files, in the originals' order</param>
    /// <param name="Left">"file: why" for each that wasn't converted</param>
    /// <param name="Notes">"file: what's good to know"</param>
    /// <param name="Cancelled">what's made by then stays</param>
    public sealed record Result(List<string> Made, List<string> Left, List<string> Notes, bool Cancelled);

    /// <param name="stage">called at planned, recorded, working (each step FFmpeg reports), written (each file) and placed (each): the headless command's stop</param>
    public static Result Run(FileJob job, IReadOnlyList<string> paths, ConvertPlan.Format format, Action<string>? stage = null, string? recordDir = null)
    {
        // what already is that format isn't touched, and isn't worth a word
        var todo = paths.Distinct(StringComparer.OrdinalIgnoreCase).Where(p => !ConvertPlan.Is(FileTypes.ExtensionOf(p), format))
            .Select(p => (From: p, To: ConvertPlan.Target(p, format.Ext), Size: FastCopy.SafeStat(p)?.Size ?? 0)).ToList();
        var parts = todo.Select(t => ZipWriter.PartBeside(t.To)).ToList();
        job.TotalItems = todo.Count; job.TotalBytes = todo.Sum(t => Math.Max(1, t.Size));
        stage?.Invoke("planned");

        var made = new string?[todo.Count]; var left = new string?[todo.Count]; var notes = new string?[todo.Count];
        var full = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);   // drives with no room: the rest isn't tried
        int atOnce = FileJob.FilesAtOnce(todo.Select(t => t.From).Take(1000));
        int lanes = todo.Any(t => ConvertPlan.KindOf(FileTypes.ExtensionOf(t.From)) == "video") ? 1 : format.Kind == "audio" ? Math.Min(4, atOnce) : Math.Clamp(Environment.ProcessorCount - 1, 1, 8);
        using var disk = new SemaphoreSlim(atOnce);
        var record = FileRecord.Start(recordDir ?? FileRecord.Dir, Guid.NewGuid().ToString("N")[..8], false, todo.Select((t, i) => (t.From, t.To, (string?)parts[i], false)));
        try
        {
            stage?.Invoke("recorded");
            Parallel.For(0, todo.Count, new ParallelOptions { MaxDegreeOfParallelism = lanes }, (i, loop) =>
            {
                var (from, to, size) = todo[i];
                string part = parts[i], drive = Path.GetPathRoot(to) ?? "";
                long told = 0;
                void Done(double share) { stage?.Invoke("working"); if ((long)(share * size) is var now && now > told) { job.Add(now - told); told = now; } }
                CropFiles.Hide(part);
                var priority = Thread.CurrentThread.Priority;
                Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;   // the window comes first, as with a crop
                try
                {
                    job.Step();
                    if (full.ContainsKey(drive)) throw new IOException("", unchecked((int)0x80070070));
                    job.Current = from;
                    var was = FastCopy.Stat(from) ?? throw new FileNotFoundException();
                    notes[i] = format.Kind == "picture" ? ConvertPicture.Write(job, from, format.Ext, part, disk) : ConvertMedia.Write(job, from, format.Ext, part, Done);
                    stage?.Invoke("written");
                    if (FastCopy.Stat(from) is not { } now || now.Size != was.Size || now.Written != was.Written) throw new IOException("It changed while it was being read, so what came of it wasn't kept.");
                    made[i] = ZipMake.Place(job, part, to);
                    record.Done(i);
                    stage?.Invoke("placed");
                }
                catch (Exception) when (job.Token.IsCancellationRequested) { loop.Stop(); }
                catch (Exception ex)
                {
                    string why = ex is OutOfMemoryException ? "It's too big for this PC's memory." : ZipWriter.Why(ex);
                    if (why == CropFiles.Why(new IOException("", unchecked((int)0x80070070)))) full[drive] = true;
                    left[i] = $"{Path.GetFileName(from)}: {why}";
                    Platform.Log.Warn($"Convert to {format.Name}: {from}: {why}{(ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException ? "" : "\r\n" + ex)}");
                }
                finally
                {
                    CropFiles.Drop(part);
                    Thread.CurrentThread.Priority = priority;
                    if (!job.Token.IsCancellationRequested) job.Add(Math.Max(1, size) - told, 1);
                }
            });
        }
        finally { if (job.Token.IsCancellationRequested && App.WindowsClosing) record.Dispose(); else record.End(); }   // Windows is shutting down: the next start says what happened
        bool cancelled = job.Token.IsCancellationRequested && made.Zip(left).Any(x => x.First == null && x.Second == null);
        if (cancelled) for (int i = 0; i < todo.Count; i++) if (made[i] == null) left[i] ??= Path.GetFileName(todo[i].From) + ": cancelled";
        return new(made.OfType<string>().ToList(), left.OfType<string>().ToList(),
            notes.Select((n, i) => n != null && made[i] != null ? $"{Path.GetFileName(todo[i].From)}: {n}." : null).OfType<string>().ToList(), cancelled);
    }
}
