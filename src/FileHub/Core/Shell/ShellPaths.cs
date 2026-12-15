using FileHub.Platform;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace FileHub.Core.Shell;

/// <summary>
/// Paths in every form Explorer takes ("shell:Downloads", "%USERPROFILE%\Music", "file:///C:/x", quoted), and
/// FileHub as Windows' program for opening folders.
/// </summary>
public static class ShellPaths
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHParseDisplayName(string name, IntPtr bc, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool SHGetPathFromIDListEx(IntPtr pidl, StringBuilder path, int cch, int flags);
    [DllImport("ole32.dll")] private static extern void CoTaskMemFree(IntPtr p);

    private const string ThisPcClsid = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";

    /// <summary>True for the shell's own names: "shell:…" and "::{CLSID}".</summary>
    public static bool IsShellName(string p) => p.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || p.StartsWith("::{");

    /// <summary>This PC under its shell names, which have no place on disk.</summary>
    public static bool IsThisPc(string raw)
    {
        string p = raw.Trim().Trim('"');
        return p.Equals(ThisPcClsid, StringComparison.OrdinalIgnoreCase) || p.Equals("shell:MyComputerFolder", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The folder or file on disk that <paramref name="raw"/> names, or null when it names nothing on disk
    /// (Control Panel, Recycle Bin) or nothing at all.</summary>
    public static string? Resolve(string raw)
    {
        string p = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
        if (p.Length == 0) return null;
        if (p.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(p, UriKind.Absolute, out var u) && u.IsFile) p = u.LocalPath;
        if (IsShellName(p))
        {
            if (SHParseDisplayName(p, IntPtr.Zero, out var pidl, 0, out _) != 0 || pidl == IntPtr.Zero) return null;
            try { var sb = new StringBuilder(32768); return SHGetPathFromIDListEx(pidl, sb, sb.Capacity, 0) ? sb.ToString() : null; }
            finally { CoTaskMemFree(pidl); }
        }
        if (p.Length == 2 && p[1] == ':') p += "\\";
        try { p = Path.GetFullPath(p); } catch { return null; }
        if (DriveState.IsAsleep(p)) return App.Index.Index.FindByPath(p) >= 0 ? p : null;   // a sleeping drive: the index answers, the disk stays asleep
        return Directory.Exists(p) || File.Exists(p) ? p : null;
    }

    // ------------------------------------------------------------------ FileHub opens folders for Windows

    public const string Verb = "openinfilehub";
    private static readonly string[] FolderClasses = { "Directory", "Drive" };   // not Folder: that includes Control Panel and other places FileHub can't show

    /// <summary>Makes FileHub (at its current path) the default way to open folders and drives for this user, or gives
    /// that back to Explorer. Per-user keys only (HKCU\Software\Classes), so it needs no admin rights and switching it
    /// off leaves Windows as it was.</summary>
    public static void SetFolderHandler(bool on)
    {
        if (on && !_guarded) _guarded = StartGuard();
        string exe = Environment.ProcessPath ?? "";
        foreach (var cls in FolderClasses)
        {
            try
            {
                if (on)
                {
                    using var shell = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{cls}\shell");
                    using (var v = shell.CreateSubKey(Verb)) v.SetValue("", "Open in FileHub");
                    using (var cmd = shell.CreateSubKey($@"{Verb}\command")) cmd.SetValue("", $"\"{exe}\" \"%1\"");
                    shell.SetValue("", Verb);
                }
                else
                {
                    using var shell = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{cls}\shell", writable: true);
                    if (shell == null) continue;
                    if (shell.GetValue("") as string == Verb) shell.DeleteValue("");
                    shell.DeleteSubKeyTree(Verb, throwOnMissingSubKey: false);
                }
            }
            catch (Exception e) { Platform.Log.Warn($"Folder handler ({cls}): {e.Message}"); }
        }
    }

    private static bool _guarded;

    /// <summary>A small PowerShell outside FileHub that waits for this process to end, however it ends (closed, crashed,
    /// killed), and then gives folders back to Explorer unless another FileHub is running. Without it a FileHub that
    /// crashed or won't start would leave every folder click trying to open it. It runs from cmd's "start /b", so its
    /// parent is gone at once and ending FileHub's process tree doesn't take the guard with it.</summary>
    private static bool StartGuard()
    {
        string script = $@"$ErrorActionPreference='SilentlyContinue'
try {{ (Get-Process -Id {Environment.ProcessId}).WaitForExit() }} catch {{}}
$m=$null; if ([Threading.Mutex]::TryOpenExisting('{SingleInstance.MutexName}',[ref]$m)) {{ $m.Dispose(); exit }}
foreach ($c in {string.Join(",", FolderClasses.Select(c => $"'{c}'"))}) {{
  $s=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey(""Software\Classes\$c\shell"",$true)
  if ($s) {{ if ($s.GetValue('') -eq '{Verb}') {{ $s.DeleteValue('') }}; $s.DeleteSubKeyTree('{Verb}',$false); $s.Close() }}
}}";
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                $"/c start \"\" /b powershell.exe -NoProfile -NonInteractive -EncodedCommand {encoded}") { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
            return true;
        }
        catch (Exception e) { Platform.Log.Warn($"Folder handler guard: {e.Message}"); return false; }
    }

    /// <summary>Keeps this exe's folder on the user's PATH, so scripts, cmd and PowerShell can start plain "FileHub.exe" the
    /// way they start explorer.exe, wherever the exe sits. Per-user, no admin; run every start, so a moved exe swaps its old
    /// folder (remembered in HKCU\Software\FileHub OnPath) for the new one and a fresh computer is right after one run.
    /// (Per-user App Paths, tried in 0.3.73, is ignored by ShellExecute on Windows 11.)</summary>
    public static void PutOnPath()
    {
        string dir = Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? "";
        if (dir.Length == 0) return;
        try
        {
            Registry.CurrentUser.DeleteSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\FileHub.exe", throwOnMissingSubKey: false);
            using var env = Registry.CurrentUser.CreateSubKey("Environment");
            using var mine = Registry.CurrentUser.CreateSubKey(@"Software\FileHub");
            static bool Same(string a, string b) => string.Equals(a.Trim().TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            // keep %VARS% unexpanded and the value's kind, so the rest of PATH comes back exactly as it was
            string raw = env.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
            var kind = raw.Length > 0 ? env.GetValueKind("Path") : RegistryValueKind.ExpandString;
            var parts = raw.Split(';').ToList();
            int count = parts.Count;
            if (mine.GetValue("OnPath") is string old && !Same(old, dir)) parts.RemoveAll(p => Same(p, old));
            bool changed = parts.Count != count;
            if (!parts.Any(p => Same(p, dir))) { parts.RemoveAll(p => p.Length == 0); parts.Add(dir); changed = true; }
            mine.SetValue("OnPath", dir);
            if (!changed) return;
            env.SetValue("Path", string.Join(";", parts), kind);
            Platform.Log.Info("Added to user PATH: " + dir);
            // tell Explorer, so programs started from now on see it (ones already running keep their old PATH)
            Task.Run(() => SendMessageTimeout((IntPtr)0xFFFF, 0x1A, IntPtr.Zero, "Environment", 2, 1000, out _));
        }
        catch (Exception e) { Platform.Log.Warn("User PATH: " + e.Message); }
    }

    /// <summary>Re-reads the environment from the registry, as Explorer does when Windows announces a change, so programs
    /// FileHub starts see a PATH (or other variable) changed since FileHub started. Machine values first, the user's over them.</summary>
    // shortcut: variables deleted from the registry stay set until FileHub restarts; clear them too if that ever matters
    public static void RefreshEnvironment()
    {
        try
        {
            using var machine = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment");
            using var user = Registry.CurrentUser.OpenSubKey("Environment");
            foreach (var key in new[] { machine, user })
                foreach (var name in key?.GetValueNames() ?? Array.Empty<string>())
                    if (name is not ("Path" or "PATH" or "USERNAME") && key!.GetValue(name) is string v)   // machine USERNAME is "SYSTEM"
                        Environment.SetEnvironmentVariable(name, v);   // GetValue expands %VARS%
            var paths = new[] { machine, user }.Select(k => k?.GetValue("Path") as string ?? "").Where(p => p.Length > 0);
            Environment.SetEnvironmentVariable("PATH", string.Join(";", paths));
        }
        catch (Exception e) { Platform.Log.Warn("Environment refresh: " + e.Message); }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);
}
