using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>One "Open:" log line per file open: drive, drive kind, asleep or not, and how long until it was on screen.</summary>
public static class FileOpenLog
{
    private sealed class Entry
    {
        public readonly long T0 = Stopwatch.GetTimestamp();
        public bool Asleep, Viewer;
        public long First = -1;   // ms until something of it showed (a thumbnail), before the real thing
        public long Ms => (long)Stopwatch.GetElapsedTime(T0).TotalMilliseconds;
    }

    private static readonly Dictionary<string, Entry> Pending = new(StringComparer.OrdinalIgnoreCase);
    private static readonly string?[] Kinds = new string?[26];

    /// <summary>The user asked for this file: the clock starts, and whether its drive slept is noted before anything wakes it.</summary>
    public static void Begin(string path)
    {
        var e = new Entry { Asleep = DriveState.IsAsleep(path) };
        lock (Pending)
        {
            // one that never reached a viewer or a program (a zip opened as a folder, a refused pick)
            foreach (var (k, v) in Pending.Where(p => !p.Value.Viewer && p.Value.Ms > 120_000).ToList()) Pending.Remove(k);
            Pending[path] = e;
        }
    }

    /// <summary>FileHub's viewer is showing it. <paramref name="thumb"/>: a thumbnail of it is up; <paramref name="shown"/>: the real thing already is.</summary>
    public static void Viewer(string path, bool thumb, bool shown)
    {
        Entry? e;
        lock (Pending) if (!Pending.TryGetValue(path, out e)) Pending[path] = e = new Entry { Asleep = DriveState.IsAsleep(path) };
        e.Viewer = true;
        if (thumb) e.First = e.Ms;
        if (shown) Shown(path);
    }

    /// <summary>The viewer has it on screen (or, with <paramref name="failed"/>, gave up). Nothing to do unless an open waits for it.</summary>
    public static void Shown(string path, string? failed = null)
    {
        if (Take(path, viewer: true) is not { } e) return;
        long ms = e.Ms;
        Write(path, e.Asleep, failed != null ? $"{failed} after {ms} ms (viewer)"
            : $"first pixel {(e.First < 0 ? ms : e.First)} ms, full {ms} ms (viewer)");
    }

    /// <summary>The viewer left it before it showed.</summary>
    public static void Closed(string path) => Shown(path, "closed before it showed");

    private static Entry? Take(string path, bool viewer)
    {
        lock (Pending)
        {
            if (Pending.Count == 0 || !Pending.TryGetValue(path, out var e) || e.Viewer != viewer) return null;
            Pending.Remove(path);
            return e;
        }
    }

    /// <summary>For another program: started before it's launched; call the result with the process (null or invalid: none).</summary>
    public static Action<SafeProcessHandle?> Program(string path)
    {
        var e = Take(path, viewer: false) ?? new Entry { Asleep = DriveState.IsAsleep(path) };
        return process =>
        {
            if (process == null || process.IsInvalid) { Write(path, e.Asleep, $"window not measured (handed to a running program) after {e.Ms} ms (other program)"); return; }
            // on its own thread: the wait is up to 15 s, and the Open thread has COM's business to finish
            new Thread(() =>
            {
                uint idle = WaitForInputIdle(process, 15_000);
                long ms = e.Ms;
                bool gone = WaitForSingleObject(process, 0) == 0;
                process.Dispose();
                Write(path, e.Asleep, Ready(idle, gone, ms) + " (other program)");
            }) { IsBackground = true, Name = "Open wait" }.Start();
        };
    }

    public static string Ready(uint idle, bool gone, long ms) =>
        gone ? $"window not measured (the program ended, likely handed to a running copy) after {ms} ms"
        : idle == 0 ? $"window ready {ms} ms"
        : idle == 258 /* WAIT_TIMEOUT */ ? $"window not ready after {ms} ms"
        : $"window not measured (the program has no window to wait for) after {ms} ms";

    /// <summary>"E: (SATA HDD)". Asks Windows how the drive is attached once per drive; the disk isn't woken.</summary>
    public static string Drive(string path)
    {
        if (path.StartsWith(@"\\")) return "network";
        if (path is not { Length: >= 2 } || path[1] != ':' || !char.IsAsciiLetter(path[0])) return "no drive";
        int d = char.ToUpperInvariant(path[0]) - 'A';
        var kind = Kinds[d];
        if (kind == null)
        {
            char letter = (char)('A' + d);
            try
            {
                if (new DriveInfo(letter.ToString()).DriveType == DriveType.Network) kind = "network";
                else { var (bus, seeks) = Native.DriveKind(letter); kind = Kind(bus, seeks); }
            }
            catch { kind = "unknown"; }
            Kinds[d] = kind;
        }
        return $"{(char)('A' + d)}: ({kind})";
    }

    public static string Kind(int? bus, bool? seeks)
    {
        string how = bus switch { 17 => "NVMe", 11 => "SATA", 7 => "USB", 12 or 13 => "SD", _ => "" };
        string what = seeks switch { true => "HDD", false => "SSD", _ => "" };
        string both = $"{how} {what}".Trim();
        return both.Length > 0 ? both : "unknown";
    }

    private static void Write(string path, bool asleep, string result) =>
        Task.Run(() => Log.Info($"Open: {Path.GetFileName(path)} on {Drive(path)}, {(asleep ? "was asleep" : "awake")}: {result}"));

    [DllImport("user32.dll")] private static extern uint WaitForInputIdle(SafeProcessHandle process, uint ms);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint ms);
}
