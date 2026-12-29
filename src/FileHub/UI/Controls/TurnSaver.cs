using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.UI.Controls;

/// <summary>The viewer's turns on their way into the file (<see cref="PictureTurn"/>): presses add up and are written once, shortly after the
/// last one, or at once when the viewer moves on; a net turn of none writes nothing. UI thread, except the writing: one file at a time.</summary>
internal static class TurnSaver
{
    private sealed record Job(string Path, int Turns, bool FromView);

    private static string? _path;                       // the file being turned, not yet handed over
    private static int _turns;
    private static Task<(long, DateTime)?>? _seen;      // what it was when the first turn was pressed
    private static DispatcherTimer? _rest;
    private static readonly List<Job> _jobs = new();    // handed over, not yet answered
    private static readonly ConcurrentDictionary<string, (long, DateTime)> _left = new(StringComparer.OrdinalIgnoreCase);   // as FileHub last wrote it
    private static Task _writing = Task.CompletedTask;

    private static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>A turn pressed on screen (+1 right, -1 left).</summary>
    public static void Turn(string path, int dir)
    {
        if (_path != null && !Same(_path, path)) Flush();
        if (_path == null)
        {
            _path = path; _turns = 0;
            // a sleeping drive isn't woken just to look: the save does that, if there is one
            _seen = DriveState.IsAsleep(path) ? null : Task.Run<(long, DateTime)?>(() => { try { return PictureTurn.Stamp(path); } catch { return null; } });
        }
        _turns = (_turns + dir + 4) % 4;
        _rest ??= new DispatcherTimer(TimeSpan.FromMilliseconds(700), DispatcherPriority.Normal, (_, _) => Flush(), Application.Current.Dispatcher);
        _rest.Stop(); _rest.Start();
    }

    /// <summary>The quarter turns the screen shows that the file doesn't have yet.</summary>
    public static int Owed(string path) => ((Same(_path, path) ? _turns : 0) + _jobs.Where(j => j.FromView && Same(j.Path, path)).Sum(j => j.Turns)) % 4;

    /// <summary>A write of this file is still to come.</summary>
    public static bool Waiting(string path) => Same(_path, path) && _turns != 0 || _jobs.Any(j => Same(j.Path, path));

    public static void Flush()
    {
        _rest?.Stop();
        if (_path is not { } path) return;
        int turns = _turns; var seen = _seen;
        _path = null; _turns = 0; _seen = null;
        if (turns != 0) Hand(new(path, turns, true), stamp => seen?.Result is not { } was || was == stamp || Ours(path, stamp));
    }

    /// <summary>FileHub is closing: what was pressed is written first.</summary>
    public static void FlushAndWait()
    {
        Flush();
        try { _writing.Wait(15000); } catch (AggregateException) { }
    }

    private static bool Ours(string path, (long, DateTime) stamp) => _left.TryGetValue(path, out var left) && left == stamp;

    private static void Hand(Job job, Func<(long, DateTime), bool> seen)
    {
        _jobs.Add(job);
        var ui = Application.Current.Dispatcher;
        _writing = _writing.ContinueWith(_ =>
        {
            var (why, left) = PictureTurn.Save(job.Path, job.Turns, seen);
            if (why == null) _left[job.Path] = left;
            ui.BeginInvoke(() => Done(job, why, left));
        }, TaskScheduler.Default);
    }

    private static void Done(Job job, string? why, (long, DateTime) left)
    {
        _jobs.Remove(job);
        string name = Path.GetFileName(job.Path);
        if (why == null)
        {
            Log.Info($"Rotate: {name} saved, {job.Turns * 90}°");
            if (job.FromView) Record(job.Path, job.Turns);
            MediaPane.EveryTurned(job.Path, left.Item2.Ticks);
            return;
        }
        Log.Info($"Rotate: {name} not saved: {why}");
        if (job.FromView) MediaPane.EveryTurnRefused(job.Path, "Turned on screen only. " + why);
        else if (App.TestMode) Log.Info($"Test rotate message: {name}: {why}");
        else MessageBox.Show($"\"{name}\" couldn't be turned back.\n{why}", "Rotate", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>For Ctrl+Z and Redo: the same turn the other way, and again. Only while the file is still as FileHub left it.</summary>
    private static void Record(string path, int turns)
    {
        bool Back(int by)
        {
            if (!File.Exists(path)) return false;
            Hand(new(path, by, false), stamp => Ours(path, stamp));
            return true;
        }
        ActionHistory.Add($"Rotated \"{Path.GetFileName(path)}\"", _ => Back((4 - turns) % 4), _ => { if (Back(turns)) Record(path, turns); });
    }
}
