using System.Diagnostics;
using System.Globalization;
using System.IO;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>One video being cropped, or waiting its turn.</summary>
public sealed class VideoCropJob
{
    public required string Path { get; init; }
    /// <summary>On the frame as shown (square pixels, upright).</summary>
    public required CropBox Box { get; init; }
    /// <summary>Degrees clockwise (0, 90, 180, 270) the cut picture is turned afterwards.</summary>
    public int Turn { get; init; }
    public required bool AsCopy { get; init; }
    public string Status { get; internal set; } = "Waiting…";
    /// <summary>The file's size and date when the box was drawn: another crop may replace it while this one waits.</summary>
    internal (long, DateTime) Drawn;
    public double Percent { get; internal set; }
    internal readonly CancellationTokenSource Stop = new();
    public void Cancel() => Stop.Cancel();
    public bool Cancelled => Stop.IsCancellationRequested;
}

/// <summary>Re-encodes a video's picture to the cropped rectangle with FileHub's FFmpeg, one video at a time, at low
/// priority, in FileHub's job object (so it never outlives FileHub).</summary>
public static class VideoCropper
{
    /// <summary>One video at a time, crops and conversions (ConvertMedia) together.</summary>
    internal static readonly SemaphoreSlim One = new(1);
    private static readonly List<VideoCropJob> Running = new();
    internal static bool Working { get { lock (Running) return Running.Count > 0; } }
    /// <summary>--viewer crop encoder=…: only that encoder.</summary>
    internal static string? TestEncoder;

    public static void CancelAll()
    {
        VideoCropJob[] all;
        lock (Running) all = Running.ToArray();
        foreach (var j in all) j.Cancel();
        // their encoders are killed by the cancel itself; a moment for the temp files to come free
        for (int i = 0; i < 40; i++) { lock (Running) if (Running.Count == 0) break; Thread.Sleep(50); }
    }

    /// <summary><paramref name="letGo"/> (called before the original is replaced) makes players close it and answers how
    /// to reopen it.</summary>
    public static Task<CropResult> Start(VideoCropJob job, Func<string, bool> withoutBin, Func<string, Action> letGo)
    {
        var done = new TaskCompletionSource<CropResult>();
        var file = new FileInfo(job.Path);
        if (file.Exists) job.Drawn = (file.Length, file.LastWriteTimeUtc);
        lock (Running) Running.Add(job);
        var t = new Thread(() =>
        {
            CropResult r;
            bool turn = false;
            try
            {
                One.Wait(job.Stop.Token); turn = true;
                r = Run(job, withoutBin, letGo);
            }
            catch (OperationCanceledException) { r = new(null); }
            catch (Exception e) { Log.Warn($"Video crop of {job.Path} failed: {e}"); r = new(null, CropFiles.Why(e)); }
            finally
            {
                if (turn) One.Release();
                lock (Running) Running.Remove(job);
            }
            done.SetResult(r);
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Video crop" };
        t.SetApartmentState(ApartmentState.STA);   // the Recycle Bin needs it
        t.Start();
        return done.Task;
    }

    /// <summary>What ffprobe says (null: not a video it reads).</summary>
    public static VideoInfo? Probe(string path) => ProbeText(path, default) is { } json ? VideoCropPlan.Parse(json) : null;

    /// <summary>ffprobe's JSON about a video or sound file (null: it can't read it).</summary>
    internal static string? ProbeText(string path, CancellationToken ct)
    {
        var (code, output, _) = Tool("ffprobe.exe", new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", path }, ct);
        return code == 0 ? output : null;
    }

    private static CropResult Run(VideoCropJob job, Func<string, bool> withoutBin, Func<string, Action> letGo)
    {
        var clock = Stopwatch.StartNew();
        string path = job.Path;
        var ct = job.Stop.Token;
        bool copy = job.AsCopy || VideoCropPlan.CopyOnly(path) != null;
        job.Status = "Looking at the video…";
        if (!copy && File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0) return new(null, "The file is read-only.");
        var before = new FileInfo(path);
        var stamp = (before.Length, before.LastWriteTimeUtc);
        if (stamp != job.Drawn) return new(null, "The video changed after this crop was drawn, so nothing was changed. Open it and crop it again.");
        if (Probe(path) is not { } v) return new(null, "FFmpeg can't read this video.");
        if (v.DolbyVisionProfile == 5) return new(null, "This is a Dolby Vision video that only Dolby Vision players show in the right colours, so it can't be cropped.");
        var box = VideoCropPlan.StoredBox(job.Box, v);
        var made = VideoCropPlan.Made(box, job.Turn);   // the new picture's size

        job.Status = "Choosing an encoder…";
        string? encoder = (TestEncoder is { } only ? new[] { only } : VideoCropPlan.Encoders(v)).FirstOrDefault(e => Works(e, v, made, ct));
        if (encoder == null) return new(null, v.Deep
            ? "This is an HDR or 10-bit video, and this PC has no encoder that keeps it that way. Cropping it would wash out its colours, so it wasn't done."
            : "No video encoder works on this PC for this size.");

        string temp = CropFiles.Temp(path, VideoCropPlan.OutExt(path));
        try
        {
            job.Status = "Cropping…";
            var (code, _, error) = Tool("ffmpeg.exe", VideoCropPlan.Args(path, temp, v, box, encoder, job.Turn), ct, line =>
            {
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && long.TryParse(line[12..], out long us) && v.Duration > 0)
                    job.Percent = Math.Clamp(us / 1e4 / v.Duration, 0, 99);
            });
            ct.ThrowIfCancellationRequested();
            if (code != 0) return new(null, "FFmpeg couldn't crop it: " + (error.Trim().Split('\n').LastOrDefault()?.Trim() ?? $"exit code {code}"));
            job.Status = "Checking the new file…";
            if (Check(temp, v, made, ct) is { } bad) return new(null, "The new file didn't pass the check, so nothing was changed: " + bad);
            ct.ThrowIfCancellationRequested();

            CropResult result;
            var now = new FileInfo(path);
            if (copy) result = CropFiles.AsCopy(path, temp);
            else if (!now.Exists || (now.Length, now.LastWriteTimeUtc) != stamp)
                result = CropFiles.AsCopy(path, temp, "The original changed or was moved meanwhile, so the crop was saved as a copy.");
            else
            {
                var reopen = letGo(path);
                try
                {
                    result = CropFiles.Replace(path, temp, withoutBin);
                    // minutes of work aren't thrown away because the original is busy
                    if (result.Saved == null && result.Message != CropFiles.Declined && File.Exists(temp))
                        result = CropFiles.AsCopy(path, temp, result.Message + " The crop was saved as a copy.");
                }
                finally { reopen(); }
            }
            if (result.Saved != null) Log.Info($"Video crop: {System.IO.Path.GetFileName(path)} {box} turned {job.Turn} with {encoder} at {VideoCropPlan.Bits(v, box, encoder) / 1000} kb/s → {System.IO.Path.GetFileName(result.Saved)}, {clock.ElapsedMilliseconds} ms");
            return result;
        }
        finally { if (File.Exists(temp)) CropFiles.Drop(temp); }
    }

    /// <summary>A few blank frames at the real size and format: the only sure way to know an encoder works here.</summary>
    internal static bool Works(string encoder, VideoInfo v, CropBox box, CancellationToken ct)
    {
        var args = new List<string> { "-nostdin", "-v", "error", "-f", "lavfi", "-i", $"color=size={box.W}x{box.H}:rate=30", "-frames:v", "5",
            "-pix_fmt", VideoCropPlan.PixelFormat(v, encoder) };
        args.AddRange(VideoCropPlan.EncoderArgs(encoder, VideoCropPlan.Bits(v, box, encoder), v.Deep));
        args.AddRange(new[] { "-f", "null", "-" });
        var (code, _, error) = Tool("ffmpeg.exe", args, ct);
        ct.ThrowIfCancellationRequested();
        if (code != 0) Log.Info($"Video crop: {encoder} doesn't work here: {error.Trim().Split('\n').LastOrDefault()?.Trim()}");
        return code == 0;
    }

    /// <summary>The new file has the size and length asked for and its last seconds decode; else what's wrong.</summary>
    internal static string? Check(string temp, VideoInfo from, CropBox box, CancellationToken ct)
    {
        if (Probe(temp) is not { } made) return "it can't be read";
        if (made.Width != box.W || made.Height != box.H) return $"it came out {made.Width}×{made.Height}";
        if (from.Duration > 0 && Math.Abs(made.Duration - from.Duration) > Math.Max(1.5, from.Duration * 0.01)) return $"it lasts {made.Duration:0.#} s instead of {from.Duration:0.#} s";
        var (code, _, error) = Tool("ffmpeg.exe", new[] { "-nostdin", "-v", "error", "-sseof", "-3", "-i", temp, "-map", "0:V:0", "-f", "null", "-" }, ct);
        return code != 0 ? "its end doesn't decode: " + error.Trim() : null;
    }

    /// <summary>ffmpeg or ffprobe from the library, hidden, below normal priority, killed by a cancel.</summary>
    /// <param name="job">held still while this job is paused</param>
    /// <param name="input">what it reads from its standard input</param>
    internal static (int code, string output, string error) Tool(string name, IEnumerable<string> args, CancellationToken ct, Action<string>? line = null, FileJob? job = null, byte[]? input = null)
    {
        var exe = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Library.FFmpeg.MainPath ?? throw new InvalidOperationException("FFmpeg isn't installed: Hub → Dependencies"))!, name);
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = input != null, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        foreach (var a in args) psi.ArgumentList.Add(a);
        ct.ThrowIfCancellationRequested();
        using var p = Process.Start(psi)!;
        MpvPlayer.KeepInJob(p.Handle);
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; Native.AllowEfficiencyMode(p.Handle, false); } catch { }
        using var kill = ct.Register(() => { try { p.Kill(true); } catch { } });
        bool held = false;
        using var pause = job == null ? null : new Timer(_ =>
        {
            if (job.Paused == held) return;
            held = !held;
            try { _ = held ? ZipMake.NtSuspendProcess(p.Handle) : ZipMake.NtResumeProcess(p.Handle); } catch (InvalidOperationException) { }   // it ended meanwhile
        }, null, 200, 200);
        if (input != null) _ = Task.Run(() => { try { using var to = p.StandardInput.BaseStream; to.Write(input); } catch (IOException) { } });   // (it stopped reading: its exit code says why)
        var err = p.StandardError.ReadToEndAsync();
        var output = new System.Text.StringBuilder();
        while (p.StandardOutput.ReadLine() is { } l)
            if (line != null) line(l); else output.AppendLine(l);
        p.WaitForExit();
        return (p.ExitCode, output.ToString(), err.Result);
    }
}
