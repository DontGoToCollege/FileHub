using System.Diagnostics;

namespace FileHub.Platform;

/// <summary>Times each step of an Explorer window's opening, for the slow-open log line. UI thread only; no window opening = nothing recorded.</summary>
internal static class OpenLog
{
    private static Stopwatch? _clock;
    private static readonly List<string> Steps = new();
    private static long _last;

    public static void Begin() { _clock = Stopwatch.StartNew(); Steps.Clear(); _last = 0; }

    /// <summary>The time since the last step belongs to <paramref name="step"/>.</summary>
    public static void Lap(string step)
    {
        if (_clock == null) return;
        long now = _clock.ElapsedMilliseconds;
        Steps.Add($"{step} {now - _last}");
        _last = now;
    }

    /// <summary>Something that happens alongside the steps (the folder's files listed, the window drawn): when, not how long.</summary>
    public static void Mark(string what) { if (_clock != null) Steps.Add($"[{what} at {_clock.ElapsedMilliseconds}]"); }

    public static string End() { _clock = null; return string.Join(", ", Steps); }
}
