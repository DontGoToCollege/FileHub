using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileHub.Platform;

namespace FileHub.Core.Shell;

// From Springboard (DontGoToCollege/Springboard): the Classic Start menu's program list.

/// <summary>Something the Start menu can launch: a shortcut or file, or a Store app (by its app ID).</summary>
public sealed class AppEntry
{
    public required string Name { get; init; }
    /// <summary>A file path, or a Store app's ID (contains '!'); "::" targets are the Classic menu's own rows.</summary>
    public required string Target { get; init; }
    /// <summary>Second line in search results (a file's folder), or null.</summary>
    public string? Detail { get; init; }
    /// <summary>Where the icon comes from when it isn't <see cref="ShellPath"/> (a pin like "notepad.exe" or FileHub's own "::Hub").</summary>
    public string? IconSource { get; init; }
    /// <summary>A phone folder (Target is a "::WPD:" path); phone files have IsFolder false.</summary>
    public bool IsFolder { get; init; }
    public bool IsStoreApp => IsStoreId(Target);
    public string ShellPath => IsStoreApp ? @"shell:AppsFolder\" + Target : Target;

    public static bool IsStoreId(string target) => target.Contains('!') && !target.Contains('\\') && !target.StartsWith("::");

    private ImageSource? _icon;
    private bool _iconTried;
    public ImageSource? Icon
    {
        get
        {
            if (_iconTried) return _icon;
            if (WpdService.IsWpd(Target)) { _iconTried = true; _icon = ShellImaging.TypeIcon(Name, IsFolder, 32); }   // a phone file: its type's icon
            else if (IconSource != null || !Target.StartsWith("::")) { _iconTried = true; _icon = Programs.IconFor(IconSource ?? ShellPath); }
            return _icon;
        }
    }

    public void Launch(bool admin = false)
    {
        try
        {
            if (IsStoreApp) Process.Start("explorer.exe", ShellPath);
            else Process.Start(new ProcessStartInfo(Target) { UseShellExecute = true, Verb = admin ? "runas" : "" });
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

    /// <summary>Names that start with the text first, then names that contain it.</summary>
    public static List<AppEntry> Search(ProgramFolder root, string text, int take) =>
        All(root).Where(a => a.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase))
                 .DistinctBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
                 .OrderBy(a => a.Name.StartsWith(text, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1)
                 .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
                 .Take(take).ToList();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO { public IntPtr hIcon; public int iIcon; public uint attrs; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string name; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string type; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHParseDisplayName(string name, IntPtr bc, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);
    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW")] private static extern IntPtr SHGetFileInfoPidl(IntPtr pidl, uint attrs, ref SHFILEINFO info, uint size, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    private const uint SHGFI_ICON = 0x100, SHGFI_PIDL = 0x8;

    /// <summary>The shell's icon for a file path or shell: path (Store apps included).</summary>
    public static ImageSource? IconFor(string shellPath)
    {
        // a sleeping drive: the icon for its type, so a search result never spins the disk up
        if (DriveState.IsAsleep(shellPath)) return ShellImaging.TypeIcon(shellPath, App.Index.Index.FindDirectory(shellPath) >= 0, 32);
        if (SHParseDisplayName(shellPath, IntPtr.Zero, out var pidl, 0, out _) != 0) return null;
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
}
