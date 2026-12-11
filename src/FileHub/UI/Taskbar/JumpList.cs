using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.UI.Taskbar;

/// <summary>One jump list entry: an app's own task ("New Chat"), a recent or pinned item, or a separator.</summary>
public sealed class JumpEntry
{
    public string Title { get; init; } = "";
    public ImageSource? Icon { get; init; }
    public bool Separator { get; init; }
    internal object? Link { get; init; }   // IShellLinkW or IShellItem

    /// <summary>Runs it the way Windows' taskbar does: through a shortcut, so a Store app's tasks activate the app.</summary>
    public void Launch()
    {
        try
        {
            if (Link is JumpList.IShellLinkW && Link is JumpList.IPersistFile pf)
            {
                string tmp = Path.Combine(Path.GetTempPath(), "FileHub-jump.lnk");
                pf.Save(tmp, true);
                TaskbarManager.Run(tmp);
            }
            else if (Link is JumpList.IShellItem si && si.GetDisplayName(0x80028000, out IntPtr p) == 0)   // SIGDN_DESKTOPABSOLUTEPARSING
            {
                string path = Marshal.PtrToStringUni(p) ?? ""; Marshal.FreeCoTaskMem(p);
                TaskbarManager.Run(path);
            }
        }
        catch (Exception e) { Log.Warn($"Jump list: couldn't start {Title}: {e.Message}"); }
    }
}

/// <summary>
/// Reads a window's jump list, as Windows' taskbar shows it on right-click. Windows keeps each app's list in
/// %AppData%\Microsoft\Windows\Recent\CustomDestinations\&lt;hash&gt;.customDestinations-ms, the hash being a CRC-64 of its
/// AppUserModelID in capitals: a small header, then categories (named, "known" = Recent/Frequent, or Tasks) of
/// serialized shell links, which ShellLink's own IPersistStream loads. Recent/Frequent come from
/// IApplicationDocumentLists. Shortcut: reads only what's saved (an app that never wrote a list shows none).
/// </summary>
public static class JumpList
{
    private static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Recent");

    public static List<(string Category, List<JumpEntry> Items)> For(IntPtr hwnd) => For(AppIdCandidates(hwnd));

    /// <summary>A pinned app's list: its shortcut's AppUserModelID, else the default for its program.</summary>
    public static List<(string Category, List<JumpEntry> Items)> For(TaskItem pin) =>
        For((pin.AppId.Length > 0 ? new[] { pin.AppId } : []).Concat(pin.Exe.Length > 0 ? ExeIds(pin.Exe) : []));

    private static List<(string Category, List<JumpEntry> Items)> For(IEnumerable<string> ids)
    {
        var result = new List<(string, List<JumpEntry>)>();
        try
        {
            string? appId = null, file = null;
            foreach (var id in ids)
            {
                string f = Path.Combine(Dir, "CustomDestinations", Hash(id) + ".customDestinations-ms");
                if (File.Exists(f)) { appId = id; file = f; break; }
                if (appId == null && File.Exists(Path.Combine(Dir, "AutomaticDestinations", Hash(id) + ".automaticDestinations-ms"))) appId = id;
            }
            if (appId == null) return result;
            if (file != null) ReadCustom(file, appId, result);
            else AddKnown(appId, 0, result);   // no list of its own: Windows shows Recent
        }
        catch (Exception e) { Log.Warn("Jump list: " + e.Message); }
        return result;
    }

    /// <summary>The window's own AppUserModelID, a Store app's, then the default Windows gives an unpackaged program:
    /// its path with the known folder written as its GUID.</summary>
    private static IEnumerable<string> AppIdCandidates(IntPtr hwnd)
    {
        if (TaskList.AppIdOf(hwnd) is { } own) yield return own;
        if (PackagedAppId(hwnd) is { } packaged) yield return packaged;
        string exe = TaskList.ExeOf(hwnd);
        if (exe.Length == 0) yield break;
        foreach (var id in ExeIds(exe)) yield return id;
    }

    /// <summary>A Store app's AppUserModelID, from its process (its windows don't carry one), or null.</summary>
    public static string? PackagedAppId(IntPtr hwnd)
    {
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        IntPtr h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return null;
        var sb = new StringBuilder(260); uint len = 260;
        bool ok = GetApplicationUserModelId(h, ref len, sb) == 0;
        CloseHandle(h);
        return ok && sb.Length > 0 ? sb.ToString() : null;
    }

    /// <summary>The AppUserModelID Windows gives an unpackaged program: its path with the known folder as its GUID.</summary>
    private static IEnumerable<string> ExeIds(string exe)
    {
        foreach (var g in new[] { "6D809377-6AF0-444B-8957-A3773F02200E", "7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E", "1AC14E77-02E7-4E5D-B744-2EB1AE5198B7",
                                  "F38BF404-1D43-42F2-9305-67DE0B28FC23", "F1B32785-6FBA-4FCF-9D55-7B8E7F157091", "3EB685DB-65F9-4CF6-A03A-E3EF65729F3D" })
            if (Native.GetKnownFolder(new Guid(g)) is { } dir && exe.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase))
                yield return "{" + g + "}" + exe[dir.Length..];
        yield return exe;
    }

    /// <summary>Windows' jump list file name: CRC-64 (reflected, polynomial 0x92C64265D32139A4, no final xor) of the
    /// UTF-16 AppUserModelID in capitals, as hex without leading zeros. Checked against Explorer's own (f01b4d95cf55d32a).</summary>
    public static string Hash(string appId)
    {
        ulong crc = ulong.MaxValue;
        foreach (byte b in Encoding.Unicode.GetBytes(appId.ToUpperInvariant()))
        {
            crc ^= b;
            for (int i = 0; i < 8; i++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0x92C64265D32139A4UL : crc >> 1;
        }
        return crc.ToString("x");
    }

    private static void ReadCustom(string file, string appId, List<(string, List<JumpEntry>)> result)
    {
        byte[] data = File.ReadAllBytes(file);
        var stream = (IStream)Marshal.GetObjectForIUnknown(SHCreateMemStream(data, (uint)data.Length));
        try
        {
            if (ReadInt(stream) != 2) return;   // version
            int categories = ReadInt(stream);
            ReadInt(stream);
            for (int c = 0; c < categories; c++)
            {
                int type = ReadInt(stream);
                if (type == 1) { AddKnown(appId, ReadInt(stream) == 1 ? 1 : 0, result); SkipFooter(stream); continue; }   // 1 = Frequent, 2 = Recent
                string name = "";   // an app's own tasks: no heading (Windows 11 shows none either)
                if (type == 0)
                {
                    var len = new byte[2]; stream.Read(len, 2, IntPtr.Zero);
                    var chars = new byte[BitConverter.ToUInt16(len) * 2]; stream.Read(chars, chars.Length, IntPtr.Zero);
                    name = Indirect(Encoding.Unicode.GetString(chars));
                }
                else if (type != 2) return;   // unknown layout: stop rather than misread
                int count = ReadInt(stream);
                var items = new List<JumpEntry>();
                for (int i = 0; i < count; i++) if (ReadEntry(stream) is { } e) items.Add(e);
                if (items.Count > 0) result.Add((name, items));
                SkipFooter(stream);
            }
        }
        finally { Marshal.ReleaseComObject(stream); }
    }

    private static JumpEntry? ReadEntry(IStream s)
    {
        var g = new byte[16]; s.Read(g, 16, IntPtr.Zero);
        var obj = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(g))!);
        if (obj is not IPersistStream ps) throw new InvalidDataException("not a stream object");
        ps.Load(s);
        if (obj is IShellLinkW link)
        {
            var store = (Native.IPropertyStore)obj;
            if (PropBool(store, new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 6)) return new JumpEntry { Separator = true };   // IsDestListSeparator
            string title = PropString(store, new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"), 2) ?? "";   // PKEY_Title
            var sb = new StringBuilder(1024);
            if (title.Length == 0) { link.GetDescription(sb, sb.Capacity); title = sb.ToString(); }
            sb.Clear(); link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0); string path = sb.ToString();
            if (title.Length == 0) title = Path.GetFileNameWithoutExtension(path);
            sb.Clear(); link.GetIconLocation(sb, sb.Capacity, out int idx);
            return new JumpEntry { Title = Indirect(title), Icon = IconOf(sb.ToString(), idx, path), Link = obj };
        }
        if (obj is IShellItem item && item.GetDisplayName(0, out IntPtr n) == 0)   // SIGDN_NORMALDISPLAY
        {
            string title = Marshal.PtrToStringUni(n) ?? ""; Marshal.FreeCoTaskMem(n);
            string path = item.GetDisplayName(0x80028000, out IntPtr p) == 0 ? TakeString(p) : "";
            return new JumpEntry { Title = title, Icon = path.Length > 0 ? ShellImaging.FromShell(path, 16, Native.SIIGBF_ICONONLY) : null, Link = obj };
        }
        return null;
    }

    /// <summary>Recent (0) or Frequent (1) items Windows keeps for the app.</summary>
    private static void AddKnown(string appId, int list, List<(string, List<JumpEntry>)> result)
    {
        try
        {
            var docs = (IApplicationDocumentLists)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("86bec222-30f2-47e0-9f25-60d11cd75c28"))!)!;
            docs.SetAppID(appId);
            var iid = typeof(IObjectArray).GUID;
            if (docs.GetList(list, 10, ref iid, out object o) != 0 || o is not IObjectArray arr) return;
            arr.GetCount(out uint n);
            var items = new List<JumpEntry>();
            var itemIid = typeof(IShellItem).GUID;
            for (uint i = 0; i < n; i++)
                if (arr.GetAt(i, ref itemIid, out object it) == 0 && it is IShellItem si && si.GetDisplayName(0, out IntPtr name) == 0)
                {
                    string path = si.GetDisplayName(0x80028000, out IntPtr p) == 0 ? TakeString(p) : "";
                    items.Add(new JumpEntry { Title = TakeString(name), Icon = path.Length > 0 ? ShellImaging.FromShell(path, 16, Native.SIIGBF_ICONONLY) : null, Link = si });
                }
            if (items.Count > 0) result.Add((list == 1 ? "Frequent" : "Recent", items));
        }
        catch (Exception e) { Log.Warn("Jump list recent items: " + e.Message); }
    }

    private static ImageSource? IconOf(string file, int index, string target)
    {
        file = Environment.ExpandEnvironmentVariables(file);
        var small = new IntPtr[1];
        if (file.Length > 0 && ExtractIconExW(file, index, null, small, 1) > 0 && small[0] != IntPtr.Zero)
        {
            try { var b = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(small[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); b.Freeze(); return b; }
            catch { }
            finally { Native.DestroyIcon(small[0]); }
        }
        return target.Length > 0 ? ShellImaging.FromShell(target, 16, Native.SIIGBF_ICONONLY) : null;
    }

    private static int ReadInt(IStream s) { var b = new byte[4]; s.Read(b, 4, IntPtr.Zero); return BitConverter.ToInt32(b); }

    private static void SkipFooter(IStream s)
    {
        var b = new byte[4];
        IntPtr read = Marshal.AllocHGlobal(4);
        try
        {
            s.Read(b, 4, read);
            if (Marshal.ReadInt32(read) == 4 && BitConverter.ToUInt32(b) == 0xBABFFBAB) return;
            s.Seek(-Marshal.ReadInt32(read), 1, IntPtr.Zero);   // STREAM_SEEK_CUR: not a footer, put it back
        }
        finally { Marshal.FreeHGlobal(read); }
    }

    /// <summary>"@shell32.dll,-1234" or "@{Package?ms-resource://...}" → the text it points to.</summary>
    private static string Indirect(string s)
    {
        if (!s.StartsWith('@')) return s;
        var sb = new StringBuilder(512);
        return SHLoadIndirectString(s, sb, sb.Capacity, IntPtr.Zero) == 0 ? sb.ToString() : s;
    }

    private static string TakeString(IntPtr p) { try { return Marshal.PtrToStringUni(p) ?? ""; } finally { Marshal.FreeCoTaskMem(p); } }

    private static string? PropString(Native.IPropertyStore store, Guid fmt, uint pid)
    {
        var key = new Native.PROPERTYKEY(fmt, pid);
        if (store.GetValue(ref key, out var pv) != 0) return null;
        try { return Native.PropVariantToStringAlloc(ref pv, out IntPtr s) == 0 ? TakeString(s) : null; }
        finally { Native.PropVariantClear(ref pv); }
    }

    private static bool PropBool(Native.IPropertyStore store, Guid fmt, uint pid)
    {
        var key = new Native.PROPERTYKEY(fmt, pid);
        if (store.GetValue(ref key, out var pv) != 0) return false;
        try { return PropVariantToBoolean(ref pv, out bool b) == 0 && b; }
        finally { Native.PropVariantClear(ref pv); }
    }

    // ------------------------------------------------------------------ COM

    [ComImport, Guid("00000109-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPersistStream
    {
        void GetClassID(out Guid clsid);
        [PreserveSig] int IsDirty();
        void Load(IStream stm);
        void Save(IStream stm, bool clearDirty);
        void GetSizeMax(out long size);
    }

    [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPersistFile
    {
        void GetClassID(out Guid clsid);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string file, bool remember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellLinkW
    {
        void GetPath([MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr findData, uint flags);
        void GetIDList(out IntPtr pidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int cmd);
        void SetShowCmd(int cmd);
        void GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int cch, out int index);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(uint sigdn, out IntPtr name);
    }

    [ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IObjectArray
    {
        [PreserveSig] int GetCount(out uint n);
        [PreserveSig] int GetAt(uint i, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }

    [ComImport, Guid("3c594f9f-9f30-47a1-979a-c9e83d3d0a06"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IApplicationDocumentLists
    {
        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
        [PreserveSig] int GetList(int list, uint items, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }

    [DllImport("shlwapi.dll")] private static extern IntPtr SHCreateMemStream(byte[] data, uint len);
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] private static extern int SHLoadIndirectString(string src, StringBuilder buf, int cch, IntPtr reserved);
    [DllImport("propsys.dll")] private static extern int PropVariantToBoolean(ref Native.PROPVARIANT pv, [MarshalAs(UnmanagedType.Bool)] out bool b);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint ExtractIconExW(string file, int index, IntPtr[]? large, IntPtr[]? small, uint n);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(IntPtr process, ref uint len, StringBuilder id);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
}
