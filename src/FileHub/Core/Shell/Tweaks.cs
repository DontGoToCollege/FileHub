using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>From Springboard: taskbar and Explorer settings Windows itself still honours, stored where Windows keeps them
/// (so they're always current and undo cleanly).</summary>
public static class Tweaks
{
    private const string Advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string ClassicMenuKey = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";

    public enum Combine { Always = 0, WhenFull = 1, Never = 2 }
    public enum SmallButtons { Always = 0, Never = 1, WhenFull = 2 }   // IconSizePreference, as community-documented

    public static Combine CombineButtons
    {
        get => (Combine)ReadAdvanced("TaskbarGlomLevel", 0);
        set { WriteAdvanced("TaskbarGlomLevel", (int)value); WriteAdvanced("MMTaskbarGlomLevel", (int)value); }
    }

    public static SmallButtons SmallTaskbarButtons
    {
        get => (SmallButtons)ReadAdvanced("IconSizePreference", 2);
        set => WriteAdvanced("IconSizePreference", (int)value);
    }

    public static bool AlignLeft
    {
        get => ReadAdvanced("TaskbarAl", 1) == 0;
        set => WriteAdvanced("TaskbarAl", value ? 0 : 1);
    }

    /// <summary>Full right-click menus in Windows' File Explorer straight away, without "Show more options".</summary>
    public static bool ClassicContextMenu
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(ClassicMenuKey + @"\InprocServer32"); return k != null; }
        set
        {
            if (value) { using var k = Registry.CurrentUser.CreateSubKey(ClassicMenuKey + @"\InprocServer32"); k.SetValue("", ""); }
            else Registry.CurrentUser.DeleteSubKeyTree(ClassicMenuKey, throwOnMissingSubKey: false);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    private static int ReadAdvanced(string name, int fallback)
    {
        using var k = Registry.CurrentUser.OpenSubKey(Advanced);
        return k?.GetValue(name) is int v ? v : fallback;
    }

    private static void WriteAdvanced(string name, int value)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Advanced);
        k.SetValue(name, value, RegistryValueKind.DWord);
    }

    /// <summary>Restarts Explorer so taskbar and right-click changes take effect (Windows' File Explorer windows close;
    /// FileHub's don't). Blocks for a few seconds: call off the UI thread.</summary>
    public static void RestartExplorer()
    {
        IntPtr tray = Native.FindWindowW("Shell_TrayWnd", null);
        if (tray != IntPtr.Zero) PostMessage(tray, 0x5B4, IntPtr.Zero, IntPtr.Zero);   // Explorer's own "exit" message: a clean shutdown
        var sw = Stopwatch.StartNew();
        while (Native.FindWindowW("Shell_TrayWnd", null) != IntPtr.Zero && sw.ElapsedMilliseconds < 5000) Thread.Sleep(100);
        if (Native.FindWindowW("Shell_TrayWnd", null) != IntPtr.Zero)
            foreach (var p in Process.GetProcessesByName("explorer")) { try { p.Kill(); } catch { } }
        Thread.Sleep(500);
        // a clean exit isn't restarted by Windows, so start the shell again
        if (Native.FindWindowW("Shell_TrayWnd", null) == IntPtr.Zero)
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = true });
    }
}
