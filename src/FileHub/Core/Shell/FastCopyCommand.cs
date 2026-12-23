using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>
/// The copy and move engine without any window, for tests (each needs --test):
/// --filework copy|move &lt;target&gt; replace|skip|both &lt;source&gt;... does it and prints what happened (also in FileHub-Data\filework-report.txt);
/// before it, --stop-at &lt;stage&gt;[:n] ends FileHub on the spot the nth time that stage comes, --cancel-at the same as a press on Cancel,
/// --other-drive treats the move as one to another drive, --check-copies checks every byte of a copy too (the setting), --replace-for-good says yes where the bin can't take a replaced file.
/// --filework-left prints what a job that was cut off left behind (once).
/// Stages: planned, recorded, folders, copied, flushed, verified, placed, synced, before old binned, old binned, replaced, before source binned, source binned.
/// </summary>
internal static class FastCopyCommand
{
    public static int? TryRun(string[] args)
    {
        if (!args.Contains("--test", StringComparer.OrdinalIgnoreCase)) return null;
        int at = Array.FindIndex(args, a => a.Equals("--filework", StringComparison.OrdinalIgnoreCase));
        bool left = args.Contains("--filework-left", StringComparer.OrdinalIgnoreCase);
        if (at < 0 && !left) return null;
        SetErrorMode(0x8003);   // whatever goes wrong here, no error box on the owner's screen
        int code;
        var lines = new List<string>();
        try { code = left ? Left(lines) : Work(args[..at], args[(at + 1)..], lines); }
        catch (Exception ex) { lines.Add("ERROR " + ex); code = 3; }
        string text = string.Join("\r\n", lines) + "\r\n";
        try { Directory.CreateDirectory(Paths.DataDir); File.WriteAllText(Path.Combine(Paths.DataDir, "filework-report.txt"), text, new UTF8Encoding(true)); } catch (Exception ex) { Log.Warn("filework-report.txt: " + ex.Message); }
        try { using var o = Console.OpenStandardOutput(); o.Write(Encoding.UTF8.GetBytes(text)); } catch (IOException) { }
        return code;
    }

    private static int Left(List<string> lines) { lines.AddRange(FileRecord.Leftovers(FileRecord.Dir)); return 0; }

    private static int Work(string[] options, string[] a, List<string> lines)
    {
        if (a.Length < 4 || a[0] is not ("copy" or "move") || a[2] is not ("replace" or "skip" or "both")) { lines.Add("--filework copy|move <target> replace|skip|both <source>..."); return 2; }
        bool move = a[0] == "move";
        string target = a[1];
        var answer = a[2] switch { "replace" => ClashAnswer.Replace, "both" => ClashAnswer.KeepBoth, _ => ClashAnswer.Skip };
        var sources = a[3..];
        // Windows' engine takes these whole in the app; here they'd need its windows
        if (sources.Any(s => !FastCopy.IsPlain(s)) || !FastCopy.IsPlain(target.TrimEnd('\\') + "\\x") || FileOperations.TargetInsideSource(sources, target)) { lines.Add("Not for this engine: full paths only, and no target inside a source."); return 2; }
        (string Stage, int Nth) After(string option)
        {
            int i = Array.IndexOf(options, option);
            if (i < 0 || i + 1 >= options.Length) return ("", 0);
            var p = options[i + 1].Split(':');
            return (p[0], p.Length > 1 ? int.Parse(p[1]) : 1);
        }
        var stop = After("--stop-at"); var cancel = After("--cancel-at");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var last = new System.Collections.Concurrent.ConcurrentDictionary<string, long>();   // when each stage came for the last time
        var r = FileJob.Run("--filework", sources.Append(target), job => FastCopy.Run(job, move, FastFileWork.Into(sources, target), new FastCopyOptions
        {
            Clashes = c => { foreach (var x in c) x.Answer = answer == ClashAnswer.Replace && !x.CanReplace ? ClashAnswer.Skip : answer; return true; },
            ReplaceForGood = _ => options.Contains("--replace-for-good"),
            Windows = (m, same, items) => FastFileWork.Windows(IntPtr.Zero, m, same, items, quiet: true),
            AsOtherDrive = options.Contains("--other-drive"),
            CheckCopies = options.Contains("--check-copies"),
            Stage = (stage, _) =>
            {
                last[stage] = watch.ElapsedMilliseconds;
                if (stage == stop.Stage && Interlocked.Decrement(ref stop.Nth) == 0) System.Diagnostics.Process.GetCurrentProcess().Kill();   // as abrupt as a crash, without Windows' error box
                if (stage == cancel.Stage && Interlocked.Decrement(ref cancel.Nth) == 0) job.Cancel();
            },
        }));
        lines.Add($"{(r.Ok ? "OK" : r.Cancelled ? "CANCELLED" : "NOT ALL DONE")} in {watch.ElapsedMilliseconds} ms");
        lines.Add($"files made {r.Made.Count}, folders made {r.MadeFolders.Count}, renamed {r.Renamed.Count}, originals gone {r.Moved.Count}, replaced {r.Replaced.Count}, for good {r.ForGood.Count}, skipped {r.Skipped}, not done {r.NotDone.Count}");
        lines.Add("ms: " + string.Join(", ", last.OrderBy(l => l.Value).Select(l => $"{l.Key} {l.Value}")));
        lines.AddRange(FastFileWork.Lines(r, move));
        return r.Ok ? 0 : 1;
    }

    [DllImport("kernel32.dll")] private static extern uint SetErrorMode(uint mode);
}
