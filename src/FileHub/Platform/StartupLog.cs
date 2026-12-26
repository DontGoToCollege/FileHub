using System.Diagnostics;

namespace FileHub.Platform;

/// <summary>Times each step of a start, so the log of a slow sign-in says which one the time went to.</summary>
internal static class StartupLog
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly List<string> Steps = new();
    private static long _last;

    /// <summary>First thing in Main. Much wall time but little CPU before it: it waited for the disk, for its own exe in 32 KB pieces.</summary>
    public static void Begin()
    {
        var p = Process.GetCurrentProcess();
        Steps.Add($"before FileHub's code {(DateTime.Now - p.StartTime).TotalMilliseconds:F0} (CPU {p.TotalProcessorTime.TotalMilliseconds:F0})");
        _last = Clock.ElapsedMilliseconds;
    }

    /// <summary>The UI thread's steps: the time since the last one belongs to <paramref name="step"/>.</summary>
    public static void Lap(string step)
    {
        long now = Clock.ElapsedMilliseconds;
        Steps.Add($"{step} {now - _last}");
        _last = now;
    }

    public static void Report(string upTo)
    {
        if (Steps.Count == 0) return;
        Log.Info($"Startup to {upTo}, ms per step: " + string.Join(", ", Steps));
        Steps.Clear();
    }

    /// <summary>A step off the UI thread, or deferred: logged on its own when it ends.</summary>
    public static T Timed<T>(string step, Func<T> work)
    {
        long from = Clock.ElapsedMilliseconds;
        var result = work();
        Log.Info($"Startup step on the side: {step} {Clock.ElapsedMilliseconds - from} ms");
        return result;
    }

    public static void Timed(string step, Action work) => Timed(step, () => { work(); return 0; });
}
