using System.Diagnostics;
using System.IO;
using System.Text;

namespace FileHub.Core.Update;

/// <summary>
/// The files an update uses, all beside FileHub.exe: the download, the checked new exe, a copy of the version before and a
/// one-line note (<see cref="UpdateNote"/>). FileHub.exe itself is only ever replaced by one rename over it, so the name always
/// holds a whole program: the old one or the new one.
/// </summary>
internal static class UpdateFiles
{
    private static readonly string Dir = AppContext.BaseDirectory;
    public static readonly string Exe = Path.Combine(Dir, "FileHub.exe"), New = Path.Combine(Dir, "FileHub.new.exe"),
        Previous = Path.Combine(Dir, "FileHub.previous.exe"), Download = Path.Combine(Dir, "FileHub.download"), NoteFile = Path.Combine(Dir, "FileHub.update");

    private static readonly bool Testing = Environment.GetEnvironmentVariable("FILEHUB_INSTANCE") is { Length: > 0 },
        TestMode = Testing || Environment.GetCommandLineArgs().Contains("--test", StringComparer.OrdinalIgnoreCase);   // (App.TestMode isn't set yet at the first look)

    /// <summary>FILEHUB_UPDATE_FROM, test copies only: an address on this PC that answers in place of GitHub.</summary>
    public static readonly string? TestSource = Testing && Uri.TryCreate(Environment.GetEnvironmentVariable("FILEHUB_UPDATE_FROM"), UriKind.Absolute, out var u) && u.IsLoopback && !u.IsFile
        ? u.GetLeftPart(UriPartial.Authority) : null;

    /// <summary>Only FileHub.exe updates itself: never a test copy or a build folder (but for the test switch), an archived
    /// FileHub-0.3.200.exe, or the update's own copies.</summary>
    public static readonly bool Enabled = (TestMode ? TestSource != null : !IsBuildOutput(Dir))
        && string.Equals(Environment.ProcessPath, Exe, StringComparison.OrdinalIgnoreCase);

    /// <summary>Where a build puts its result. (Program.IsBuildCopy, which makes a copy a test copy, leaves dist out: publish.ps1 runs that one.)</summary>
    internal static bool IsBuildOutput(string dir) => Program.IsBuildCopy(dir)
        || new[] { @"\dist\", @"\publish\" }.Any(p => dir.EndsWith(p, StringComparison.OrdinalIgnoreCase));   // only the exe's own folder: D:\publish\Tools\FileHub is somebody's real copy

    public static Version? VersionOf(string file)
    {
        try { return File.Exists(file) ? UpdatePlan.ToVersion(FileVersionInfo.GetVersionInfo(file).FileVersion) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static UpdateNote? Note
    {
        get { try { return ReadNote(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; } }
        set
        {
            if (value == null) { Insist(() => File.Delete(NoteFile)); return; }
            string temp = NoteFile + ".tmp";
            try
            {
                using (var f = new FileStream(temp, FileMode.Create)) { f.Write(Encoding.UTF8.GetBytes(value.ToString())); f.Flush(true); }
                Insist(() => File.Move(temp, NoteFile, true));
            }
            finally { File.Delete(temp); }   // a full drive
        }
    }

    /// <summary>The new version hasn't settled in yet. A note that can't be read just now (being written or deleted) says nothing else.</summary>
    public static bool StillTrying
    {
        get { try { return ReadNote() is { Mark: UpdateMark.Trying }; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; } }
    }

    /// <summary>Read so that it can be replaced or deleted meanwhile: the watcher looks ten times a second.</summary>
    private static UpdateNote? ReadNote()
    {
        if (!File.Exists(NoteFile)) return null;
        try
        {
            using var r = new StreamReader(new FileStream(NoteFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return UpdateNote.Parse(r.ReadToEnd());
        }
        catch (FileNotFoundException) { return null; }
    }

    /// <summary>Tries for a few seconds: whoever has the note open (the watcher, a virus scanner) lets go soon.</summary>
    private static void Insist(Action work)
    {
        for (long until = Environment.TickCount64 + 5000; ; Thread.Sleep(50))
            try { work(); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && Environment.TickCount64 < until) { }
    }

    /// <summary>What the files say, asked of FileHub.exe as it is on disk now.</summary>
    public static UpdateStep Step() => VersionOf(Exe) is { } own ? UpdatePlan.Decide(own, VersionOf(New), File.Exists(Previous), Note, UpdateSwap.Watched, Platform.Paths.MovePending) : UpdateStep.None;

    /// <summary>A copy of FileHub.exe as it is now, whole and on the disk before it gets its name.</summary>
    public static void KeepPrevious()
    {
        if (File.Exists(Previous) && VersionOf(Previous) == VersionOf(Exe) && new FileInfo(Previous).Length == new FileInfo(Exe).Length) return;
        Copy(Exe, Download);
        Stage("copied");
        File.Move(Download, Previous, true);
    }

    public static void Copy(string from, string to)
    {
        File.Copy(from, to, true);
        Flush(to);
    }

    /// <summary>On the disk itself, so a power cut right after a rename can't leave a name with nothing behind it.</summary>
    public static void Flush(string file) { using var f = new FileStream(file, FileMode.Open, FileAccess.ReadWrite); f.Flush(true); }

    /// <summary>Puts <paramref name="with"/> in FileHub.exe's place with one rename. A program that's still closing holds the old
    /// one for a moment, so it tries again until <paramref name="seconds"/> are over.</summary>
    public static bool Replace(string with, double seconds)
    {
        for (long until = Environment.TickCount64 + (long)(seconds * 1000); ; Thread.Sleep(50))
            try { File.Move(with, Exe, true); return true; }
            catch (Exception e) when (e is IOException and not FileNotFoundException or UnauthorizedAccessException)
            {
                if (Environment.TickCount64 < until) continue;
                Platform.Log.Warn($"Update: couldn't replace FileHub.exe: {e.Message}");
                return false;
            }
    }

    /// <summary>Deletes what an update left, keeping the note that a version is bad. A copy that is still closing holds its file
    /// for a moment.</summary>
    public static void CleanUp(bool note)
    {
        if (note) Note = null;
        Stage("settled");
        foreach (var file in new[] { New, Previous, Download, NoteFile + ".tmp" })
            for (int i = 0; File.Exists(file); i++)
                try { File.Delete(file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (i == 100) { Platform.Log.Warn($"Update: {Path.GetFileName(file)} stays until the next start: {e.Message}"); break; }
                    Thread.Sleep(200);
                }
    }

    /// <summary>update-app.ps1 has FileHub killed here (FILEHUB_UPDATE_KILL, test copies only).</summary>
    public static void Stage(string name)
    {
        if (!Testing || Environment.GetEnvironmentVariable("FILEHUB_UPDATE_KILL") != name) return;
        File.WriteAllText(NoteFile + ".killed", name);   // tells the script it was reached
        Process.GetCurrentProcess().Kill();
    }
}
