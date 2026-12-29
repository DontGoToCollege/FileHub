using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>
/// mpv's side of FileHub's video player: its config folder (<c>FileHub-Data\mpv</c>, with the pinned uosc built into
/// FileHub written to <c>scripts\</c> and <c>fonts\</c>), uosc's options themed from FileHub, and the self-test a new mpv
/// must pass before it replaces the one in the library (media viewer plan, section 5).
/// </summary>
public static class Mpv
{
    public static string ConfigDir => Path.Combine(Paths.DataDir, "mpv");
    /// <summary>Where the viewer's Screenshot saves: Windows' own screenshots folder.</summary>
    public static string ScreenshotDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");

    /// <summary>Where a subtitle from uosc's "Search online" is downloaded, before it's moved beside its video.</summary>
    public static string SubtitleDir => Path.GetFullPath(Path.Combine(ConfigDir, "subtitle-downloads"));

    /// <summary>Where a subtitle the server calls <paramref name="name"/> is saved: in <see cref="SubtitleDir"/> whatever that
    /// says (the name is an uploader's), or null when it isn't a subtitle's name.</summary>
    internal static string? SubtitlePath(string name)
    {
        name = string.Concat(Path.GetFileName(name).Split(Path.GetInvalidFileNameChars())).Trim().TrimEnd('.');
        return Path.GetExtension(name).ToLowerInvariant() is ".srt" or ".ass" or ".ssa" or ".sub" or ".vtt" or ".smi" ? Path.Combine(SubtitleDir, name) : null;
    }

    // a subtitle is small: more than this is refused (the test hook swaps in made-up answers)
    internal static HttpClient SubtitleWeb = NewSubtitleWeb(new HttpClientHandler());
    internal static HttpClient NewSubtitleWeb(HttpMessageHandler h) => new(h) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 5 * 1024 * 1024 };

    /// <summary>Downloads an OpenSubtitles file into <see cref="SubtitleDir"/>. FileHub does this itself: uosc's helper writes
    /// to whatever path the server's file name makes, anywhere on the PC.</summary>
    public static async Task<(string File, int Remaining, int Total, string? ResetTime)> DownloadSubtitleAsync(int id, string apiKey, string agent)
    {
        using var ask = new HttpRequestMessage(HttpMethod.Post, "https://api.opensubtitles.com/api/v1/download") { Content = JsonContent.Create(new { file_id = id }) };
        ask.Headers.Add("Api-Key", apiKey);
        ask.Headers.Add("Accept", "application/json");
        ask.Headers.TryAddWithoutValidation("User-Agent", agent);
        using var answer = await SubtitleWeb.SendAsync(ask);
        answer.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
        var d = json.RootElement;
        var link = new Uri(d.GetProperty("link").GetString()!);
        if (link.Scheme != Uri.UriSchemeHttps) throw new IOException("the download link isn't https");
        string name = d.GetProperty("file_name").GetString()!, to = SubtitlePath(name) ?? throw new IOException("not a subtitle's name: " + name);
        using var get = new HttpRequestMessage(HttpMethod.Get, link);
        get.Headers.TryAddWithoutValidation("User-Agent", agent);
        using var file = await SubtitleWeb.SendAsync(get);
        file.EnsureSuccessStatusCode();
        Directory.CreateDirectory(SubtitleDir);
        await System.IO.File.WriteAllBytesAsync(to, await file.Content.ReadAsByteArrayAsync());
        int left = d.GetProperty("remaining").GetInt32();
        return (to, left, left + d.GetProperty("requests").GetInt32(), d.GetProperty("reset_time").GetString());
    }

    /// <summary>Moves a downloaded subtitle beside its video, under a free name, and says where it is now: the download itself
    /// when it can't be moved there (a read-only folder).</summary>
    public static string KeepSubtitle(string from, string video)
    {
        string name = Path.GetFileName(from);
        try
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(video))!;
            if (Path.Exists(Path.Combine(dir, name))) name = FastCopy.FreeName(name, false, n => Path.Exists(Path.Combine(dir, n)));
            File.Move(from, Path.Combine(dir, name));   // never replaces
            return Path.Combine(dir, name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("Subtitle not saved beside the video: " + e.Message); return from; }
    }

    /// <summary>uosc's <c>color</c> option from FileHub's theme, set on the UI thread (VideoHost) and written at each mpv start.</summary>
    public static volatile string UoscColors = "";

    /// <summary>uosc's options: FileHub's colours, its own buttons in the controls bar (they send <c>script-message filehub
    /// &lt;cmd&gt;</c>; Back and the Full window toggle follow <c>user-data/filehub/full</c>), exact seeks, and nothing
    /// that needs mpv's own window (top bar, window border, its fullscreen) or uosc's open-file and main menus.</summary>
    public static string UoscConf => $"""
        # Written by FileHub before each mpv start (changes here are replaced). Your own uosc options go in mpv.conf as
        # script-opts-append=uosc-<option>=<value>, which win over this file.
        color={UoscColors}
        opacity=timeline=0.85,speed=0.6,menu=0.97,submenu=0.5,curtain=0.6,tooltip=0.95
        controls=<user-data/filehub/full>command:arrow_back:script-message filehub back?Back to files,gap,command:skip_previous:script-message filehub prev?Previous file,play-pause,command:skip_next:script-message filehub next?Next file,gap,<video,audio>command:speed:script-binding uosc/speed?Speed,<video,audio>subtitles,<has_many_audio>audio,<has_many_video>video,<has_many_edition>editions,gap,space,<has_audio>cycle:volume_up:mute:no/yes=volume_off!?Mute,<has_audio>volume-bar,gap,loop-file,gap,<!user-data/filehub/preview>command:crop:script-message filehub crop?Crop,command:folder_open:script-message filehub showinfolder?Show in folder,command:open_in_new:script-message filehub openwith?Open with…,<!user-data/filehub/full>command:open_in_full:script-message filehub full?Full window,command:fullscreen:script-message filehub fullscreen?Fullscreen ({FileHub.Core.Keys.AreaKeys.Pretty(FileHub.Core.Keys.AreaKeys.Shown(FileHub.Core.Keys.AreaKeys.ForButton(FileHub.Core.Keys.Area.Video, "viewerfullscreen")!))}),<user-data/filehub/full>command:close_fullscreen:script-message filehub full?Back to files
        timeline_step=5!
        top_bar=never
        volume=none
        disable_elements=window_border,top_bar,idle_indicator
        """;

    private static readonly object WriteLock = new();
    private static string? _written;

    /// <summary>Writes the built-in scripts and fonts once per FileHub version (users' own files beside them stay), and
    /// uosc's options (<paramref name="uoscConf"/>, FileHub's theme and buttons) whenever they change.</summary>
    public static void WriteConfig(string? uoscConf = null)
    {
        lock (WriteLock)
        {
            string dir = ConfigDir, stamp = Path.Combine(dir, "filehub-assets.txt");
            Directory.CreateDirectory(dir);
            if (_written != App.Version && (!File.Exists(stamp) || File.ReadAllText(stamp).Trim() != App.Version))
            {
                var asm = typeof(Mpv).Assembly;
                foreach (var name in asm.GetManifestResourceNames().Where(n => n.StartsWith("mpv/")))
                {
                    string to = Path.Combine(dir, name[4..].Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    using var from = asm.GetManifestResourceStream(name)!;
                    using var f = File.Create(to);
                    from.CopyTo(f);
                }
                File.WriteAllText(stamp, App.Version);
            }
            _written = App.Version;
            if (uoscConf != null)
            {
                string opts = Path.Combine(dir, "script-opts", "uosc.conf");
                Directory.CreateDirectory(Path.GetDirectoryName(opts)!);
                if (!File.Exists(opts) || File.ReadAllText(opts) != uoscConf) File.WriteAllText(opts, uoscConf);
            }
        }
    }

    /// <summary>Runs a fresh mpv in <paramref name="folder"/> three ways (version, a built-in test pattern, then with
    /// FileHub's scripts loaded and warnings shown); null when it passed, else what failed.</summary>
    public static string? SelfTest(string folder)
    {
        string exe = Path.Combine(folder, "mpv.exe");
        WriteConfig();
        var (code, output) = Run(exe, "--version");
        if (code != 0 || !output.Contains("mpv"))
            return code == unchecked((int)0xC0000135) ? "mpv needs the Microsoft Visual C++ runtime, which isn't installed" : $"mpv --version failed ({code})";
        const string pattern = "--vo=null --ao=null --frames=1 av://lavfi:testsrc=size=64x64:duration=1";
        (code, _) = Run(exe, "--no-config " + pattern);
        if (code != 0) return $"mpv couldn't play its test pattern ({code})";
        (code, output) = Run(exe, $"--config-dir=\"{ConfigDir}\" --msg-level=all=warn --terminal=yes " + pattern);
        var bad = output.Split('\n').FirstOrDefault(l => l.Contains("uosc", StringComparison.OrdinalIgnoreCase));
        if (code != 0 || bad != null) return $"mpv with FileHub's controls failed ({code}): {bad?.Trim()}";
        return null;
    }

    private static (int code, string output) Run(string exe, string args)
    {
        var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        string output = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(20_000)) { try { p.Kill(true); } catch { } return (-1, "timed out"); }
        return (p.ExitCode, output + err.Result);
    }
}
