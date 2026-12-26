using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>
/// "Compress to": makes a new .zip (FileHub's own ZipWriter) or .7z (7-Zip from the library). It's written under a temporary name,
/// checked, then given its name; a taken name gets a number, nothing is ever replaced.
/// </summary>
internal static partial class ZipMake
{
    /// <param name="Path">the archive, null when the user didn't want it without the files that couldn't be read</param>
    /// <param name="Left">"file: why" for each that isn't in it</param>
    /// <param name="Links">links and junctions, which aren't followed</param>
    public sealed record Result(string? Path, int Files, List<string> Left, List<string> Links);

    /// <summary>The archive's name without its extension: the one item's, or its folder's for several.</summary>
    public static string NameFor(IReadOnlyList<string> items, bool folder)
    {
        string first = items[0].TrimEnd('\\'), name = Path.GetFileName(first);
        if (items.Count == 1) return !folder && Path.GetFileNameWithoutExtension(name) is { Length: > 0 } stem ? stem : name;
        return Path.GetFileName(Path.GetDirectoryName(first)) is { Length: > 0 } parent ? parent : "Archive";   // several on a drive's top
    }

    /// <summary>Makes <paramref name="target"/> out of the items. <paramref name="keep"/> is asked, on the window's thread, whether to
    /// keep it without the files that couldn't be read. Cancelled or failed: throws, and nothing is left behind.</summary>
    /// <param name="stage">called at planned, recorded, added (each file), written, checked and placed: the headless command's stop</param>
    /// <param name="password">locks it, names and all in a .7z: 7-Zip makes it then, a .zip too</param>
    public static Result Run(FileJob job, IReadOnlyList<string> items, string target, Func<List<string>, bool> keep, Action<string>? stage = null, string? recordDir = null, string? password = null)
    {
        bool seven = target.EndsWith(".7z", StringComparison.OrdinalIgnoreCase);
        if (password?.Length == 0) throw new ArgumentException("the password is empty");   // 7-Zip would lock it all the same
        var plan = new ZipSources(job, "", _ => null);
        foreach (var i in items.Distinct(StringComparer.OrdinalIgnoreCase)) plan.Add(i);
        var files = plan.All.Where(s => !s.Is.IsDir).ToList();
        if (plan.All.Count == 0) throw new IOException("there's only a link in it, and links aren't followed");
        long bytes = files.Sum(f => f.Is.Size);
        job.TotalItems = files.Count; job.TotalBytes = bytes * 2;   // written, then read back
        stage?.Invoke("planned");

        string part = ZipWriter.PartBeside(target);
        var record = FileRecord.Start(recordDir ?? FileRecord.Dir, Path.GetFileNameWithoutExtension(part)[..8], false, new[] { (items[0], target, (string?)part, false) });
        try
        {
            stage?.Invoke("recorded");
            if (seven || password != null) Seven(job, plan, part, bytes, seven, password);
            else
            {
                using var w = new ZipWriter(job, part, proven: false);
                foreach (var d in plan.All.Where(s => s.Is.IsDir)) w.AddFolder(d.Name, d.Is);
                w.AddFiles(files, _ => stage?.Invoke("added"));
                if (!files.Any(f => f.Done) && files.Count > 0) throw new IOException("none of the files could be read. " + files[0].Error);
                w.Finish();
                stage?.Invoke("written");
                w.Check();
            }
            stage?.Invoke("checked");
            var left = plan.NotDone;
            if (left.Count > 0 && !job.Ask(() => keep(left))) return new(null, 0, left, plan.Links);
            string to = Place(job, part, target);
            stage?.Invoke("placed");
            return new(to, files.Count(f => f.Done), left, plan.Links);
        }
        finally
        {
            foreach (var p in new[] { part, part + ".tmp" }) if (FastCopy.SafeStat(p) != null) CropFiles.Drop(FastCopy.Long(p));   // (7-Zip writes .tmp first)
            if (job.Token.IsCancellationRequested && App.WindowsClosing) record.Dispose(); else record.End();   // Windows is shutting down: the next start says what happened
        }
    }

    /// <summary>Gives the finished file its name, or the first free one after it.</summary>
    internal static string Place(FileJob job, string part, string target)
    {
        string dir = Path.GetDirectoryName(target)!.TrimEnd('\\'), name = Path.GetFileName(target), to = dir + "\\" + name;
        while (true)
        {
            job.Token.ThrowIfCancellationRequested();
            if (FastCopy.SafeStat(to) == null && FastCopy.Patiently(() => FastCopy.Rename(part, to)) is var e)
            {
                if (e == 0) return to;
                if (e is not (80 or 183)) throw new IOException(FastCopy.Say(e));
            }
            to = dir + "\\" + FastCopy.FreeName(name, false, n => FastCopy.SafeStat(dir + "\\" + n) != null);
        }
    }

    // ------------------------------------------------------------------ .7z

    [GeneratedRegex(@"(\d+)%")] private static partial Regex Percent();

    private static void Seven(FileJob job, ZipSources plan, string part, long bytes, bool seven, string? password)
    {
        var tops = plan.All.Where(s => s.Parent == null).ToList();
        if (tops.Any(t => t.Leaf != Path.GetFileName(t.From))) throw new IOException("two of the items have the same name; " + (password == null ? "a .zip can take them" : "with a password only one of them can go in"));
        string lists = Path.Combine(Path.GetTempPath(), "FileHub-7z-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            // 7-Zip follows links, so they're named as what to leave out: by their place in the archive
            string LinkName(string link) { var top = tops.First(t => FastCopy.Inside(link, t.From)); return top.Leaf + link[top.From.Length..]; }
            File.WriteAllLines(lists + ".in", tops.Select(t => t.From));
            File.WriteAllLines(lists + ".out", plan.Links.Where(l => tops.Any(t => FastCopy.Inside(l, t.From))).Select(LinkName));
            // "-p" alone asks for the password; AES-256 is 7z's only cipher; -mx1: packing a .zip harder took minutes a GB for a few percent
            string kind = (seven ? "-t7z" : "-tzip -mcu=on -mx1") + (password == null ? "" : seven ? " -mhe=on -p" : " -mem=AES256 -p");
            using var p = ZipPassword.Start($"a {kind} -y -spd -scsUTF-8 -sccUTF-8 -bsp1 -bso0 \"-x@{lists}.out\" \"{part}\" \"@{lists}.in\"", password);
            var errors = p.StandardError.ReadToEndAsync();
            var output = p.StandardOutput;
            long told = 0;
            var progress = Task.Run(() =>
            {
                var buffer = new char[256];
                for (int n; (n = output.Read(buffer, 0, buffer.Length)) > 0;)
                    if (Percent().Matches(new string(buffer, 0, n)) is { Count: > 0 } m && bytes / 100 * Math.Min(100, long.Parse(m[^1].Groups[1].Value)) is var done && done > told) { job.Add(done - told); told = done; }
            });
            bool held = false;
            while (!p.WaitForExit(50))
            {
                if (job.Token.IsCancellationRequested) { p.Kill(); p.WaitForExit(5000); throw new OperationCanceledException(); }
                if (job.Paused == held) continue;
                held = job.Paused;
                _ = held ? NtSuspendProcess(p.Handle) : NtResumeProcess(p.Handle);
            }
            progress.Wait();
            if (p.ExitCode > 1) throw ZipPassword.Failed(errors.Result, p.ExitCode);
            job.Add(bytes - told);
        }
        finally { foreach (var end in new[] { ".in", ".out" }) File.Delete(lists + end); }

        ZipFolder.SevenZip($"t -y -sccUTF-8 {ZipPassword.Switch(password)}-bso0 -- \"{part}\"", int.MaxValue, password);
        var made = new Dictionary<string, long>(StringComparer.Ordinal);
        if (password != null) ZipPassword.Remember(part, password);
        try
        {
            foreach (var e in ZipFolder.Entries(part))
            {
                if (password != null && !e.Locked && !e.IsFolder && e.Size > 0) throw new InvalidDataException("the new archive isn't protected, so it wasn't used");
                made[e.Name.TrimEnd('/')] = e.IsFolder ? -1 : e.Size;
            }
        }
        finally { ZipPassword.Forget(part); }
        foreach (var s in plan.All)
        {
            if (made.Remove(s.Name, out long size))
            {
                if (s.Is.IsDir != size < 0) throw new InvalidDataException("the new archive isn't what was planned, so it wasn't used");
                s.Done = true;
                if (!s.Is.IsDir) job.Add(0, 1);
                continue;
            }
            s.Error ??= "It couldn't be read.";
            if (!s.Is.IsDir) try { File.OpenHandle(FastCopy.Long(s.From)).Dispose(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { s.Error = ZipWriter.Why(ex); }
        }
        if (made.Keys.FirstOrDefault() is { } extra) throw new InvalidDataException($"the new archive has something in it that wasn't planned ({extra}), so it wasn't used");
        if (plan.All.Any(s => !s.Is.IsDir) && !plan.All.Any(s => s.Done && !s.Is.IsDir)) throw new IOException("none of the files could be read");
        job.Add(bytes);
    }

    [DllImport("ntdll.dll")] internal static extern int NtSuspendProcess(IntPtr process);
    [DllImport("ntdll.dll")] internal static extern int NtResumeProcess(IntPtr process);
}
