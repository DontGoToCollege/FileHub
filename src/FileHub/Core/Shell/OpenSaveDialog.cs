/// <summary>Talks to another program's Open or Save window from outside: what it is, which folder it shows, going to a folder through its address bar, filling in a file name. Never presses its buttons. Call off the UI thread.</summary>
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace FileHub.Core.Shell;

public enum DialogKind { Open, Save, Folder }

public sealed record DialogInfo(IntPtr Hwnd, DialogKind Kind, int Pid, string Program);

public static class OpenSaveDialog
{
    /// <summary>One thing at a time: two jumps into one address bar would mix their folders.</summary>
    private static readonly object Gate = new();

    /// <summary>Windows' own Open, Save or folder window of another program, with an address bar and a name box; else null.
    /// Sends no messages.</summary>
    public static DialogInfo? Inspect(IntPtr hwnd)
    {
        if (!IsWindowVisible(hwnd) || Class(hwnd) != "#32770") return null;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == Environment.ProcessId) return null;
        var kids = Children(hwnd);
        if (!kids.Any(k => Class(k) == "DUIViewWndClassName") || Breadcrumb(kids) == IntPtr.Zero) return null;
        var name = NameBox(kids);
        if (name == IntPtr.Zero) return null;
        var kind = GetDlgCtrlID(name) switch { 1001 => DialogKind.Save, 1152 => DialogKind.Folder, _ => DialogKind.Open };
        // Windows drops messages from a program that isn't elevated to one that is: no strip there
        if (!Environment.IsPrivilegedProcess && Elevated(pid)) return null;
        string program;
        try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); program = p.ProcessName; }
        catch (ArgumentException) { return null; }
        return new DialogInfo(hwnd, kind, (int)pid, program);
    }

    /// <summary>The folder the window shows, or null (This PC, a library, a phone, search results).</summary>
    public static string? Folder(IntPtr dialog)
    {
        var bar = Breadcrumb(Children(dialog));
        if (bar == IntPtr.Zero) return null;
        string shown = OpenSaveText.Crumb(Text(bar));
        if (OpenSaveText.IsPath(shown)) return shown;
        // a known folder shows by its name ("Documents")
        return KnownFolders.UserFolders().Select(f => f.Path).FirstOrDefault(p => !Platform.DriveState.IsAsleep(p) && shown.Equals(WindowsName(p), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Takes the window to <paramref name="folder"/> through its address bar, where Enter only changes the folder.
    /// True once the breadcrumb shows it. Gives up at the first step that can't be checked.</summary>
    public static bool GoTo(IntPtr dialog, string folder)
    {
        lock (Gate)
        {
            // a file's path in the address bar would open it: folders only
            if (!OpenSaveText.Offerable(folder) || !Directory.Exists(folder)) return false;
            var names = new[] { folder, WindowsName(folder) ?? folder };
            var bar = Breadcrumb(Children(dialog));
            if (bar == IntPtr.Zero) return false;
            if (OpenSaveText.Shows(Text(bar), names)) return true;
            var box = AddressBox(dialog);
            if (box == IntPtr.Zero)
            {
                // a click right of the last crumb turns the breadcrumb into a box
                if (!GetClientRect(bar, out var r)) return false;
                var at = (IntPtr)((10 << 16) | ((r.Right - 6) & 0xFFFF));
                PostMessageW(bar, 0x201 /*WM_LBUTTONDOWN*/, 1, at);
                PostMessageW(bar, 0x202 /*WM_LBUTTONUP*/, IntPtr.Zero, at);
                box = Wait(1500, () => AddressBox(dialog), b => b != IntPtr.Zero);
                if (box == IntPtr.Zero) return false;
            }
            if (!Set(box, folder) || Text(box) != folder) return false;
            // Enter anywhere else in the window would press its button: only while the address box has the keys
            if (!Wait(500, () => HasKeys(box), ok => ok) || !IsWindowVisible(box)) return false;
            PostMessageW(box, 0x100 /*WM_KEYDOWN*/, 13, 0x1C0001);
            PostMessageW(box, 0x101 /*WM_KEYUP*/, 13, unchecked((IntPtr)0xC01C0001L));
            return Wait(5000, () => OpenSaveText.Shows(Text(Breadcrumb(Children(dialog))), names), ok => ok);
        }
    }

    /// <summary>Puts a file's bare name in the name box, and reads it back.</summary>
    public static bool SetName(IntPtr dialog, string name)
    {
        lock (Gate)
        {
            if (name.Length == 0 || name.IndexOfAny(['\\', '/', ':']) >= 0) return false;
            var box = NameBox(Children(dialog));
            return box != IntPtr.Zero && Set(box, name) && Text(box) == name;
        }
    }

    public static bool Exists(IntPtr dialog) => IsWindow(dialog);

    private static T Wait<T>(int ms, Func<T> read, Func<T, bool> done)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        T value;
        while (!done(value = read()) && sw.ElapsedMilliseconds < ms) Thread.Sleep(10);
        return value;
    }

    private static IntPtr Breadcrumb(List<IntPtr> kids) => kids.FirstOrDefault(k => Class(k) == "ToolbarWindow32" && Class(GetParent(k)) == "Breadcrumb Parent");

    /// <summary>Save: Edit 1001 in the view; Open: 1148; a folder window: 1152.</summary>
    private static IntPtr NameBox(List<IntPtr> kids) => kids.FirstOrDefault(k => GetDlgCtrlID(k) is 1001 or 1148 or 1152 && Class(k) == "Edit" && IsWindowVisible(k));

    /// <summary>The address bar's box (under control 41477) while it's showing.</summary>
    private static IntPtr AddressBox(IntPtr dialog) => Children(dialog).FirstOrDefault(k => Class(k) == "Edit" && IsWindowVisible(k) && GetDlgCtrlID(k) == 41477);

    private static bool HasKeys(IntPtr control)
    {
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        return GetGUIThreadInfo(GetWindowThreadProcessId(control, out _), ref info) && info.Focus == control;
    }

    private static bool Elevated(uint pid)
    {
        var process = OpenProcess(0x1000 /*QUERY_LIMITED_INFORMATION*/, false, pid);
        if (process == IntPtr.Zero) return true;
        try
        {
            if (!OpenProcessToken(process, 8 /*TOKEN_QUERY*/, out var token)) return true;
            try { return !GetTokenInformation(token, 20 /*TokenElevation*/, out int elevated, 4, out _) || elevated != 0; }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(process); }
    }

    /// <summary>Windows' own name for a folder, as its address bar shows it ("Documents"; a plain folder: its path).</summary>
    private static string? WindowsName(string path)
    {
        if (SHParseDisplayName(path, IntPtr.Zero, out var pidl, 0, out _) != 0) return null;
        try
        {
            if (SHGetNameFromIDList(pidl, 0x8004c000 /*SIGDN_DESKTOPABSOLUTEEDITING*/, out var text) != 0) return null;
            try { return Marshal.PtrToStringUni(text); }
            finally { Marshal.FreeCoTaskMem(text); }
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    private static List<IntPtr> Children(IntPtr window)
    {
        var list = new List<IntPtr>();
        EnumChildWindows(window, (h, _) => { list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }

    internal static string Class(IntPtr hwnd)
    {
        var s = new StringBuilder(64);
        GetClassNameW(hwnd, s, s.Capacity);
        return s.ToString();
    }

    // every message to the other program has a time limit: a hung one never holds FileHub
    private static string Text(IntPtr hwnd)
    {
        var s = new StringBuilder(2000);
        return SendMessageTimeoutW(hwnd, 0x0D /*WM_GETTEXT*/, s.Capacity, s, 2 /*ABORTIFHUNG*/, 1000, out _) != IntPtr.Zero ? s.ToString() : "";
    }

    private static bool Set(IntPtr hwnd, string text) => SendMessageTimeoutW(hwnd, 0x0C /*WM_SETTEXT*/, IntPtr.Zero, text, 2, 1000, out _) != IntPtr.Zero;

    private delegate bool EnumProc(IntPtr hwnd, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct GuiThreadInfo { public int Size, Flags; public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret; public Rect CaretRect; }
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr window, EnumProc proc, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hwnd, StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeoutW(IntPtr hwnd, uint msg, IntPtr w, StringBuilder l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeoutW(IntPtr hwnd, uint msg, IntPtr w, string l, uint flags, uint timeout, out IntPtr result);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll")] private static extern bool GetTokenInformation(IntPtr token, int kind, out int value, int size, out int needed);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHParseDisplayName(string name, IntPtr ctx, out IntPtr pidl, uint attributes, out uint got);
    [DllImport("shell32.dll")] private static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdn, out IntPtr name);
}
