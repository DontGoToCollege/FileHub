using System.Diagnostics;
using System.IO;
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
