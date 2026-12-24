using System.Diagnostics;
using System.IO;
using System.Text;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>
/// Converting without any window, for tests (needs --test; the report also goes to FileHub-Data\convert-report.txt):
/// --test --convert &lt;jpg|png|webp|gif|mp4|mp3|flac|wav|m4a&gt; &lt;file&gt;...
/// Before it: --stop-at &lt;stage&gt;[:n] ends FileHub on the spot the nth time that stage comes, --cancel-at the same as a press on Cancel, --encoder &lt;name&gt; only
/// that video encoder. Stages: planned, recorded, working (each step FFmpeg reports), written and placed (each file).
/// </summary>
internal static class ConvertCommand
{
    public static int? TryRun(string[] args)
    {
        int at = Array.FindIndex(args, a => a.Equals("--convert", StringComparison.OrdinalIgnoreCase));
        if (at < 0 || !args.Contains("--test", StringComparer.OrdinalIgnoreCase)) return null;
        ZipCommand.SetErrorMode(0x8003);   // whatever goes wrong here, no error box on the owner's screen
        var lines = new List<string>();
        int code = 1;
        try { code = Work(args[..at], args[(at + 1)..], lines); }
        catch (Exception ex) { lines.Insert(0, "FAILED " + ex); }
        string text = string.Join("\r\n", lines) + "\r\n";
        try { Directory.CreateDirectory(Paths.DataDir); File.WriteAllText(Path.Combine(Paths.DataDir, "convert-report.txt"), text, new UTF8Encoding(true)); } catch (Exception ex) { Log.Warn("convert-report.txt: " + ex.Message); }
        try { using var o = Console.OpenStandardOutput(); o.Write(Encoding.UTF8.GetBytes(text)); } catch (IOException) { }
        return code;
    }

    private static int Work(string[] options, string[] a, List<string> lines)
    {
        if (a.Length < 2 || ConvertPlan.Formats.FirstOrDefault(f => f.Ext == a[0]) is not { } format) { lines.Add("--convert <format> <file>...: see ConvertCommand.cs"); return 2; }
        string? Option(string name) => Array.IndexOf(options, name) is >= 0 and var i && i + 1 < options.Length ? options[i + 1] : null;
        (string Stage, int Nth) After(string option) => Option(option)?.Split(':') is { } p ? (p[0], p.Length > 1 ? int.Parse(p[1]) : 1) : ("", 0);
        var stop = After("--stop-at"); var cancel = After("--cancel-at");
        VideoCropper.TestEncoder = Option("--encoder");
        var watch = Stopwatch.StartNew();
        var files = a[1..].Select(Path.GetFullPath).ToList();
        var r = FileJob.Run("--convert", files, job => Converter.Run(job, files, format, stage =>
        {
            if (stage == stop.Stage && Interlocked.Decrement(ref stop.Nth) == 0) Process.GetCurrentProcess().Kill();   // as abrupt as a crash, without Windows' error box
            if (stage == cancel.Stage && Interlocked.Decrement(ref cancel.Nth) == 0) job.Cancel();
        }));
        lines.Add($"{(r.Cancelled ? "CANCELLED" : r.Left.Count == 0 ? "OK" : "NOT ALL")} in {watch.ElapsedMilliseconds} ms, {r.Made.Count} made");
        lines.AddRange(r.Made.Select(m => "made: " + m)); lines.AddRange(r.Left.Select(l => "left: " + l)); lines.AddRange(r.Notes.Select(n => "note: " + n));
        return r.Left.Count == 0 && !r.Cancelled ? 0 : 1;
    }
}
