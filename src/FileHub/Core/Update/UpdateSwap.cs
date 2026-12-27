using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using FileHub.Platform;

namespace FileHub.Core.Update;

/// <summary>
/// Installing an update. A running program can't replace itself, so FileHub.exe hands over to the copy of itself
/// (FileHub.previous.exe) and ends. The copy renames the new exe over FileHub.exe, starts it, and stays until it's ready; if
/// that never happens it puts the version before back. With the copy killed too (a power cut), the next starts of
/// FileHub.exe see to it (<see cref="UpdatePlan.Decide"/>).
/// </summary>
internal static class UpdateSwap
{
    private const string Switch = "--update-swap", Skip = "FILEHUB_UPDATE_SKIP";

    // One decision about a new version, and whoever takes this first makes it: the new version (it's ready, or it's being closed on
    // purpose) or the copy watching it (it has to go). It exists while the copy watches.
    private static readonly string VerdictName = SingleInstance.MutexName + ".Verdict";
    private static bool _settled;

    internal static EventWaitHandle NewVerdict() => new(true, EventResetMode.AutoReset, VerdictName);

    public static bool Watched
    {
        get
        {
            if (!EventWaitHandle.TryOpenExisting(VerdictName, out var verdict)) return false;
            verdict.Dispose();
            return true;
        }
    }

    /// <summary>This FileHub is ready (or being closed on purpose): from here on the copy can't stop it or put the version before
    /// back, whatever becomes of the note. False: the copy was first, and is about to.</summary>
    public static bool Settle()
    {
        if (_settled) return true;
        if (EventWaitHandle.TryOpenExisting(VerdictName, out var verdict))
            using (verdict)
                if (!verdict.WaitOne(2000)) return false;   // the copy holds it for a moment at each look
        return _settled = true;
    }

    /// <summary>FileHub is being closed on purpose. Before it was ready, that says nothing against the new version: it's tried
    /// again at the next start.</summary>
    public static void Closing()
    {
        if (_settled || !Settle()) return;
        try
        {
            if (UpdateFiles.Note is not { Mark: UpdateMark.Trying } note || note.Version != Updater.Own) return;
            UpdateFiles.Note = note.Closed();
            Log.Info($"Update: {note.Version} was closed before it was ready, which doesn't count against it");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"Update: {e.Message}"); }
    }

    /// <summary>The start of every FileHub: true when the copy took over and this process has to end. Without an update that's
    /// one look for a file.</summary>
    public static bool AtStart(string[] args)
    {
        // the copy just did what could be done: start, whatever the files say
        bool skip = Environment.GetEnvironmentVariable(Skip) != null;
        if (skip) Environment.SetEnvironmentVariable(Skip, null);
        if (skip || !UpdateFiles.Enabled || !File.Exists(UpdateFiles.NoteFile)) return false;
        try
        {
            switch (UpdateFiles.Step())
            {
                case UpdateStep.Install: UpdateFiles.KeepPrevious(); HandOver(args); return true;
                case UpdateStep.PutBack: HandOver(args); return true;
                case UpdateStep.Trial:
                    var note = UpdateFiles.Note!;
                    UpdateFiles.Note = note with { Starts = note.Starts + 1 };
                    UpdateFiles.Stage("trial");
                    break;
            }
        }
        catch (Exception e) { Log.Warn($"Update: not now, FileHub starts as it is: {e.Message}"); }
        return false;
    }

    /// <summary>Starts the copy, which waits for this process to end and then starts FileHub.exe with <paramref name="args"/>.</summary>
    public static void HandOver(string[] args)
    {
        AllowSetForegroundWindow(-1);   // the window the user is waiting for is opened by a process they didn't start
        Start(UpdateFiles.Previous, [Switch, Environment.ProcessId.ToString(), .. args]).Dispose();
    }

    private static Process Start(string exe, string[] args, bool skip = false)
    {
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var a in args) start.ArgumentList.Add(a);
        if (skip) start.Environment[Skip] = "1";
        return Process.Start(start)!;
    }

    /// <summary>The new exe runs as itself before it replaces anything: .NET, its libraries and the app's resources load, no
    /// window. Null: it does; else why not.</summary>
    public static string? Probe(string exe)
    {
        try
        {
            var start = new ProcessStartInfo(exe, "--update-probe") { UseShellExecute = false };
            start.Environment["FILEHUB_INSTANCE"] = "update-probe";   // whatever it does with that, it's a test copy
            using var p = Process.Start(start)!;
            if (!p.WaitForExit(60_000)) { p.Kill(); return "it didn't answer"; }
            return p.ExitCode == 0 ? null : $"it stopped with code {p.ExitCode}";
        }
        catch (Win32Exception e) { return e.Message; }
    }

    /// <summary>The command lines of the update itself (before anything of FileHub starts); null: not one of them.</summary>
    public static int? TryRun(string[] args)
    {
        if (args is ["--update-probe"]) { new App().InitializeComponent(); return 0; }
        if (args is not [Switch, var pid, .. var rest] || !int.TryParse(pid, out int id)) return ByHand(args) ? 0 : null;
        try { using var before = Process.GetProcessById(id); before.WaitForExit(60_000); } catch (ArgumentException) { }   // gone already
        Process? started = null; EventWaitHandle? verdict = null;
        // one at a time: a folder opened meanwhile hands over as well, and finds the work done
        using var turn = NewTurn();
        Locked(turn, () =>
        {
            try
            {
                switch (UpdateFiles.Step())
                {
                    case UpdateStep.Install when Swap(rest.Contains("--restart") ? 20 : 5): verdict = NewVerdict(); started = StartNew(rest); return;
                    case UpdateStep.PutBack: PutBack("it never got ready"); break;
                }
            }
            catch (Exception e) { Log.Error("Update: the swap failed", e); }
            StartOld(rest);
        });
        if (started == null) return 0;
        UpdateFiles.Stage("started");
        using (started)
        using (verdict)
            if (Watch(started, verdict!) is { } why) Locked(turn, () => { if (UpdateFiles.StillTrying) { PutBack(why); verdict!.Dispose(); StartOld(rest); } });
        return 0;
    }

    /// <summary>FileHub.previous.exe started by the user, because the new version doesn't work: it becomes FileHub.exe again, and that one
    /// starts with the same arguments. Running on under this name it would make itself the sign-in task and the folder handler.</summary>
    private static bool ByHand(string[] args)
    {
        if (!string.Equals(Environment.ProcessPath, UpdateFiles.Previous, StringComparison.OrdinalIgnoreCase)
            || UpdateFiles.Note is not { Mark: UpdateMark.Trying or UpdateMark.Bad } note || SingleInstance.IsRunning) return false;
        using var turn = NewTurn();
        Locked(turn, () =>
        {
            // only the version that failed is replaced: another one is back already, or was put there by the user since
            try { if (!Watched && (UpdateFiles.VersionOf(UpdateFiles.Exe) is not { } there || there == note.Version)) PutBack("the version before was started by hand"); }
            catch (Exception e) { Log.Error("Update: going back failed", e); }
        });
        StartOld(args);
        return true;
    }

    private static Mutex NewTurn() => new(false, SingleInstance.MutexName + ".Update");

    private static void Locked(Mutex turn, Action work)
    {
        try { turn.WaitOne(60_000); } catch (AbandonedMutexException) { }
        try { work(); } finally { try { turn.ReleaseMutex(); } catch (ApplicationException) { } }
    }

    private static void StartOld(string[] args)
    {
        AllowSetForegroundWindow(-1);
        try { Start(UpdateFiles.Exe, args, skip: true).Dispose(); }
        catch (Win32Exception e) { Log.Error("Update: FileHub.exe didn't start", e); }
    }

    private static bool Swap(double seconds)
    {
        var note = UpdateFiles.Note!;
        UpdateFiles.Note = new(UpdateMark.Trying, note.Version);
        UpdateFiles.Stage("marked");
        if (!UpdateFiles.Replace(UpdateFiles.New, seconds)) { UpdateFiles.Note = note; return false; }
        UpdateFiles.Stage("swapped");
        Log.Info($"Update: {note.Version} is in place, starting it");
        return true;
    }

    private static Process? StartNew(string[] args)
    {
        AllowSetForegroundWindow(-1);
        try { return Start(UpdateFiles.Exe, args); }
        catch (Win32Exception e) { PutBack(e.Message); StartOld(args); return null; }
    }

    /// <summary>Null once the new version has settled (<see cref="Settle"/>), else why it has to go; then the verdict is taken, so it
    /// can't settle any more.</summary>
    private static string? Watch(Process started, EventWaitHandle verdict)
    {
        // 3 minutes: at sign-in FileHub waits up to one for Windows' taskbar
        long gone = 0;
        for (int looks = 1; ; looks++, Thread.Sleep(100))   // looks, not the clock, which also runs while the PC sleeps
        {
            if (!verdict.WaitOne(0) || !UpdateFiles.StillTrying) return null;
            long now = Environment.TickCount64;
            if (!started.HasExited || SingleInstance.IsRunning) gone = 0;
            else if (gone == 0) gone = now;
            else if (now - gone > 2000) return $"it closed while starting (code {started.ExitCode})";
            if (looks < 1800) { verdict.Set(); continue; }
            if (!started.HasExited) { started.Kill(); started.WaitForExit(5000); }
            return "it wasn't ready after 3 minutes";
        }
    }

    /// <summary>The version before goes back in FileHub.exe's place, and the one there now is not tried again by itself.</summary>
    private static void PutBack(string why)
    {
        var bad = UpdateFiles.VersionOf(UpdateFiles.Exe) ?? UpdateFiles.Note!.Version;
        if (UpdateFiles.Note is not { Mark: UpdateMark.Bad }) UpdateFiles.Note = new(UpdateMark.Bad, bad, 0, why);
        UpdateFiles.Stage("bad");
        string back = UpdateFiles.Download;
        try { UpdateFiles.Copy(UpdateFiles.Previous, back); }
        catch (IOException) { back = UpdateFiles.Previous; }   // a full drive: the copy itself goes back
        UpdateFiles.Stage("back copied");
        bool done = UpdateFiles.Replace(back, 20);
        UpdateFiles.Stage("back");
        Log.Warn($"Update: {bad} didn't work ({why}); {(done ? "the version before is back" : "the version before couldn't be put back yet")}");
    }

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);
}
