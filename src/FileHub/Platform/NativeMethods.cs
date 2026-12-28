using System.Runtime.InteropServices;

namespace FileHub.Platform;

/// <summary>Win32 / shell interop used across the app. Everything here is x64 Windows only.</summary>
internal static class Native
{
    // ---------------------------------------------------------------- structs

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X; public int Y; public POINT(int x, int y) { X = x; Y = y; } }

    [StructLayout(LayoutKind.Sequential)]
    public struct SIZE { public int cx; public int cy; public SIZE(int w, int h) { cx = w; cy = h; } }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam; public IntPtr lParam; public uint time; public POINT pt; }

    [StructLayout(LayoutKind.Sequential)]
    public struct KBDLLHOOKSTRUCT { public uint vkCode; public uint scanCode; public uint flags; public uint time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    public struct HARDWAREINPUT { public uint uMsg; public ushort wParamL; public ushort wParamH; }

    [StructLayout(LayoutKind.Explicit)]
    public struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT { public uint type; public INPUTUNION u; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MENUITEMINFO
    {
        public uint cbSize, fMask, fType, fState, wID;
        public IntPtr hSubMenu, hbmpChecked, hbmpUnchecked, dwItemData, dwTypeData;
        public uint cch;
        public IntPtr hbmpItem;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CMINVOKECOMMANDINFOEX
    {
        public int cbSize; public int fMask; public IntPtr hwnd; public IntPtr lpVerb; public IntPtr lpParameters; public IntPtr lpDirectory;
        public int nShow; public int dwHotKey; public IntPtr hIcon; public IntPtr lpTitle; public IntPtr lpVerbW; public IntPtr lpParametersW;
        public IntPtr lpDirectoryW; public IntPtr lpTitleW; public POINT ptInvoke;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd; public uint wFunc; public string pFrom; public string? pTo; public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted; public IntPtr hNameMappings; public string? lpszProgressTitle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SHELLEXECUTEINFO
    {
        public int cbSize; public uint fMask; public IntPtr hwnd; public string? lpVerb; public string? lpFile; public string? lpParameters; public string? lpDirectory;
        public int nShow; public IntPtr hInstApp; public IntPtr lpIDList; public string? lpClass; public IntPtr hkeyClass; public uint dwHotKey; public IntPtr hIcon; public IntPtr hProcess;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SHFILEINFO
    {
        public IntPtr hIcon; public int iIcon; public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PROPERTYKEY { public Guid fmtid; public uint pid; public PROPERTYKEY(Guid g, uint p) { fmtid = g; pid = p; } }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    public struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr p;
        [FieldOffset(8)] public long l;
        [FieldOffset(8)] public int i;
        [FieldOffset(8)] public ulong ul;
        [FieldOffset(8)] public double d;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount; public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
    }

    // ---------------------------------------------------------------- constants

    public const int WH_KEYBOARD_LL = 13;
    public const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105, WM_HOTKEY = 0x0312, WM_INITMENUPOPUP = 0x0117;
    public const uint LLKHF_INJECTED = 0x10, LLKHF_EXTENDED = 0x01;
    public const uint INPUT_KEYBOARD = 1, KEYEVENTF_KEYUP = 0x0002, KEYEVENTF_EXTENDEDKEY = 0x0001;
    public const uint WM_TIMER = 0x0113, WM_QUIT = 0x0012;
    public const int VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_ESCAPE = 0x1B;

    public const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_WIN = 8, MOD_NOREPEAT = 0x4000;

    public const uint MIIM_STATE = 1, MIIM_ID = 2, MIIM_SUBMENU = 4, MIIM_CHECKMARKS = 8, MIIM_STRING = 0x40, MIIM_BITMAP = 0x80, MIIM_FTYPE = 0x100;
    public const uint MFT_SEPARATOR = 0x800, MFT_OWNERDRAW = 0x100, MFS_DISABLED = 3, MFS_CHECKED = 8, MFS_DEFAULT = 0x1000;

    public const uint CMF_NORMAL = 0, CMF_EXPLORE = 4, CMF_EXTENDEDVERBS = 0x100, CMF_ITEMMENU = 0x80, CMF_CANRENAME = 0x10;
    public const int CMIC_MASK_UNICODE = 0x4000, CMIC_MASK_PTINVOKE = 0x20000000, CMIC_MASK_FLAG_NO_UI = 0x400;
    public const uint GCS_VERBW = 4;
    public const int SW_SHOWNORMAL = 1;

    public const uint FO_MOVE = 1, FO_COPY = 2, FO_DELETE = 3, FO_RENAME = 4;
    public const ushort FOF_MULTIDESTFILES = 1, FOF_SILENT = 4, FOF_RENAMEONCOLLISION = 8, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOCONFIRMMKDIR = 0x200, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;

    public const uint SEE_MASK_INVOKEIDLIST = 0x0000000C, SEE_MASK_NOCLOSEPROCESS = 0x40, SEE_MASK_NOASYNC = 0x100, SEE_MASK_FLAG_NO_UI = 0x400;

    public const uint SHGFI_ICON = 0x100, SHGFI_TYPENAME = 0x400, SHGFI_USEFILEATTRIBUTES = 0x10, SHGFI_DISPLAYNAME = 0x200;
    public const uint FILE_ATTRIBUTE_NORMAL = 0x80, FILE_ATTRIBUTE_DIRECTORY = 0x10;

    public const int SIIGBF_RESIZETOFIT = 0, SIIGBF_BIGGERSIZEOK = 1, SIIGBF_MEMORYONLY = 2, SIIGBF_ICONONLY = 4, SIIGBF_THUMBNAILONLY = 8, SIIGBF_INCACHEONLY = 0x10, SIIGBF_ICONBACKGROUND = 0x80;

    public const int GPS_DEFAULT = 0, GPS_BESTEFFORT = 0x40, GPS_FASTPROPERTIESONLY = 0x80, GPS_OPENSLOWITEM = 0x10;

    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20, DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2;

    public const uint DIB_RGB_COLORS = 0, BI_RGB = 0;

    public static readonly Guid IID_IShellFolder = new("000214E6-0000-0000-C000-000000000046");
    public static readonly Guid IID_IContextMenu = new("000214E4-0000-0000-C000-000000000046");
    public static readonly Guid IID_IShellItemImageFactory = new("BCC18B79-BA16-442F-80C4-8A59C30C463B");
    public static readonly Guid IID_IPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");

    // ---------------------------------------------------------------- delegates

    public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    // ---------------------------------------------------------------- user32

    [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] public static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool DestroyMenu(IntPtr hMenu);
    [DllImport("user32.dll")] public static extern int GetMenuItemCount(IntPtr hMenu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetMenuItemInfoW(IntPtr hMenu, uint item, [MarshalAs(UnmanagedType.Bool)] bool fByPosition, ref MENUITEMINFO lpmii);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, [MarshalAs(UnmanagedType.Bool)] bool fAttach);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    public const uint EVENT_SYSTEM_FOREGROUND = 3, WINEVENT_OUTOFCONTEXT = 0;
    public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmod, WinEventProc proc, uint processId, uint threadId, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool UnhookWinEvent(IntPtr hook);
    public const int GWL_EXSTYLE = -20;
    public const long WS_EX_NOACTIVATE = 0x08000000;
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr value);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    // ---------------------------------------------------------------- Start menu placement (multi-monitor)

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetCursorPos(out POINT p);
    /// <summary>The mouse position in screen pixels (what PointFromScreen takes).</summary>
    public static System.Windows.Point CursorScreen() { GetCursorPos(out var p); return new(p.X, p.Y); }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hmon, int type, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string cls, string? name);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    /// <summary>The monitor under the mouse (where Windows' own Start opens), its DPI scale, and the taskbar on it
    /// (Shell_TrayWnd or a Shell_SecondaryTrayWnd; zero when that monitor has none).</summary>
    public static (System.Windows.Forms.Screen Screen, double Scale, IntPtr Taskbar) StartMenuTarget()
    {
        GetCursorPos(out var p);
        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(p.X, p.Y));
        IntPtr mon = MonitorFromPoint(p, 2);   // MONITOR_DEFAULTTONEAREST
        double scale = GetDpiForMonitor(mon, 0, out uint dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1;
        if (FileHub.UI.Taskbar.TaskbarManager.BarOn(mon) is { } bar) return (screen, scale, bar);
        IntPtr tb = ExplorerTray();
        // nearest monitor, not the rect's centre: an auto-hidden taskbar sits mostly off its screen
        if (tb == IntPtr.Zero || MonitorFromWindow(tb, 2) != mon)
        {
            tb = IntPtr.Zero;
            for (IntPtr h = IntPtr.Zero; (h = FindWindowExW(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero;)
                if (MonitorFromWindow(h, 2) == mon) { tb = h; break; }
        }
        return (screen, scale, tb);
    }

    /// <summary>Explorer's main taskbar. Not FindWindow("Shell_TrayWnd"): while FileHub's taskbar runs, FileHub owns a
    /// window of that class too (it's how tray icons reach it), and it sits first.</summary>
    public static IntPtr ExplorerTray()
    {
        uint me = (uint)Environment.ProcessId;
        for (IntPtr h = IntPtr.Zero; (h = FindWindowExW(IntPtr.Zero, h, "Shell_TrayWnd", null)) != IntPtr.Zero;)
            if (GetWindowThreadProcessId(h, out uint pid) != 0 && pid != me) return h;
        return IntPtr.Zero;
    }

    /// <summary>Explorer's taskbars: the main one and every other monitor's.</summary>
    public static List<IntPtr> ExplorerTrays()
    {
        var all = new List<IntPtr>();
        if (ExplorerTray() is var main && main != IntPtr.Zero) all.Add(main);
        for (IntPtr h = IntPtr.Zero; (h = FindWindowExW(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero;) all.Add(h);
        return all;
    }

    [StructLayout(LayoutKind.Sequential)] private struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint uCallbackMessage, uEdge; public RECT rc; public IntPtr lParam; }
    [DllImport("shell32.dll")] private static extern uint SHAppBarMessage(uint msg, ref APPBARDATA data);

    public static bool TaskbarAutoHides()
    {
        var d = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
        return (SHAppBarMessage(4, ref d) & 1) != 0;   // ABM_GETSTATE & ABS_AUTOHIDE
    }

    /// <summary>Moves a window to physical-pixel (x, y) without sizing or activating it; landing on another monitor
    /// lets WPF switch the window to that monitor's DPI.</summary>
    public static void MoveWindowTo(IntPtr hwnd, double x, double y) =>
        SetWindowPos(hwnd, IntPtr.Zero, (int)Math.Round(x), (int)Math.Round(y), 0, 0, 0x0001 | 0x0004 | 0x0010);   // NOSIZE | NOZORDER | NOACTIVATE

    /// <summary>Moves and sizes a window to a physical-pixel rect without activating it.</summary>
    public static void SetWindowBounds(IntPtr hwnd, RECT r) =>
        SetWindowPos(hwnd, IntPtr.Zero, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, 0x0004 | 0x0010);   // NOZORDER | NOACTIVATE
    [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool DestroyIcon(IntPtr hIcon);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool LockWorkStation();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool ExitWindowsEx(uint uFlags, uint dwReason);

    [DllImport("user32.dll")] public static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] public static extern IntPtr DispatchMessageW(ref MSG lpMsg);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool PostThreadMessageW(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr nIDEvent, uint uElapse, IntPtr lpTimerFunc);

    // ---------------------------------------------------------------- kernel32

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandleW(string? lpModuleName);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();

    // ---------------------------------------------------------------- powrprof

    [DllImport("powrprof.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    // ---------------------------------------------------------------- gdi32

    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] public static extern int GetObject(IntPtr hgdiobj, int cbBuffer, out BITMAP lpvObject);
    [DllImport("gdi32.dll")] public static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint uStartScan, uint cScanLines, IntPtr lpvBits, ref BITMAPINFOHEADER lpbi, uint uUsage);

    // ---------------------------------------------------------------- dwmapi

    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    // ---------------------------------------------------------------- ole32 / propsys

    [DllImport("ole32.dll")] public static extern void CoTaskMemFree(IntPtr pv);
    [DllImport("ole32.dll")] public static extern int PropVariantClear(ref PROPVARIANT pvar);
    [DllImport("propsys.dll")] public static extern int PropVariantToStringAlloc(ref PROPVARIANT propvar, out IntPtr ppszOut);

    // ---------------------------------------------------------------- shell32

    public const int ASSOCSTR_PROGID = 20;
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] public static extern int AssocQueryStringW(int flags, int str, string pszAssoc, string? pszExtra, System.Text.StringBuilder? pszOut, ref uint pcchOut);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHParseDisplayName(string pszName, IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);
    [DllImport("shell32.dll")] public static extern int SHBindToParent(IntPtr pidl, ref Guid riid, out IntPtr ppv, out IntPtr ppidlLast);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHGetPropertyStoreFromParsingName(string pszPath, IntPtr pbc, int flags, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore ppv);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHFileOperationW(ref SHFILEOPSTRUCT lpFileOp);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool ShellExecuteExW(ref SHELLEXECUTEINFO lpExecInfo);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SHGetFileInfoW(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);
    [DllImport("shell32.dll")] public static extern void ILFree(IntPtr pidl);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHEmptyRecycleBinW(IntPtr hwnd, string? pszRootPath, uint dwFlags);
    [DllImport("shell32.dll")] public static extern int SHOpenFolderAndSelectItems(IntPtr pidlFolder, uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[]? apidl, uint dwFlags);

    // ---------------------------------------------------------------- COM interfaces

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellFolder
    {
        [PreserveSig] int ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string pszDisplayName, out uint pchEaten, out IntPtr ppidl, ref uint pdwAttributes);
        [PreserveSig] int EnumObjects(IntPtr hwnd, uint grfFlags, out IntPtr ppenumIDList);
        [PreserveSig] int BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
        [PreserveSig] int CreateViewObject(IntPtr hwndOwner, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetAttributesOf(uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref uint rgfInOut);
        [PreserveSig] int GetUIObjectOf(IntPtr hwndOwner, uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref Guid riid, IntPtr rgfReserved, out IntPtr ppv);
        [PreserveSig] int GetDisplayNameOf(IntPtr pidl, uint uFlags, IntPtr pName);
        [PreserveSig] int SetNameOf(IntPtr hwnd, IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string pszName, uint uFlags, out IntPtr ppidlOut);
    }

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr hMenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
        [PreserveSig] int GetCommandString(UIntPtr idcmd, uint uflags, IntPtr reserved, IntPtr commandstring, uint cch);
    }

    [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IContextMenu2
    {
        [PreserveSig] int QueryContextMenu(IntPtr hMenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
        [PreserveSig] int GetCommandString(UIntPtr idcmd, uint uflags, IntPtr reserved, IntPtr commandstring, uint cch);
        [PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
    }

    [ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(IntPtr hMenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
        [PreserveSig] int GetCommandString(UIntPtr idcmd, uint uflags, IntPtr reserved, IntPtr commandstring, uint cch);
        [PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
        [PreserveSig] int HandleMenuMsg2(uint uMsg, IntPtr wParam, IntPtr lParam, IntPtr plResult);
    }

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT propvar);
        [PreserveSig] int Commit();
    }

    // ---------------------------------------------------------------- helpers

    public static void SendKey(ushort vk)
    {
        var inputs = new INPUT[2];
        inputs[0].type = INPUT_KEYBOARD; inputs[0].u.ki.wVk = vk;
        inputs[1].type = INPUT_KEYBOARD; inputs[1].u.ki.wVk = vk; inputs[1].u.ki.dwFlags = KEYEVENTF_KEYUP;
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    /// <summary>Injects key-down events for the given keys in order (used to replay a Win+key chord the hook held back).</summary>
    public static void SendKeysDown(params (ushort vk, ushort scan, bool extended)[] keys)
    {
        var inputs = new INPUT[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            inputs[i].type = INPUT_KEYBOARD;
            inputs[i].u.ki.wVk = keys[i].vk;
            inputs[i].u.ki.wScan = keys[i].scan;
            inputs[i].u.ki.dwFlags = keys[i].extended ? KEYEVENTF_EXTENDEDKEY : 0;
        }
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    public static bool IsKeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    /// <summary>
    /// Brings a window to the foreground even when Windows' foreground lock would refuse (FileHub was
    /// woken by its keyboard hook, not by input to one of its own windows): joins the current
    /// foreground thread's input queue for the call, and as a last resort taps Alt, which lifts the lock.
    /// </summary>
    public static bool ForceForeground(IntPtr hwnd)
    {
        var fg = GetForegroundWindow();
        if (fg == hwnd) return true;
        uint me = GetCurrentThreadId(), other = fg == IntPtr.Zero ? 0 : GetWindowThreadProcessId(fg, out _);
        bool attached = other != 0 && other != me && AttachThreadInput(me, other, true);
        try { BringWindowToTop(hwnd); SetForegroundWindow(hwnd); }
        finally { if (attached) AttachThreadInput(me, other, false); }
        if (GetForegroundWindow() == hwnd) return true;
        SendKey(VK_MENU);
        SetForegroundWindow(hwnd);
        return GetForegroundWindow() == hwnd;
    }

    public static string? GetKnownFolder(Guid id)
    {
        if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var p) != 0 || p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUni(p); } finally { CoTaskMemFree(p); }
    }

    public static void SetDarkTitleBar(IntPtr hwnd, bool dark)
    {
        int v = dark ? 1 : 0;
        try { DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref v, sizeof(int)); } catch { }
    }

    public static void SetRoundedCorners(IntPtr hwnd)
    {
        int v = DWMWCP_ROUND;
        try { DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref v, sizeof(int)); } catch { }
    }

    // ---------------------------------------------------------------- drives

    [StructLayout(LayoutKind.Sequential)] private struct STORAGE_PROPERTY_QUERY { public int PropertyId; public int QueryType; public byte AdditionalParameters; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint code, ref STORAGE_PROPERTY_QUERY input, int inSize, byte[] output, int outSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint code, ref long input, int inSize, byte[] output, int outSize, out int returned, IntPtr overlapped);

    /// <summary>Where a file's data starts on its volume (first cluster), to read a hard drive's files in platter order;
    /// long.MaxValue when unknown (tiny files kept inside the MFT, other file systems).</summary>
    public static long FirstCluster(string path)
    {
        try
        {
            using var h = System.IO.File.OpenHandle(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete);
            long vcn = 0; var buf = new byte[32];   // RETRIEVAL_POINTERS_BUFFER: count, starting VCN, then the first extent's next VCN and LCN
            bool ok = DeviceIoControl(h, 0x00090073 /* FSCTL_GET_RETRIEVAL_POINTERS */, ref vcn, 8, buf, buf.Length, out _, IntPtr.Zero);
            if (!ok && Marshal.GetLastWin32Error() != 234 /* ERROR_MORE_DATA: more extents than fit, the first is there */) return long.MaxValue;
            return BitConverter.ToInt32(buf, 0) > 0 ? BitConverter.ToInt64(buf, 24) : long.MaxValue;
        }
        catch { return long.MaxValue; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE { public uint Version, ControlMask, StateMask; }
    [DllImport("kernel32.dll")]
    private static extern bool SetProcessInformation(IntPtr process, int infoClass, ref PROCESS_POWER_THROTTLING_STATE info, int size);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    /// <summary>
    /// false: never put FileHub in Windows' efficiency mode (slow cores, low clocks), which Windows otherwise does to a
    /// tray app with no window: it made the content pass ~3x slower on a hybrid CPU (0.3.47). true: Windows decides again.
    /// </summary>
    public static void AllowEfficiencyMode(bool allow) => AllowEfficiencyMode(GetCurrentProcess(), allow);

    /// <summary>The same for another process: FileHub's FFmpeg runs, windowless and so fair game for Windows' throttling.</summary>
    public static void AllowEfficiencyMode(IntPtr process, bool allow)
    {
        var s = new PROCESS_POWER_THROTTLING_STATE { Version = 1, ControlMask = allow ? 0u : 1u /* EXECUTION_SPEED */, StateMask = 0 };
        SetProcessInformation(process, 4 /* ProcessPowerThrottling */, ref s, Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
    }

    private static int _fullSpeed;
    /// <summary>Keeps FileHub out of efficiency mode while any background pass works (contents, thumbnails), counted so
    /// one pass finishing doesn't hand the other back to Windows.</summary>
    private static Timer? _release;
    private static string _releaseAfter = "";

    /// <summary>
    /// One compacting GC 10 s after the last pass scan ends, so the memory the scans' lookup sets and path strings took goes
    /// back to Windows now, not at the GC's next full collection hours later (FileHub sat at ~1 GB after start with ~455 MB
    /// in use). Waiting for quiet keeps it to one collection when the content and thumbnail scans end together at start,
    /// and runs it after both of their sets are garbage (0.3.134).
    /// </summary>
    public static void ReleaseMemorySoon(string after)
    {
        _releaseAfter = after;
        (_release ??= new Timer(_ => ReleaseMemory(_releaseAfter), null, Timeout.Infinite, Timeout.Infinite)).Change(10_000, Timeout.Infinite);
    }

    internal static void ReleaseMemory(string after)
    {
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        long before = me.PrivateMemorySize64;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);   // Aggressive: decommit what's free now
        long pause = sw.ElapsedMilliseconds;
        me.Refresh();
        Log.Info($"Memory released after {after}: private {before >> 20:N0} → {me.PrivateMemorySize64 >> 20:N0} MB, GC {pause} ms; .NET holds {GC.GetGCMemoryInfo(GCKind.Any).TotalCommittedBytes >> 20:N0} MB, index {App.Index.Index.LiveCount:N0} entries in {App.Index.Index.Count:N0} places");
    }

    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size, Tick; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);

    /// <summary>Seconds since the owner last used the keyboard or mouse.</summary>
    public static long IdleSeconds()
    {
        var i = new LastInput { Size = 8 };
        return GetLastInputInfo(ref i) ? unchecked((uint)Environment.TickCount - i.Tick) / 1000 : 0;
    }

    public static void FullSpeed(bool on)
    {
        int n = on ? Interlocked.Increment(ref _fullSpeed) : Interlocked.Decrement(ref _fullSpeed);
        if (on ? n == 1 : n == 0) AllowEfficiencyMode(!on);
    }

    /// <summary>
    /// How drive <paramref name="letter"/> is attached (BusType: 17 NVMe, 11 SATA, 7 USB, 12 SD…) and whether it has a
    /// seek penalty (a spinning disk); null where Windows can't say. Needs no admin rights.
    /// </summary>
    public static (int? bus, bool? seeks) DriveKind(char letter)
    {
        using var h = CreateFileW(@"\\.\" + letter + ":", 0, 3 /* share read + write */, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero);
        if (h.IsInvalid) return (null, null);
        var buf = new byte[1024];
        int? bus = QueryStorage(h, 0 /* StorageDeviceProperty */, buf) >= 32 ? BitConverter.ToInt32(buf, 28) : null;   // STORAGE_DEVICE_DESCRIPTOR.BusType
        bool? seeks = QueryStorage(h, 7 /* StorageDeviceSeekPenaltyProperty */, buf) >= 9 ? buf[8] != 0 : null;      // .IncursSeekPenalty
        return (bus, seeks);
    }

    private static int QueryStorage(Microsoft.Win32.SafeHandles.SafeFileHandle h, int property, byte[] buf)
    {
        var q = new STORAGE_PROPERTY_QUERY { PropertyId = property };
        return DeviceIoControl(h, 0x2D1400 /* IOCTL_STORAGE_QUERY_PROPERTY */, ref q, Marshal.SizeOf<STORAGE_PROPERTY_QUERY>(), buf, buf.Length, out int n, IntPtr.Zero) ? n : 0;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint code, IntPtr input, int inSize, byte[] output, int outSize, out int returned, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle h, int infoClass, byte[] output, int outSize);

    /// <summary>
    /// What stays the same for a drive's partition on any PC and under any letter: "gpt:{partition GUID}" on a GPT disk,
    /// else "sn:{64-bit volume serial}" (NTFS's full serial; exFAT/FAT's 32-bit one); null if Windows tells neither.
    /// Read-only, needs no admin rights.
    /// </summary>
    public static string? PartitionId(char letter)
    {
        using (var h = CreateFileW(@"\\.\" + letter + ":", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
        {
            var buf = new byte[256];
            // IOCTL_DISK_GET_PARTITION_INFO_EX: PartitionStyle 1 = GPT; PARTITION_INFORMATION_GPT.PartitionId sits at byte 48
            if (!h.IsInvalid && DeviceIoControl(h, 0x70048, IntPtr.Zero, 0, buf, buf.Length, out int n, IntPtr.Zero) && n >= 64 && BitConverter.ToInt32(buf, 0) == 1)
                return "gpt:" + new Guid(buf.AsSpan(48, 16)).ToString("D");
        }
        // FILE_ID_INFO.VolumeSerialNumber of the root folder (FSCTL_GET_NTFS_VOLUME_DATA would need admin rights)
        using (var h = CreateFileW(letter + @":\", 0x80 /* FILE_READ_ATTRIBUTES */, 7, IntPtr.Zero, 3, 0x02000000 /* BACKUP_SEMANTICS: open a folder */, IntPtr.Zero))
        {
            var buf = new byte[24];
            if (!h.IsInvalid && GetFileInformationByHandleEx(h, 18 /* FileIdInfo */, buf, buf.Length) && BitConverter.ToUInt64(buf, 0) != 0)
                return "sn:" + BitConverter.ToUInt64(buf, 0).ToString("X16");
        }
        return null;
    }
}
