using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileHub.Platform;

namespace FileHub.Core.Shell;

// From Springboard (DontGoToCollege/Springboard): the Classic Start menu's program list.

/// <summary>Something the Start menu can launch: a shortcut or file, or a Store app (by its app ID).</summary>
public sealed class AppEntry : INotifyPropertyChanged
{
    public required string Name { get; init; }
    /// <summary>A file path, or a Store app's ID (contains '!'); "::" targets are the Classic menu's own rows.</summary>
    public required string Target { get; init; }
    /// <summary>Second line in search results (a file's folder), or null.</summary>
    public string? Detail { get; init; }
    /// <summary>Where the icon comes from when it isn't <see cref="ShellPath"/> (a pin like "notepad.exe" or FileHub's own "::Hub").</summary>
    public string? IconSource { get; init; }
    /// <summary>A folder (a phone folder, or a folder from the index); files have IsFolder false.</summary>
    public bool IsFolder { get; init; }
    public bool IsStoreApp => IsStoreId(Target);
    /// <summary>A Settings page or Control Panel item (ms-settings: or shell: target), not a file.</summary>
    public bool IsShellItem => Target.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase) || Target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);
    public string ShellPath => IsStoreApp ? @"shell:AppsFolder\" + Target : Target;

    public static bool IsStoreId(string target) => target.Contains('!') && !target.Contains('\\') && !target.StartsWith("::");

    private ImageSource? _icon;
    private bool _iconTried;
    /// <summary>Never blank and never waits: a known icon, else its type's icon (no file access) while the real one loads on
    /// the Start menu's own icon threads.</summary>
    public ImageSource? Icon
    {
        get
        {
            if (_iconTried) return _icon;
            if (WpdService.IsWpd(Target)) { _iconTried = true; _icon = ShellImaging.TypeIcon(Name, IsFolder, 32); }   // a phone file: its type's icon
            else if (IconSource != null || !Target.StartsWith("::"))
            {
                _iconTried = true;
                string source = IconSource ?? ShellPath;
                _icon = Programs.KnownIcon(source);
                if (_icon == null) { _icon = Programs.StandIn(source, IsFolder); Programs.QueueIcon(this, source); }
            }
            return _icon;
        }
    }

    internal void SetIcon(ImageSource icon) { _icon = icon; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon))); }
    public event PropertyChangedEventHandler? PropertyChanged;

    public void Launch(bool admin = false)
    {
        try
        {
            if (IsStoreApp) Process.Start("explorer.exe", ShellPath);
            else Process.Start(new ProcessStartInfo(Target) { UseShellExecute = true, WorkingDirectory = ShellUtil.StartFolder(Target), Verb = admin ? "runas" : "" });
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { }   // the admin prompt was cancelled
        catch (Exception e) { Log.Warn($"Launch {Target}: {e.Message}"); }
    }

    public override string ToString() => Name;   // what screen readers (and UI Automation) announce for a row
}

public sealed class ProgramFolder
{
    public required string Name { get; init; }
    public List<ProgramFolder> Folders { get; } = new();
    public List<AppEntry> Apps { get; } = new();
    /// <summary>Folders first, then apps, for the tree view.</summary>
    public IEnumerable<object> Children => Folders.Cast<object>().Concat(Apps);
}

public static class Programs
{
    private static readonly string[] Extensions = { ".lnk", ".url", ".appref-ms" };

    /// <summary>The All Programs tree: both Start Menu\Programs folders merged (yours wins), plus Store apps, which live
    /// only in the shell's Apps folder, at the top level. Call on an STA thread (the Apps folder is an STA COM object).</summary>
    public static ProgramFolder Scan()
    {
        var root = new ProgramFolder { Name = "All Programs" };
        foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), Environment.GetFolderPath(Environment.SpecialFolder.Programs) })
            if (Directory.Exists(dir)) AddFolder(root, dir);
        try { AddStoreApps(root); } catch (Exception e) { Log.Warn("Store apps: " + e.Message); }
        SystemSettings.LoadControlPanel();   // once (~0.5 s), on this STA thread
        Sort(root);
        return root;
    }

    private static void AddFolder(ProgramFolder into, string dir)
    {
        foreach (var file in SafeFiles(dir))
        {
            if (!Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)) continue;
            string name = Path.GetFileNameWithoutExtension(file);
            into.Apps.RemoveAll(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            into.Apps.Add(new AppEntry { Name = name, Target = file });
        }
        foreach (var sub in SafeDirs(dir))
        {
            string name = Path.GetFileName(sub);
            var folder = into.Folders.FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (folder == null) into.Folders.Add(folder = new ProgramFolder { Name = name });
            AddFolder(folder, sub);
        }
        into.Folders.RemoveAll(f => f.Folders.Count == 0 && f.Apps.Count == 0);
    }

    private static IEnumerable<string> SafeFiles(string dir) { try { return Directory.GetFiles(dir); } catch { return Array.Empty<string>(); } }
    private static IEnumerable<string> SafeDirs(string dir) { try { return Directory.GetDirectories(dir); } catch { return Array.Empty<string>(); } }

    private static void AddStoreApps(ProgramFolder root)
    {
        var known = new HashSet<string>(All(root).Select(a => a.Name), StringComparer.OrdinalIgnoreCase);
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
        try
        {
            dynamic folder = shell.NameSpace("shell:::{4234d49b-0245-4df3-b780-3893943456e1}");
            foreach (dynamic item in folder.Items())
            {
                string name = item.Name, path = item.Path;
                if (AppEntry.IsStoreId(path) && known.Add(name)) root.Apps.Add(new AppEntry { Name = name, Target = path });
            }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    private static void Sort(ProgramFolder f)
    {
        f.Folders.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        f.Apps.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        f.Folders.ForEach(Sort);
    }

    public static IEnumerable<AppEntry> All(ProgramFolder f) => f.Apps.Concat(f.Folders.SelectMany(All));

    /// <summary>Programs, Settings pages and Control Panel items: names that start with the text first, then names that contain
    /// it, then names with every word of it ("update windows"), then Settings pages found by their keywords. Programs win ties.</summary>
    public static List<AppEntry> Search(ProgramFolder root, string text, int take)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return All(root).Select(a => (App: a, Rank: Rank(a.Name, "", text, words)))
            .Concat(SystemSettings.All.Select(s => (App: s.Entry, Rank: Rank(s.Entry.Name, s.Keywords, text, words))))
            .Where(x => x.Rank >= 0)
            .OrderBy(x => x.Rank).ThenBy(x => x.App.Detail != null)
            .ThenBy(x => x.App.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => x.App)
            .DistinctBy(a => a.Name.ToUpperInvariant() + "|" + a.Detail)   // a Settings page and a Control Panel item may share a name: both show
            .Take(take).ToList();
    }

    private static int Rank(string name, string keywords, string text, string[] words)
    {
        const StringComparison ci = StringComparison.CurrentCultureIgnoreCase;
        if (name.StartsWith(text, ci)) return 0;
        if (name.Contains(text, ci)) return 1;
        if (words.Length > 1 && words.All(w => name.Contains(w, ci))) return 2;
        if (keywords.Length > 0 && words.All(w => name.Contains(w, ci) || keywords.Contains(w, ci))) return 3;
        return -1;
    }

    // ------------------------------------------------------------------ icons: own threads, never the thumbnail queue, never the UI thread

    // shortcut: kept for the whole run and cleared past 3,000; enough for programs plus searched files, a size-aware cache if ever not
    private static readonly Dictionary<string, ImageSource> Icons = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Stack<(AppEntry App, string Source)> IconJobs = new();   // newest first: the rows on screen now
    private static readonly SemaphoreSlim IconSignal = new(0);
    private static bool _iconThreads;

    /// <summary>An icon already loaded this run, or null.</summary>
    internal static ImageSource? KnownIcon(string source) { lock (Icons) return Icons.GetValueOrDefault(source); }

    /// <summary>What a row shows until its own icon arrives: its type's icon from the system image list (no file access).</summary>
    internal static ImageSource? StandIn(string source, bool isFolder)
    {
        string ext = Path.GetExtension(source).ToLowerInvariant();
        if (!Path.IsPathRooted(source) || ext is ".lnk" or ".appref-ms") return ShellImaging.TypeIcon("x.exe", false, 32);   // apps, Settings, Store apps
        return ShellImaging.TypeIcon(source, isFolder || ext.Length == 0, 32);
    }

    /// <summary>Loads the real icon off the UI thread (two threads of the Start menu's own, so thumbnails or a copy that keeps
    /// a disk busy can't hold it up) and hands it to the row.</summary>
    internal static void QueueIcon(AppEntry app, string source)
    {
        lock (IconJobs)
        {
            IconJobs.Push((app, source));
            if (!_iconThreads)
            {
                _iconThreads = true;
                for (int i = 0; i < 2; i++)
                {
                    var t = new Thread(IconWorker) { IsBackground = true, Name = "Start menu icons " + i };
                    t.SetApartmentState(ApartmentState.STA);
                    t.Start();
                }
            }
        }
        IconSignal.Release();
    }

    private static void IconWorker()
    {
        while (true)
        {
            IconSignal.Wait();
            (AppEntry App, string Source) job;
            lock (IconJobs) { if (IconJobs.Count == 0) continue; job = IconJobs.Pop(); }
            try
            {
                bool real = false;
                var img = KnownIcon(job.Source) ?? LoadIcon(job.Source, out real);
                if (img == null) continue;   // the stand-in stays; a later scan's rows ask again
                if (real) lock (Icons) { if (Icons.Count > 3000) Icons.Clear(); Icons[job.Source] = img; }   // a sleeping drive's stand-in isn't kept
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => job.App.SetIcon(img));
            }
            catch (Exception e) { Log.Warn($"Start menu icon {job.Source}: {e.Message}"); }
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO { public IntPtr hIcon; public int iIcon; public uint attrs; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string name; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string type; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHParseDisplayName(string name, IntPtr bc, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);
    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW")] private static extern IntPtr SHGetFileInfoPidl(IntPtr pidl, uint attrs, ref SHFILEINFO info, uint size, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    private const uint SHGFI_ICON = 0x100, SHGFI_PIDL = 0x8;

    /// <summary>The shell's icon for a file path or shell: path (Store apps included).</summary>
    public static ImageSource? IconFor(string shellPath) => LoadIcon(shellPath, out _);

    /// <summary><paramref name="real"/> is false for a sleeping drive's stand-in (its type's icon), which isn't worth keeping.</summary>
    private static ImageSource? LoadIcon(string shellPath, out bool real)
    {
        real = false;
        if (shellPath.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)) shellPath = SystemSettings.SettingsApp;   // a pinned Settings page
        // a sleeping drive: the icon for its type, so a search result never spins the disk up
        if (DriveState.IsAsleep(shellPath)) return ShellImaging.TypeIcon(shellPath, App.Index.Index.FindDirectory(shellPath) >= 0, 32);
        // a Start menu shortcut to a program on a sleeping drive: Windows would read the program for its icon and wake the drive
        if (shellPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && LinkTargets(shellPath).Any(DriveState.IsAsleep)) return ShellImaging.TypeIcon("x.exe", false, 32);
        real = true;
        if (SHParseDisplayName(shellPath, IntPtr.Zero, out var pidl, 0, out _) != 0) { real = false; return null; }
        try
        {
            var info = new SHFILEINFO();
            SHGetFileInfoPidl(pidl, 0, ref info, (uint)Marshal.SizeOf(info), SHGFI_ICON | SHGFI_PIDL);
            if (info.hIcon == IntPtr.Zero) return null;
            try
            {
                var img = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(info.hIcon, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                img.Freeze();
                return img;
            }
            finally { DestroyIcon(info.hIcon); }
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    /// <summary>A shortcut's program and icon file, read from the .lnk alone (nothing resolved, the target isn't touched).</summary>
    internal static string[] LinkTargets(string lnk)
    {
        object? obj = null;
        try
        {
            obj = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))!);
            var link = (UI.Taskbar.JumpList.IShellLinkW)obj!;
            ((UI.Taskbar.JumpList.IPersistFile)link).Load(lnk, 0);
            var target = new System.Text.StringBuilder(1024);
            var icon = new System.Text.StringBuilder(1024);
            link.GetPath(target, target.Capacity, IntPtr.Zero, 0);
            link.GetIconLocation(icon, icon.Capacity, out _);
            return new[] { target.ToString(), Environment.ExpandEnvironmentVariables(icon.ToString()) };
        }
        catch { return Array.Empty<string>(); }
        finally { if (obj != null) Marshal.ReleaseComObject(obj); }
    }
}
