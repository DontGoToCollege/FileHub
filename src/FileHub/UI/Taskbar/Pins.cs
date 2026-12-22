using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.Platform;
using Microsoft.Win32;

namespace FileHub.UI.Taskbar;

/// <summary>
/// Pinned apps. Each pin holds its place on the bar: while the app has no window it shows as a button that starts it,
/// otherwise its windows take that place. A window belongs to a pin when their AppUserModelIDs match (Store apps,
/// browsers) or, for a pin without one, when they run the same program. The first time, the pins are copied from
/// Windows' own taskbar (its pinned shortcuts, in the order Windows keeps them).
/// </summary>
public static class Pins
{
    public static List<TaskItem> All { get; private set; } = new();
    private static TaskbarSettings S => AppSettings.Current.Taskbar;
    private static readonly string WindowsPins = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

    /// <param name="later">At start: the bar comes up first and the pins follow, as each one asks the disk and the shell.</param>
    public static void Load(bool later = false)
    {
        if (S.Pins == null) { S.Pins = ImportFromWindows(); AppSettings.Current.Save(); Log.Info($"Taskbar: {S.Pins.Count} pins copied from Windows' taskbar"); }
        var paths = S.Pins.ToList();
        if (!later) { Show(paths, Read(paths)); return; }
        Sta(() =>
        {
            var read = StartupLog.Timed("taskbar pins read", () => Read(paths));
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (!TaskbarManager.Running) return;
                if (S.Pins!.SequenceEqual(paths)) { Show(paths, read); TaskbarManager.SyncTasks(); }
                else Load();   // pinned or unpinned meanwhile
            });
        });
    }

    private static List<(string Path, TaskItem? Item)> Read(List<string> paths) =>
        paths.Select(p => Newest(p)).Select(n => (n, Make(n, icon: false))).ToList();

    private static void Show(List<string> was, List<(string Path, TaskItem? Item)> read)
    {
        // a pinned Discord-style program moved to its new version's folder since: pin that one (else it shows as a second icon)
        for (int i = 0; i < was.Count; i++)
            if (read[i].Path is var n && n != was[i]) { Rekey(OrderKey(was[i]), OrderKey(n)); Log.Info($"Taskbar pin {was[i]} -> {n}"); S.Pins![i] = n; AppSettings.Current.Save(); }
        All = read.Where(r => r.Item != null).Select(r => r.Item!).ToList();
        // icons after the bar is up: the shell took 4.5 s for them once at sign-in, with the whole window waiting (0.3.140)
        var pins = All;
        Sta(() =>
        {
            foreach (var pin in pins)
            {
                var img = ShellImaging.FromShell(pin.PinPath!, 32, Native.SIIGBF_ICONONLY);
                if (img != null) System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => pin.Icon = img);
            }
        });
    }

    private static void Sta(ThreadStart work)
    {
        var t = new Thread(work) { IsBackground = true, Name = "FileHub.Pins" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    /// <summary>Windows' pinned shortcuts: the ones its Taskband\Favorites list names, in that order (the pinned folder
    /// also keeps shortcuts from pins long gone). A named shortcut that isn't in that folder is looked for in the Start menu.</summary>
    private static List<string> ImportFromWindows()
    {
        string order = "";
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband");
            if (k?.GetValue("Favorites") is byte[] b) order = Encoding.Unicode.GetString(b) + Encoding.Unicode.GetString(b.Skip(1).ToArray());   // names sit at even or odd offsets
        }
        catch (Exception e) { Log.Warn("Taskbar pins order: " + e.Message); }
        // shortcuts in the pinned folder first, then the Start menu's; each name once, kept if Windows' list names it
        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[] { WindowsPins, Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu) })
            if (Directory.Exists(root))
                try { foreach (var f in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories)) byName.TryAdd(Path.GetFileName(f), f); } catch { }
        return byName
            .Select(kv => (Path: kv.Value, At: order.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase)))
            .Where(x => x.At >= 0).OrderBy(x => x.At).Select(x => x.Path).ToList();
    }

    /// <summary>A pin button for a shortcut, program or shell:AppsFolder entry; null if it's gone.</summary>
    private static TaskItem? Make(string path) => Make(path, icon: true);

    private static TaskItem? Make(string path, bool icon)
    {
        try
        {
            string exe = path, appId = "", name = Path.GetFileNameWithoutExtension(path);
            if (path.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase)) { appId = path[17..]; exe = ""; name = AppsFolderName(path) ?? appId; }
            else if (!File.Exists(path)) return null;
            else if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                var link = (JumpList.IShellLinkW)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))!)!;
                try
                {
                    ((JumpList.IPersistFile)link).Load(path, 0);
                    var sb = new StringBuilder(1024);
                    link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                    exe = sb.ToString();
                    var store = (Native.IPropertyStore)link;
                    var key = new Native.PROPERTYKEY(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
                    if (store.GetValue(ref key, out var pv) == 0)
                    {
                        try { if (Native.PropVariantToStringAlloc(ref pv, out IntPtr s) == 0) { appId = Marshal.PtrToStringUni(s) ?? ""; Native.CoTaskMemFree(s); } }
                        finally { Native.PropVariantClear(ref pv); }
                    }
                }
                finally { Marshal.ReleaseComObject(link); }
            }
            else name = AppName(path);
            return new TaskItem { IsPin = true, PinPath = path, Title = name, Exe = exe, AppId = appId, Icon = icon ? ShellImaging.FromShell(path, 32, Native.SIIGBF_ICONONLY) : null };
        }
        catch (Exception e) { Log.Warn($"Taskbar pin {path}: {e.Message}"); return null; }
    }

    private static string? AppsFolderName(string path)
    {
        try { return Type.GetTypeFromProgID("Shell.Application") is { } t && Activator.CreateInstance(t) is { } sh ? (string?)((dynamic)sh).NameSpace(path)?.Title : null; }
        catch { return null; }
    }

    /// <summary>The program's own name (its file description, e.g. "Claude"), else its file name.</summary>
    public static string AppName(string exe)
    {
        try { if (System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileDescription is { Length: > 0 } d) return d; } catch { }
        return Path.GetFileNameWithoutExtension(exe);
    }

    /// <summary>The pin a window belongs to, or null: same AppUserModelID, else same program, else (for a pin outside
    /// Windows' own folders) a program from the pin's install folder, as Steam's windows come from steamwebhelper.exe and
    /// Discord's pin starts its Update.exe.</summary>
    public static TaskItem? PinFor(TaskItem w)
    {
        if (w.IsPin) return w;
        // both carry an AppUserModelID: that decides; otherwise (Discord's shortcut has one, its windows don't) the program does
        foreach (var p in All)
            if (p.AppId.Length > 0 && string.Equals(p.AppId, w.AppId, StringComparison.OrdinalIgnoreCase)) return p;
        bool ByProgram(TaskItem p) => p.AppId.Length == 0 || w.AppId.Length == 0;
        foreach (var p in All)
            if (ByProgram(p) && p.Exe.Length > 0 && string.Equals(p.Exe, w.Exe, StringComparison.OrdinalIgnoreCase)) return p;
        foreach (var p in All)
            if (ByProgram(p) && InstallDir(p.Exe) is { } dir && w.Exe.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) return p;
        return null;
    }

    /// <summary>Squirrel installs (Discord, Slack, Teams classic) keep each version in its own app-x.y.z folder next to
    /// Update.exe and delete old ones: a program in one of those becomes the newest version's program of that name.</summary>
    private static string Newest(string path)
    {
        try
        {
            if (SquirrelRoot(path) is not { } root) return path;
            string name = Path.GetFileName(path);
            return Directory.GetDirectories(root, "app-*").Select(d => Path.Combine(d, name)).Where(File.Exists)
                .MaxBy(f => Version.TryParse(Path.GetFileName(Path.GetDirectoryName(f))![4..], out var v) ? v : new Version()) ?? path;
        }
        catch { return path; }
    }

    /// <summary>The Squirrel install folder (with Update.exe) a program in an app-x.y.z folder belongs to, else null.</summary>
    private static string? SquirrelRoot(string exe)
    {
        string? dir = Path.GetDirectoryName(exe), root = Path.GetDirectoryName(dir);
        return dir != null && root != null && Path.GetFileName(dir).StartsWith("app-", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(root, "Update.exe")) ? root : null;
    }

    private static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";

    /// <summary>The folder a pinned program was installed in (with a trailing \), or null for Windows' own programs.</summary>
    private static string? InstallDir(string exe)
    {
        if (exe.Length == 0 || exe.StartsWith(WindowsDir, StringComparison.OrdinalIgnoreCase)) return null;
        string? dir = SquirrelRoot(exe) ?? Path.GetDirectoryName(exe);   // Squirrel: any version's windows, after an update too
        return dir is { Length: > 3 } ? dir + "\\" : null;   // never a drive root
    }

    /// <summary>What a window is pinned as: its Store app, else its program.</summary>
    public static string PathFor(TaskItem w) => w.AppId.Contains('!') ? @"shell:AppsFolder\" + w.AppId : w.Exe;

    public static void Add(string path, int at = -1)
    {
        S.Pins ??= new();
        if (S.Pins.Contains(path, StringComparer.OrdinalIgnoreCase) || Make(path) is not { } pin) return;
        if (at < 0 || at > S.Pins.Count) at = S.Pins.Count;
        S.Pins.Insert(at, path);
        All.Insert(Math.Min(at, All.Count), pin);
        Rekey(pin.AppId.Length > 0 ? pin.AppId : pin.Exe, OrderKey(path));   // a pinned window keeps its place
        Changed();
    }

    public static void Remove(TaskItem pin)
    {
        S.Pins?.RemoveAll(p => string.Equals(p, pin.PinPath, StringComparison.OrdinalIgnoreCase));
        All.Remove(pin);
        Rekey(OrderKey(pin.PinPath), pin.AppId.Length > 0 ? pin.AppId : pin.Exe);   // its windows stay where the pin was
        Changed();
    }

    /// <summary>A pin's key in the bar's order (<see cref="TaskbarSettings.TaskOrder"/>), shared with other apps' keys.</summary>
    public static string OrderKey(string pinPath) => "pin:" + pinPath;

    /// <summary>Gives the place key <paramref name="from"/> had in the bar's order to key <paramref name="to"/>.</summary>
    private static void Rekey(string from, string to)
    {
        var o = S.TaskOrder;
        if (from.Length == 0 || !o.Contains(from, StringComparer.OrdinalIgnoreCase)) return;
        o.RemoveAll(k => string.Equals(k, to, StringComparison.OrdinalIgnoreCase));
        o[o.FindIndex(k => string.Equals(k, from, StringComparison.OrdinalIgnoreCase))] = to;
    }

    private static void Changed() { AppSettings.Current.Save(); TaskbarManager.SyncTasksNow(); }
}
