using System.IO;
using System.Net.Http;
using FileHub.Core.Pdf;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.Core.Update;

/// <summary>
/// FileHub looks for a newer FileHub on its GitHub releases, a few minutes after starting and then once a day, downloads and
/// checks it, and installs it at the next start (<see cref="UpdateSwap"/>) or when "Restart to update" is pressed. Hub →
/// Settings shows where it stands (<see cref="UI.Hub.UpdateCard"/>).
/// </summary>
internal static class Updater
{
    private const string Repo = "DontGoToCollege/FileHub";
    internal static readonly Version Own = UpdatePlan.ToVersion(App.Version)!;
    private static readonly SemaphoreSlim One = new(1);
    private static string? _busy, _problem;
    private static DateTime _checked;

    /// <summary>Raised (on any thread) when <see cref="Status"/> or <see cref="ReadyVersion"/> changed.</summary>
    public static event Action? Changed;

    /// <summary>The checked version waiting beside FileHub.exe.</summary>
    public static Version? ReadyVersion { get; private set; }
    public static bool Busy => _busy != null;

    public static string Status =>
        !UpdateFiles.Enabled ? "This copy of FileHub doesn't update itself." :
        _busy ?? _problem ??
        (ReadyVersion != null ? $"Version {ReadyVersion} is ready." :
        UpdateFiles.Note is { Mark: UpdateMark.Bad } bad ? $"Version {bad.Version} didn't work on this PC ({bad.Why}), so FileHub stays on this one until a newer one is out. Check now tries it again." :
        _checked == default ? "Not checked yet." : $"Up to date, checked at {_checked:t}.");

    /// <summary>This version has started: an update being tried has proved itself. Then the checks begin.</summary>
    public static void Started()
    {
        _ = Task.Run(async () =>
        {
            // on a busy disk the copy's look can take long: ask until it lets go, or it would stop this FileHub after 3 minutes
            while (!UpdateSwap.Settle()) await Task.Delay(500);
            if (!UpdateFiles.Enabled) return;
            try
            {
                var note = UpdateFiles.Note;
                bool proved = note is { Mark: UpdateMark.Trying } && note.Version == Own;
                if (proved) Log.Info($"Update: {Own} started well");
                if (proved || UpdateFiles.Step() == UpdateStep.CleanUp) UpdateFiles.CleanUp(note: note is { Mark: not UpdateMark.Bad });
                else File.Delete(UpdateFiles.Download);
                FindReady();
            }
            catch (Exception e) { Log.Warn($"Update: tidying up: {e.Message}"); }
            await Task.Delay(TimeSpan.FromMinutes(UpdateFiles.TestSource != null ? 0 : 5));
            while (true)
            {
                bool answered = !AppSettings.Current.General.KeepUpToDate || await CheckAsync(asked: false);
                await Task.Delay(TimeSpan.FromHours(answered ? 24 : 1));   // offline: again in an hour
            }
        });
    }

    private static void FindReady()
    {
        ReadyVersion = UpdateFiles.Note is { Mark: UpdateMark.Ready or UpdateMark.Held } n && UpdateFiles.VersionOf(UpdateFiles.New) == n.Version && n.Version > Own ? n.Version : null;
        Changed?.Invoke();
    }

    private static void Say(string? busy) { _busy = busy; Changed?.Invoke(); }

    /// <summary>The switch in Settings: off, a version already here waits for the button.</summary>
    public static void SetAutomatic(bool on)
    {
        AppSettings.Current.General.KeepUpToDate = on;
        AppSettings.Current.Save();
        try { if (ReadyVersion is { } v) UpdateFiles.Note = new(on ? UpdateMark.Ready : UpdateMark.Held, v); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"Update: {e.Message}"); }
    }

    /// <summary>Looks for a newer version and gets it. False when GitHub didn't answer. <paramref name="asked"/>: the user pressed
    /// Check now, which also tries a version again that didn't work.</summary>
    public static async Task<bool> CheckAsync(bool asked)
    {
        if (!UpdateFiles.Enabled || !await One.WaitAsync(0)) return true;
        bool answered = false;
        try
        {
            _problem = null;
            Say("Looking for a newer version…");
            var releases = await GitHubRelease.NewestAsync(Repo, UpdateFiles.TestSource ?? "https://api.github.com");
            answered = true;
            var (version, asset) = releases
                .Select(r => (Version: UpdatePlan.ToVersion(r.GetProperty("tag_name").GetString()), Asset: r.GetProperty("assets").EnumerateArray().FirstOrDefault(a => a.GetProperty("name").GetString() == "FileHub.exe")))
                .Where(x => x.Version != null && x.Asset.ValueKind != System.Text.Json.JsonValueKind.Undefined)
                .MaxBy(x => x.Version);
            _checked = DateTime.Now;
            Log.Info($"Update: this is {Own}, the newest is {version?.ToString() ?? "unknown"}");
            if (version == null || version <= Own || version == ReadyVersion) return true;
            if (!asked && UpdateFiles.Note is { Mark: UpdateMark.Bad } bad && bad.Version == version) return true;
            await GetAsync(version, asset);
        }
        catch (Exception e)
        {
            _problem = answered ? $"The update wasn't installed: {e.Message}" : $"Couldn't ask GitHub for the newest version: {e.Message}";
            Log.Warn("Update: " + _problem);
        }
        finally
        {
            try { File.Delete(UpdateFiles.Download); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            One.Release();
            _busy = null;
            FindReady();
        }
        return answered;
    }

    private static async Task GetAsync(Version version, System.Text.Json.JsonElement asset)
    {
        await GitHubRelease.DownloadAsync(asset, UpdateFiles.Download, t => { Say($"Version {version}: {char.ToLowerInvariant(t[0])}{t[1..]}"); UpdateFiles.Stage("downloading"); });
        if (UpdateFiles.VersionOf(UpdateFiles.Download) is var found && found != version) throw new InvalidOperationException($"the file for {version} says it is {found?.ToString() ?? "no program"}");
        UpdateFiles.Flush(UpdateFiles.Download);
        // from here on nothing says that a version is ready, until this one is
        if (UpdateFiles.Note is { Mark: not UpdateMark.Bad }) UpdateFiles.Note = null;
        try
        {
            File.Move(UpdateFiles.Download, UpdateFiles.New, true);
            UpdateFiles.Stage("checked");
            if (UpdateSwap.Probe(UpdateFiles.New) is { } why)
            {
                UpdateFiles.Note = new(UpdateMark.Bad, version, 0, why);
                throw new InvalidOperationException($"version {version} doesn't run on this PC: {why}");
            }
            UpdateFiles.KeepPrevious();
            UpdateFiles.Note = new(AppSettings.Current.General.KeepUpToDate ? UpdateMark.Ready : UpdateMark.Held, version);
        }
        catch { UpdateFiles.CleanUp(note: false); throw; }   // e.g. the drive is full: nothing of it stays
        Log.Info($"Update: {version} is ready");
        UpdateFiles.Stage("ready");
    }

    /// <summary>"Restart to update" (UI thread): null when FileHub is closing for it, else why it can't now.</summary>
    public static async Task<string?> RestartNow()
    {
        static List<UI.Explorer.ExplorerWindow> Windows() => App.Current.Windows.OfType<UI.Explorer.ExplorerWindow>().Where(w => w.IsLoaded && !w.IsSpare).ToList();
        // a field being typed in counts too; it's applied on the viewer's own thread, and only then is the PDF unsaved
        for (long until = Environment.TickCount64 + 5000; ; await Task.Delay(50))
        {
            foreach (var w in Windows()) w.CommitPdfs();
            if (!PdfDocs.Applying) break;
            if (Environment.TickCount64 > until) return "A change to a PDF is still being made. Try again when that's done.";
        }
        if (App.Exiting) return null;   // pressed twice, or closed meanwhile
        if (ReadyVersion is not { } version) return "There's no newer version ready.";
        if (Busy) return "FileHub is still looking for a newer version or getting it. Try again when that's done.";
        if (FileJob.Active.Count > 0 || VideoCropper.Working) return "FileHub is still working on files. Try again when that's done.";
        var windows = Windows();
        if (PdfDocs.AnyDirty) return "A PDF has changes that aren't saved. Save or discard them first.";
        try
        {
            UpdateFiles.KeepPrevious();
            UpdateFiles.Note = new(UpdateMark.Ready, version);
            string[] back = [.. windows.Count > 0 ? ["--show"] : new[] { "--tray" }, .. App.Current.Windows.OfType<UI.Hub.HubWindow>().Any() ? new[] { "--page", "general" } : []];
            UpdateSwap.HandOver(["--restart", .. back, .. App.TestMode ? new[] { "--test" } : []]);
        }
        catch (Exception e) { Log.Error("Update: restarting", e); return $"Couldn't restart: {e.Message}"; }
        Log.Info($"Restarting to update to {version}");
        App.ExitApp();
        return null;
    }
}
