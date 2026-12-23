using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace FileHub.Core.Shell;

/// <summary>What a line typed in the address bar means: a place first, and only when there's no such place a program ("cmd", "code ."),
/// looked up in App Paths and on PATH, never in the open folder or FileHub's working folder.</summary>
public static class AddressBar
{
    /// <summary>ProgramHere: a program file in the open folder, typed by its name; it's shown, not run. Address: a web address or a
    /// name Windows knows ("shell:…", "ms-settings:…"). Command: no such place; Target is the first word, Args the rest.</summary>
    public enum Kind { Folder, File, ProgramHere, Address, Command }

    /// <param name="open">The open folder, or null in a virtual one (search, This PC, phone, zip).</param>
    /// <param name="isFile">Whether a file is there; true: in the open folder.</param>
    public static (Kind Kind, string Target, string Args) Read(string typed, string? open, Func<string, bool> isFolder, Func<string, bool, bool> isFile)
    {
        string text = Environment.ExpandEnvironmentVariables(typed.Trim());
        string place = text.Length > 2 && text[0] == '"' && text.IndexOf('"', 1) == text.Length - 1 ? text[1..^1] : text;
        bool drive = place.Length > 1 && place[1] == ':';
        if (drive ? place.Length == 2 || place[2] is '\\' or '/' : Path.IsPathRooted(place))
        {
            if (isFolder(place)) return (Kind.Folder, place, "");
            if (isFile(place, false)) return (Kind.File, place, "");
        }
        else if (!drive && open != null && NamesAPlace(place))
        {
            string here = Path.GetFullPath(Path.Combine(open, place));
            if (isFolder(here)) return (Kind.Folder, here, "");
            // "cmd.exe" planted in a downloaded folder must not run because its name was typed
            if (isFile(here, true)) return (Runs(here) ? Kind.ProgramHere : Kind.File, here, "");
        }
        if (text.StartsWith("::") || text.IndexOf(':') is > 1 and var colon && text.AsSpan(0, colon).IndexOfAnyExcept(SchemeLetters) < 0) return (Kind.Address, text, "");
        if (text.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) return (Kind.Address, "http://" + text, "");
        var (word, args) = ShellUtil.SplitCommand(text);
        return (Kind.Command, word, args);
    }

    private static readonly System.Buffers.SearchValues<char> SchemeLetters = System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789+-.");

    /// <summary>Windows drops dots and spaces at the end of a name, so "code ." would find a folder called "code".</summary>
    private static bool NamesAPlace(string name)
        => name.IndexOfAny(['"', '<', '>', '|', '*', '?', ':', '\0']) < 0 && name.Split('\\', '/').All(s => s is "." or ".." || s.Length == 0 || s[^1] is not ('.' or ' '));

    private static string[] Endings => (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    private static bool Runs(string file) => Core.Search.FileTypes.IsIn("executable", Core.Search.FileTypes.ExtensionOf(file)) || Typed(file);
    private static bool Typed(string name) => Path.GetExtension(name) is { Length: > 1 } ext && (Endings.Contains(ext, StringComparer.OrdinalIgnoreCase) || ext.Equals(".cpl", StringComparison.OrdinalIgnoreCase));

    /// <summary>The program's full path from App Paths, then the PATH folders; null when neither has it.</summary>
    public static string? FindProgram(string word) => FindProgram(word, AppPath, (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'),
        p => Platform.DriveState.IsAsleep(p) ? App.Index.Index.FindByPath(p) >= 0 : File.Exists(p));

    internal static string? FindProgram(string word, Func<string, string?> appPath, IEnumerable<string> folders, Func<string, bool> exists)
    {
        if (word.Length == 0 || word.IndexOfAny(['\\', '/', ':', '"', '<', '>', '|', '*', '?']) >= 0) return null;
        bool typed = Typed(word);
        if (Clean(appPath(typed ? word : word + ".exe")) is { } listed && exists(listed)) return listed;
        var names = typed ? [word] : Endings.Select(e => word + e.ToLowerInvariant()).ToArray();
        foreach (var folder in folders.Select(Clean))
            if (folder != null && names.Select(n => Path.Combine(folder, n)).FirstOrDefault(exists) is { } found) return found;
        return null;
    }

    /// <summary>A registry or PATH entry as a full path; null for "", "." and the like, which mean the working folder.</summary>
    private static string? Clean(string? raw)
    {
        string p = Environment.ExpandEnvironmentVariables((raw ?? "").Trim().Trim('"'));
        return Path.IsPathFullyQualified(p) ? p : null;
    }

    private static string? AppPath(string name)
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            try
            {
                using var key = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + name);
                if (key?.GetValue("") is string { Length: > 0 } path) return path;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return null;
    }

    /// <summary>Starts it the ordinary way (never as administrator) with <paramref name="folder"/> as its working folder.</summary>
    public static void Start(string program, string args, string folder)
    {
        // Terminal opens in its own start folder unless told otherwise
        if (args.Length == 0 && Path.GetFileName(program).Equals("wt.exe", StringComparison.OrdinalIgnoreCase)) args = "-d .";
        Platform.Log.Info($"Address bar: {program} started in {folder}");
        Process.Start(new ProcessStartInfo(program, args)
        {
            UseShellExecute = true, WorkingDirectory = folder, WindowStyle = App.TestMode ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal,
        })?.Dispose();
    }
}
