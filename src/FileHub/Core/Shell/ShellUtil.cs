using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>Launching, "open with", properties, terminals, and other shell verbs.</summary>
public static class ShellUtil
{
    /// <summary>Opens a file with FileHub's own association override if present, otherwise the Windows default.</summary>
    /// <summary>Opens the item on its own STA thread: on a sleeping hard drive the check and ShellExecute wait seconds for it to spin up, which froze the window.</summary>
    public static void Open(string path, IntPtr hwnd = default)
    {
        var t = new Thread(() => OpenNow(path, hwnd)) { IsBackground = true, Name = "Open" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    private static void OpenNow(string path, IntPtr hwnd)
    {
        try
        {
            var opened = FileOpenLog.Program(path);   // before File.Exists can wake the drive
            bool file = false;
            if (File.Exists(path))
            {
                file = true;
                string ext = FileTypes.ExtensionOf(path);
                // another program playing it would be heard: a test copy never opens sound or video outside FileHub
                if (App.TestMode && (FileTypes.IsIn("audio", ext) || FileTypes.IsIn("video", ext))) { Log.Info("Test open (not played): " + Path.GetFileName(path)); return; }
                if (ext.Length > 0 && AppSettings.Current.Associations.TryGetValue(ext, out var program) && !string.IsNullOrWhiteSpace(program))
                {
                    var started = Process.Start(new ProcessStartInfo(program, "\"" + path + "\"") { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) });   // the file's folder, as Explorer
                    opened(started?.SafeHandle);
                    return;
                }
            }
            Execute(path, "open", null, hwnd, started: file ? opened : null);   // a folder isn't a file open
        }
        catch (Exception ex) { Log.Warn("Open failed for " + path + ": " + ex.Message); }
    }

    /// <summary>The folder a program starts in: its own (for a shortcut, its program's; a shortcut's "Start in" still wins).
    /// Without it the program gets FileHub's folder, and one that loads its files from there fails (OBS: "Failed to load locale").</summary>
    public static string? StartFolder(string path)
    {
        path = Environment.ExpandEnvironmentVariables(path);
        if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) path = Programs.LinkTargets(path).FirstOrDefault() ?? "";
        var folder = Path.GetDirectoryName(path);
        return Directory.Exists(folder) ? folder : KnownFolders.Profile;   // a bare name ("cmd.exe"): your own folder, as Windows' Start menu does
    }

    public static void OpenWith(string path, IntPtr hwnd = default)
    {
        if (App.TestMode) { Log.Info("Test open with: " + Path.GetFileName(path)); return; }   // the dialog would be the owner's to close
        Execute(path, "openas", null, hwnd, Native.SEE_MASK_INVOKEIDLIST);
    }

    public static void ShowProperties(string path, IntPtr hwnd = default) => Execute(path, "properties", null, hwnd, Native.SEE_MASK_INVOKEIDLIST);

    public static void RunAsAdmin(string path, IntPtr hwnd = default) => Execute(path, "runas", null, hwnd);

    public static bool Execute(string file, string? verb, string? args, IntPtr hwnd = default, uint extraMask = 0,
        Action<Microsoft.Win32.SafeHandles.SafeProcessHandle?>? started = null)
    {
        var info = new Native.SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<Native.SHELLEXECUTEINFO>(),
            fMask = Native.SEE_MASK_NOASYNC | extraMask | (started != null ? Native.SEE_MASK_NOCLOSEPROCESS : 0u),
            hwnd = hwnd,
            lpVerb = verb,
            lpFile = file,
            lpParameters = args,
            lpDirectory = Directory.Exists(file) ? file : StartFolder(file),
            nShow = Native.SW_SHOWNORMAL,
        };
        var sw = Stopwatch.StartNew();
        bool ok = Native.ShellExecuteExW(ref info);
        if (!ok) Log.Warn($"ShellExecuteEx({verb}) failed for {file}: {Marshal.GetLastWin32Error()}");
        if (ok) started?.Invoke(new Microsoft.Win32.SafeHandles.SafeProcessHandle(info.hProcess, ownsHandle: true));
        if (sw.ElapsedMilliseconds > 300) Log.Info($"Slow open: ShellExecuteEx({verb}) took {sw.ElapsedMilliseconds} ms for {file}");
        return ok;
    }

    /// <summary>A "wt.exe" pin while Windows Terminal isn't installed opens (and shows the icon of) Windows PowerShell.</summary>
    public static string TerminalTarget(string path) =>
        path.Equals("wt.exe", StringComparison.OrdinalIgnoreCase) && !File.Exists(Environment.ExpandEnvironmentVariables(@"%LOCALAPPDATA%\Microsoft\WindowsApps\wt.exe")) ? "powershell.exe" : path;

    public static void OpenTerminal(string folder)
    {
        string cmd = AppSettings.Current.Explorer.TerminalCommand;
        if (string.IsNullOrWhiteSpace(cmd)) cmd = "wt.exe -d \"%1\"";
        var (exe, args) = SplitCommand(cmd.Replace("%1", folder));
        try { Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true, WorkingDirectory = folder }); }
        catch
        {
            try { Process.Start(new ProcessStartInfo("powershell.exe") { UseShellExecute = true, WorkingDirectory = folder }); }   // no Windows Terminal: PowerShell, like the Terminal pin
            catch (Exception ex) { Log.Warn("OpenTerminal failed: " + ex.Message); }
        }
    }

    public static void OpenInWindowsExplorer(string path)
    {
        Platform.ExplorerTakeover.LetNextOpen();
        try
        {
            if (File.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
            else Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Warn("Explorer launch failed: " + ex.Message); }
    }

    /// <summary>Runs a user-defined custom menu command with %1 / %D / %N / %* placeholders expanded.</summary>
    public static void RunCustom(CustomMenuItem item, IReadOnlyList<string> selection, string? folder)
    {
        string first = selection.Count > 0 ? selection[0] : folder ?? string.Empty;
        string dir = selection.Count > 0 ? (Directory.Exists(first) ? first : Path.GetDirectoryName(first) ?? string.Empty) : folder ?? string.Empty;
        string all = string.Join(" ", selection.Select(s => "\"" + s + "\""));
        string Expand(string s) => s.Replace("%*", all).Replace("%1", first).Replace("%D", dir).Replace("%d", dir).Replace("%N", Path.GetFileName(first)).Replace("%n", Path.GetFileName(first));
        string exe = Environment.ExpandEnvironmentVariables(Expand(item.Command));
        string args = Environment.ExpandEnvironmentVariables(Expand(item.Arguments));
        try
        {
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = true, WorkingDirectory = Directory.Exists(dir) ? dir : StartFolder(exe) };
            if (item.RunAsAdmin) psi.Verb = "runas";
            Process.Start(psi);
        }
        catch (Exception ex) { Log.Warn($"Custom command '{item.Label}' failed: {ex.Message}"); }
    }

    public static (string exe, string args) SplitCommand(string command)
    {
        command = command.Trim();
        if (command.StartsWith('"'))
        {
            int end = command.IndexOf('"', 1);
            if (end > 0) return (command[1..end], command[(end + 1)..].Trim());
        }
        int sp = command.IndexOf(' ');
        return sp < 0 ? (command, string.Empty) : (command[..sp], command[(sp + 1)..].Trim());
    }

    private static readonly object StartupLock = new();
    private static string StartupTaskName => "FileHub (" + Environment.UserName + ")";
    private const string StartupTaskMark = "FileHub logon task 1";   // raise when the XML changes, so older tasks get rewritten

    /// <summary>
    /// Starts FileHub as the owner signs in. A Task Scheduler logon task runs with the sign-in itself; a Run-key entry
    /// waits behind Windows' startup delay (FileHub came up 28 s after sign-in that way on 2026-12-11). Where the task
    /// can't be made (it needs admin rights) the Run key is used. Off the UI thread: the scheduler service can be slow to answer.
    /// </summary>
    public static void SetStartWithWindows(bool enable) => Task.Run(() =>
    {
        lock (StartupLock)
        {
            bool task = false;
            try
            {
                dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
                svc.Connect();
                dynamic root = svc.GetFolder("\\");
                string? current = null;
                try { current = root.GetTask(StartupTaskName).Xml; } catch (Exception) { }   // no task: FileNotFoundException, not a COMException
                if (enable)
                {
                    string exe = System.Security.SecurityElement.Escape(Environment.ProcessPath!);
                    if (current == null || !current.Contains(StartupTaskMark) || !current.Contains("<Command>" + exe + "</Command>"))
                    {
                        root.RegisterTask(StartupTaskName, LogonTaskXml(exe), 6 /* CREATE_OR_UPDATE */, null, null, 3 /* INTERACTIVE_TOKEN */, null);
                        Log.Info("Start with Windows: logon task registered");
                    }
                    task = true;
                }
                else if (current != null) root.DeleteTask(StartupTaskName, 0);
            }
            catch (Exception ex) { if (enable) Log.Warn("Start with Windows: no logon task (" + ex.Message + "), using the Run key"); }
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                if (key == null) return;
                if (enable && !task) key.SetValue("FileHub", "\"" + Environment.ProcessPath + "\" --tray");
                else key.DeleteValue("FileHub", false);
            }
            catch (Exception ex) { Log.Warn("Startup registration failed: " + ex.Message); }
        }
    });

    // normal priority (the scheduler's default 7 is below normal, CPU and disk), no battery rules, never stopped
    private static string LogonTaskXml(string exe)
    {
        string user = System.Security.SecurityElement.Escape(System.Security.Principal.WindowsIdentity.GetCurrent().Name);
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>{StartupTaskMark}: starts FileHub in the background as you sign in.</Description></RegistrationInfo>
              <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{user}</UserId></LogonTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>{user}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>4</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>{exe}</Command><Arguments>--tray --logon</Arguments></Exec></Actions>
            </Task>
            """;
    }

    public static bool IsDarkSystemTheme()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }

    public static void Shutdown(string what)
    {
        try
        {
            switch (what)
            {
                case "lock": Native.LockWorkStation(); break;
                case "sleep": Native.SetSuspendState(false, false, false); break;
                case "hibernate": Native.SetSuspendState(true, false, false); break;
                case "restart": Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0") { UseShellExecute = false, CreateNoWindow = true }); break;
                case "shutdown": Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 0") { UseShellExecute = false, CreateNoWindow = true }); break;
                case "signout": Native.ExitWindowsEx(0, 0); break;
            }
        }
        catch (Exception ex) { Log.Warn("Power action failed: " + ex.Message); }
    }
}
