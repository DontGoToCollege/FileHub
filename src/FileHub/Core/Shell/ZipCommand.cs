using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>
/// Making and editing zips without any window, for tests (each needs --test; the report also goes to FileHub-Data\zip-report.txt):
/// --zip make &lt;target.zip or .7z&gt; &lt;source&gt;...
/// --zip add|move &lt;zip&gt; &lt;folder in it, or -&gt; replace|skip|both &lt;source&gt;... ; delete &lt;zip&gt; &lt;entry&gt;... ; rename &lt;zip&gt; &lt;entry&gt; &lt;new name&gt; ; newfolder &lt;zip&gt; &lt;folder in it, or -&gt;
/// Before it: --undo takes the edit back at once, --replace-for-good says yes where the bin can't take the old zip, --stop-at &lt;stage&gt;[:n] ends FileHub on the spot the nth time that stage comes, --cancel-at the same as a press on Cancel,
/// --hold-at waits there for ever, for a power cut (FileHub-Data\zip-held.txt says it does),
/// --keep says yes to an archive without the files that couldn't be read.
/// With a password in FILEHUB_TEST_PASSWORD "make" makes a protected archive, and "extract &lt;zip&gt; &lt;folder&gt;" opens one.
/// Stages of make: planned, recorded, added, written, checked, placed. Of an edit: planned, zip recorded, carried, added, written, checked, recorded,
/// before old binned, old binned, replaced, before originals, originals gone.
/// </summary>
internal static class ZipCommand
{
    public static int? TryRun(string[] args)
    {
        int at = Array.FindIndex(args, a => a.Equals("--zip", StringComparison.OrdinalIgnoreCase));
        if (at < 0 || !args.Contains("--test", StringComparer.OrdinalIgnoreCase)) return null;
        SetErrorMode(0x8003);   // whatever goes wrong here, no error box on the owner's screen
        int code;
        var lines = new List<string>();
        try { code = Work(args[..at], args[(at + 1)..], lines); }
        catch (OperationCanceledException) { lines.Insert(0, "CANCELLED"); code = 1; }
        catch (Exception ex) { lines.Insert(0, "FAILED " + ex.Message); if (ex is not (IOException or InvalidDataException or UnauthorizedAccessException)) lines.Add(ex.ToString()); code = 1; }
        string text = string.Join("\r\n", lines) + "\r\n";
        try { Directory.CreateDirectory(Paths.DataDir); File.WriteAllText(Path.Combine(Paths.DataDir, "zip-report.txt"), text, new UTF8Encoding(true)); } catch (Exception ex) { Log.Warn("zip-report.txt: " + ex.Message); }
        try { using var o = Console.OpenStandardOutput(); o.Write(Encoding.UTF8.GetBytes(text)); } catch (IOException) { }
        return code;
    }

    private static int Work(string[] options, string[] a, List<string> lines)
    {
        (string Stage, int Nth) After(string option)
        {
            int i = Array.IndexOf(options, option);
            if (i < 0 || i + 1 >= options.Length) return ("", 0);
            var p = options[i + 1].Split(':');
            return (p[0], p.Length > 1 ? int.Parse(p[1]) : 1);
        }
        var stop = After("--stop-at"); var cancel = After("--cancel-at"); var hold = After("--hold-at");
        var watch = Stopwatch.StartNew();
        var last = new Dictionary<string, long>();   // when each stage came for the last time
        Action<string> Stages(FileJob job) => stage =>
        {
            lock (last) last[stage] = watch.ElapsedMilliseconds;
            if (stage == stop.Stage && --stop.Nth == 0) Process.GetCurrentProcess().Kill();   // as abrupt as a crash, without Windows' error box
            if (stage == cancel.Stage && --cancel.Nth == 0) job.Cancel();
            if (stage == hold.Stage && --hold.Nth == 0) { File.WriteAllText(Path.Combine(Paths.DataDir, "zip-held.txt"), stage); Thread.Sleep(Timeout.Infinite); }
        };
        void Times() => lines.Add("ms: " + string.Join(", ", last.OrderBy(l => l.Value).Select(l => $"{l.Key} {l.Value}")));
        string? password = Environment.GetEnvironmentVariable("FILEHUB_TEST_PASSWORD");
        ZipChange change;
        switch (a)
        {
            case ["make", _, .. { Length: > 0 }]:
            {
                string target = Path.GetFullPath(a[1]); var items = a[2..].Select(Path.GetFullPath).ToArray();
                var r = FileJob.Run("--zip", items.Append(target), job => ZipMake.Run(job, items, target, _ => options.Contains("--keep"), Stages(job), password: password));
                lines.Add($"{(r.Left.Count == 0 ? "OK" : r.Path == null ? "NOT KEPT" : "NOT ALL")} {r.Path} in {watch.ElapsedMilliseconds} ms, {r.Files} files");
                lines.AddRange(r.Left); lines.AddRange(r.Links.Select(l => "link left out: " + l));
                Times();
                return r.Left.Count == 0 ? 0 : 1;
            }
            case ["extract", _, _]:
            {
                var r = Unzip.Run(Path.GetFullPath(a[1]), "", null, Path.GetFullPath(a[2]), _ => Unzip.Clash.KeepBoth, wrong => wrong ? null : password);
                lines.Add($"{(r.Problems.Count == 0 ? "OK" : "NOT ALL")} {r.Files} files");
                lines.AddRange(r.Problems);
                return r.Problems.Count == 0 ? 0 : 1;
            }
            case ["add" or "move", _, var into, "replace" or "skip" or "both", .. { Length: > 0 } sources]: change = new() { Add = (into == "-" ? "" : into, sources.Select(Path.GetFullPath).ToList(), a[0] == "move") }; break;
            case ["delete", _, .. { Length: > 0 } entries]: change = new() { Delete = entries }; break;
            case ["rename", _, var entry, var name]: change = new() { Rename = (entry, name) }; break;
            case ["newfolder", _, var parent]: change = new() { NewFolderIn = parent == "-" ? "" : parent }; break;
            default: lines.Add("--zip make|add|move|delete|rename|newfolder: see ZipCommand.cs"); return 2;
        }
        string zip = Path.GetFullPath(a[1]);
        FastCopyOptions Options(FileJob job) => new()
        {
            Clashes = c => { foreach (var x in c) x.Answer = a[3] == "both" ? ClashAnswer.KeepBoth : a[3] == "replace" && x.CanReplace ? ClashAnswer.Replace : ClashAnswer.Skip; return true; },
            ReplaceForGood = _ => options.Contains("--replace-for-good"),
            Stage = (stage, _) => Stages(job)(stage),
        };
        var was = FastCopy.Stat(zip) ?? default;
        var e = FileJob.Run("--zip", new[] { zip }, job => ZipEdit.Run(job, zip, null, change, _ => options.Contains("--keep"), Options(job)));
        lines.Add($"{(!e.Changed ? "NOTHING TO DO" : e.Left.Count + e.Stayed.Count == 0 ? "OK" : "NOT ALL")} in {watch.ElapsedMilliseconds} ms, old zip {e.Bin ?? "not in the bin"}, originals gone {e.Moved.Count}");
        lines.AddRange(e.Left); lines.AddRange(e.Stayed); lines.AddRange(e.Notes);
        Times();
        if (options.Contains("--undo")) lines.Add("undo: " + (FileJob.Run("--zip", new[] { zip }, job => ZipEdit.Undo(job, zip, was, e, Options(job))) ?? "done"));
        return e.Left.Count + e.Stayed.Count == 0 ? 0 : 1;
    }

    [DllImport("kernel32.dll")] internal static extern uint SetErrorMode(uint mode);
}
