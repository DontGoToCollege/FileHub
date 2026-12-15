using System.Runtime.InteropServices;
using System.Windows.Interop;
using FileHub.UI.Common;
using FileHub.UI.Explorer;

namespace FileHub.Platform;

/// <summary>
/// Puts a FileHub Explorer window on Windows' Shell Windows list and answers what other programs ask an Explorer
/// window (its folder, the items in view order, the selection, the sort column), so an image viewer's "use Explorer's
/// sort order" walks the folder in FileHub's order. Read-only apart from selecting a file ("show in folder"): anything
/// else that would drive the window answers E_NOTIMPL.
/// Registered as a browser window with its folder (SWC_BROWSER + OnNavigate): Windows' "open folder and select item"
/// (shell32!SHOpenOrGetWebBrowserApp) opens the folder, here through "Open folders in FileHub", then on each
/// WindowRegistered event looks for an SWC_BROWSER window on that folder, for 20 s, and selects the file in it.
/// </summary>
[ComVisible(true), ClassInterface(ClassInterfaceType.None), ComDefaultInterface(typeof(IWebBrowser2))]
public sealed class ShellWindow : IWebBrowser2, IOleServiceProvider, IShellBrowser, IShellView, IFolderView, IFolderView2, IPersistIDList, ICustomQueryInterface
{
    // .NET objects are agile (free-threaded marshaler), so other processes' calls would arrive on worker threads, and
    // input-synchronous ones (IOleWindow.GetWindow) fail there. Refusing IMarshal/IAgileObject makes COM marshal them
    // like Explorer's own: every call runs on the window's thread.
    internal static CustomQueryInterfaceResult NotAgile(ref Guid iid, out IntPtr ppv)
    {
        ppv = IntPtr.Zero;
        return iid == IID_IMarshal || iid == IID_IAgileObject ? CustomQueryInterfaceResult.Failed : CustomQueryInterfaceResult.NotHandled;
    }
    public CustomQueryInterfaceResult GetInterface(ref Guid iid, out IntPtr ppv)
    {
        // IWebBrowser2 extends IWebBrowserApp and IWebBrowser, so one vtable answers all three (GlassHouse's EggShell asks for IWebBrowserApp)
        if (iid == IID_IWebBrowserApp || iid == IID_IWebBrowser)
        {
            ppv = Marshal.GetComInterfaceForObject(this, typeof(IWebBrowser2), CustomQueryInterfaceMode.Ignore);
            return CustomQueryInterfaceResult.Handled;
        }
        if (iid == IID_IOleWindow)   // IShellBrowser's base; source-generated COM clients cast to it before GetWindow
        {
            ppv = Marshal.GetComInterfaceForObject(this, typeof(IShellBrowser), CustomQueryInterfaceMode.Ignore);
            return CustomQueryInterfaceResult.Handled;
        }
        return NotAgile(ref iid, out ppv);
    }
    private static readonly Guid IID_IWebBrowserApp = new("0002DF05-0000-0000-C000-000000000046");
    private static readonly Guid IID_IWebBrowser = new("EAB22AC1-30C1-11CF-A7EB-0000C05BAE0B");
    private static readonly Guid IID_IOleWindow = new("00000114-0000-0000-C000-000000000046");
    private static readonly Guid IID_IMarshal = new("00000003-0000-0000-C000-000000000046");
    private static readonly Guid IID_IAgileObject = new("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90");

    private const int S_OK = 0, S_FALSE = 1, E_NOTIMPL = unchecked((int)0x80004001), E_NOINTERFACE = unchecked((int)0x80004002), E_FAIL = unchecked((int)0x80004005);
    private const uint SVGIO_BACKGROUND = 0, SVGIO_SELECTION = 1, SVGIO_ALLVIEW = 2, SVGIO_TYPE_MASK = 0xF;
    private const int SWC_BROWSER = 1;
    private static readonly Guid CLSID_ShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    private static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid SID_SWebBrowserApp = new("0002DF05-0000-0000-C000-000000000046");
    private static readonly Guid IID_IShellBrowser = new("000214E2-0000-0000-C000-000000000046");
    private static readonly Guid IID_IFolderView = new("CDE725B0-CCC9-4519-917E-325D72FAB4CE");
    private static readonly Guid IID_IDispatch = new("00020400-0000-0000-C000-000000000046");
    private static readonly Guid IID_IShellItem = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
    private static readonly Guid IID_IShellItem2 = new("7E9FB0D3-919F-4307-AB2E-9B1860310C93");
    private static readonly Guid IID_IShellItemArray = new("B63EA76D-1F85-456F-A19C-48159EFA858B");
    private static readonly Guid IID_IEnumIDList = new("000214F2-0000-0000-C000-000000000046");
    private static readonly Guid IID_IDataObject = new("0000010E-0000-0000-C000-000000000046");

    private readonly ExplorerWindow _win;
    private readonly IntPtr _hwnd, _tab;
    private IShellWindows? _list;
    private int _cookie;

    private ShellWindow(ExplorerWindow win, IntPtr hwnd)
    {
        _win = win; _hwnd = hwnd;
        // programs tell Explorer's active tab by its ShellTabWindowClass child: give FileHub's window one (hidden)
        _tab = CreateWindowExW(0, TabClass(), null, 0x40000000 /*WS_CHILD*/, 0, 0, 0, 0, hwnd, 0, GetModuleHandleW(null), 0);
    }

    private static readonly int TaskbarCreated = RegisterWindowMessageW("TaskbarCreated");

    /// <summary>Puts the window on the list, and back on it after Explorer restarts (its new list starts empty).</summary>
    public static ShellWindow Register(ExplorerWindow win)
    {
        var w = new ShellWindow(win, new WindowInteropHelper(win).Handle);
        w.Add();
        HwndSource.FromHwnd(w._hwnd)?.AddHook((IntPtr h, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
        {
            if (msg == TaskbarCreated) win.Dispatcher.BeginInvoke(() => { w.Revoke(); w.Add(); });   // also sent without a restart (DPI, theme): harmless
            return IntPtr.Zero;
        });
        return w;
    }

    private void Add()
    {
        try
        {
            var list = (IShellWindows)Activator.CreateInstance(System.Type.GetTypeFromCLSID(CLSID_ShellWindows)!)!;
            // the folder must be on the entry before WindowRegistered fires, or the waiting "show in folder" misses it
            object loc = (object?)Location() ?? DBNull.Value, root = null!;
            if (loc is byte[]) list.RegisterPending(GetCurrentThreadId(), ref loc, ref root, SWC_BROWSER, out _);
            int hr = list.Register(this, (int)_hwnd, SWC_BROWSER, out _cookie);
            if (hr < 0) Log.Warn($"Shell Windows: Register failed 0x{hr:X8}"); else { _list = list; Located(); }
        }
        catch (Exception ex) { Log.Warn("Shell Windows: " + ex.Message); }   // Explorer not running
    }

    /// <summary>The folder shown as a PIDL in a byte array (VT_ARRAY|VT_UI1, as Explorer passes one), or null.</summary>
    private byte[]? Location()
    {
        var pidl = Pidl(FolderPath);
        if (pidl == IntPtr.Zero) return null;
        try { var bytes = new byte[ILGetSize(pidl)]; Marshal.Copy(pidl, bytes, 0, bytes.Length); return bytes; }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    /// <summary>Tells the list the folder shown (after a navigation or a tab switch).</summary>
    public void Located()
    {
        if (_list == null || Location() is not { } bytes) return;
        try { object loc = bytes; _list.OnNavigate(_cookie, ref loc); }
        catch (Exception ex) { Log.Warn("Shell Windows: OnNavigate " + ex.Message); }
    }

    public void Revoke()
    {
        try { _list?.Revoke(_cookie); } catch { /* Explorer restarted: the list is gone anyway */ }
        _list = null;
    }

    // ---------------------------------------------------------------- what the window shows

    // COM calls from other programs arrive on worker threads (.NET objects are agile): read the window on its own thread
    private T Ui<T>(Func<T> f) => _win.Dispatcher.CheckAccess() ? f() : _win.Dispatcher.Invoke(f);
    private ExplorerPane? Pane => _win.ActivePane;
    private string? FolderPath => Ui(() => Pane is { } p && !p.Tab.Path.StartsWith("::") ? p.Tab.Path : null);

    private IReadOnlyList<FileItem> Shown(uint flags) => Ui(() => ShownOnUi(flags));
    private IReadOnlyList<FileItem> ShownOnUi(uint flags)
    {
        var all = Pane?.FileList.Items;
        if (all == null) return [];
        switch (flags & SVGIO_TYPE_MASK)
        {
            case SVGIO_ALLVIEW:
            case SVGIO_BACKGROUND: return all.ToList();   // Explorer lists everything for SVGIO_FLAG_VIEWORDER alone, and EggShell asks that way
            case SVGIO_SELECTION:   // always in view order, whatever order they were picked in
                var sel = new HashSet<FileItem>(Pane!.FileList.SelectedItems);
                return all.Where(sel.Contains).ToList();
            default: return [];
        }
    }

    // a sleeping drive: SHParseDisplayName reads the folder and spins the disk up (5 s on the window's thread); a simple PIDL reads nothing
    private static IntPtr Pidl(string? path) => path == null ? IntPtr.Zero
        : DriveState.IsAsleep(path) ? SHSimpleIDListFromPath(path)
        : Native.SHParseDisplayName(path, IntPtr.Zero, out var p, 0, out _) == 0 ? p : IntPtr.Zero;
    // files get a simple PIDL (no disk access, ~5 µs; a full parse is ~0.4 ms, seconds for a big folder); folders a real one
    private static IntPtr ItemPidl(FileItem i) => i.IsDirectory ? Pidl(i.FullPath) : SHSimpleIDListFromPath(i.FullPath);

    private static int QI(object o, Guid riid, out IntPtr ppv)
    {
        var unk = Marshal.GetIUnknownForObject(o);
        try { return Marshal.QueryInterface(unk, ref riid, out ppv); } finally { Marshal.Release(unk); }
    }

    /// <summary>The folder as riid (IShellItem, IShellFolder, IPersistFolder2…).</summary>
    private int Folder(Guid riid, out IntPtr ppv)
    {
        ppv = IntPtr.Zero;
        var pidl = Pidl(FolderPath);
        if (pidl == IntPtr.Zero) return E_FAIL;
        try { return riid == IID_IShellItem || riid == IID_IShellItem2 ? SHCreateItemFromIDList(pidl, ref riid, out ppv) : SHBindToObject(IntPtr.Zero, pidl, IntPtr.Zero, ref riid, out ppv); }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    /// <summary>Items as an IShellItemArray, IEnumIDList or IDataObject.</summary>
    private int ItemsAs(IReadOnlyList<FileItem> items, Guid riid, out IntPtr ppv)
    {
        ppv = IntPtr.Zero;
        if (riid == IID_IEnumIDList) return QI(new PidlEnum(items.ToArray()), riid, out ppv);
        if (riid != IID_IShellItemArray && riid != IID_IDataObject) return E_NOINTERFACE;
        var abs = items.Select(ItemPidl).Where(p => p != IntPtr.Zero).ToArray();
        var folder = Pidl(FolderPath);
        try
        {
            if (abs.Length == 0) return E_FAIL;
            if (riid == IID_IShellItemArray) return SHCreateShellItemArrayFromIDLists((uint)abs.Length, abs, out ppv);
            return SHCreateDataObject(folder, (uint)abs.Length, abs.Select(ILFindLastID).ToArray(), IntPtr.Zero, ref riid, out ppv);
        }
        finally { foreach (var p in abs) Marshal.FreeCoTaskMem(p); Marshal.FreeCoTaskMem(folder); }
    }

    private int IndexFrom(int start, out int index)
    {
        index = Ui(() =>
        {
            var all = Pane?.FileList.Items;
            var sel = Pane == null ? null : new HashSet<FileItem>(Pane.FileList.SelectedItems);
            for (int i = Math.Max(start, 0); all != null && i < all.Count; i++) if (sel!.Contains(all[i])) return i;
            return -1;
        });
        return index >= 0 ? S_OK : S_FALSE;
    }

    // ---------------------------------------------------------------- IServiceProvider

    public int QueryService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject)
    {
        ppvObject = IntPtr.Zero;
        if (guidService == SID_STopLevelBrowser || guidService == IID_IShellBrowser || guidService == SID_SWebBrowserApp || guidService == IID_IFolderView)
            return QI(this, riid, out ppvObject);
        return E_NOINTERFACE;
    }

    // ---------------------------------------------------------------- IShellBrowser / IShellView (one object here)

    public int GetWindow(out IntPtr phwnd) { phwnd = _tab != IntPtr.Zero ? _tab : _hwnd; return S_OK; }
    public int ContextSensitiveHelp(int fEnterMode) => E_NOTIMPL;
    public int InsertMenusSB(IntPtr hmenuShared, IntPtr lpMenuWidths) => E_NOTIMPL;
    public int SetMenuSB(IntPtr hmenuShared, IntPtr holemenuRes, IntPtr hwndActiveObject) => E_NOTIMPL;
    public int RemoveMenusSB(IntPtr hmenuShared) => E_NOTIMPL;
    public int SetStatusTextSB(IntPtr pszStatusText) => E_NOTIMPL;
    public int EnableModelessSB(int fEnable) => E_NOTIMPL;
    public int TranslateAcceleratorSB(IntPtr pmsg, ushort wID) => E_NOTIMPL;
    public int BrowseObject(IntPtr pidl, uint wFlags) => E_NOTIMPL;
    public int GetViewStateStream(uint grfMode, out IntPtr ppStrm) { ppStrm = IntPtr.Zero; return E_NOTIMPL; }
    public int GetControlWindow(uint id, out IntPtr phwnd) { phwnd = IntPtr.Zero; return E_NOTIMPL; }
    public int SendControlMsg(uint id, uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr pret) { pret = IntPtr.Zero; return E_NOTIMPL; }
    public int QueryActiveShellView(out IntPtr ppshv) => QI(this, typeof(IShellView).GUID, out ppshv);
    public int OnViewWindowActive(IntPtr pshv) => E_NOTIMPL;
    public int SetToolbarItems(IntPtr lpButtons, uint nButtons, uint uFlags) => E_NOTIMPL;

    public int TranslateAccelerator(IntPtr pmsg) => S_FALSE;
    public int EnableModeless(int fEnable) => E_NOTIMPL;
    public int UIActivate(uint uState) => E_NOTIMPL;
    public int Refresh() => E_NOTIMPL;
    public int CreateViewWindow(IntPtr psvPrevious, IntPtr pfs, IntPtr psb, IntPtr prcView, out IntPtr phWnd) { phWnd = IntPtr.Zero; return E_NOTIMPL; }
    public int DestroyViewWindow() => E_NOTIMPL;
    public int GetCurrentInfo(IntPtr pfs) => E_NOTIMPL;
    public int AddPropertySheetPages(uint dwReserved, IntPtr pfn, IntPtr lparam) => E_NOTIMPL;
    public int SaveViewState() => E_NOTIMPL;
    /// <summary>"Show in folder" from other programs: selects the file if this window shows its folder.</summary>
    public int SelectItem(IntPtr pidlItem, uint uFlags)
    {
        const uint SVSI_SELECT = 1, SVSI_DESELECTOTHERS = 4;
        var path = ItemPath(pidlItem);
        Log.Info($"Shell Windows: another program selects {path ?? "(nothing)"}, flags 0x{uFlags:X}");
        if ((uFlags & SVSI_SELECT) == 0)
        {
            // "show in folder" clears the selection first (SVSI_DESELECTOTHERS, no item): failing that aborted it
            if ((uFlags & SVSI_DESELECTOTHERS) != 0) Ui(() => { Pane?.FileList.ClearSelection(); return true; });
            return S_OK;
        }
        return path != null && Ui(() =>
        {
            if (Pane is not { } p) return false;
            if (p.FileList.SelectPath(path, add: (uFlags & SVSI_DESELECTOTHERS) == 0)) return true;
            // a window just opened for "show in folder" is still reading the folder: select the file once it's loaded
            if (!p.Tab.IsLoading || !string.Equals(System.IO.Path.GetDirectoryName(path)?.TrimEnd('\\'), p.Tab.Path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return false;
            p.Tab.RequestSelect(path);
            return true;
        }) ? S_OK : E_FAIL;
    }

    /// <summary>A child PIDL (relative to the folder shown, as SelectItem gets it) or a full one, as a file system path.</summary>
    private string? ItemPath(IntPtr pidl)
    {
        if (pidl == IntPtr.Zero) return null;
        ushort cb = (ushort)Marshal.ReadInt16(pidl);
        bool child = cb > 0 && Marshal.ReadInt16(pidl, cb) == 0;
        var folder = child ? Pidl(FolderPath) : IntPtr.Zero;
        if (child && folder == IntPtr.Zero) return null;
        var full = child ? ILCombine(folder, pidl) : pidl;
        try { return SHGetNameFromIDList(full, 0x80058000 /*SIGDN_FILESYSPATH*/, out var name) == 0 ? Take(name) : null; }
        finally { if (child) { Marshal.FreeCoTaskMem(full); Marshal.FreeCoTaskMem(folder); } }
        static string? Take(IntPtr p) { try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); } }
    }
    public int GetItemObject(uint uItem, ref Guid riid, out IntPtr ppv)
    {
        if ((uItem & SVGIO_TYPE_MASK) == SVGIO_BACKGROUND)
        {
            ppv = IntPtr.Zero;
            return riid == IID_IDispatch ? QI(new FolderViewScript(this), riid, out ppv) : E_NOINTERFACE;
        }
        return ItemsAs(Shown(uItem), riid, out ppv);
    }

    // ---------------------------------------------------------------- IPersistIDList (the view's folder)

    public int GetClassID(out Guid pClassID) { pClassID = Guid.Empty; return E_NOTIMPL; }
    public int SetIDList(IntPtr pidl) => E_NOTIMPL;
    public int GetIDList(out IntPtr ppidl) { ppidl = Pidl(FolderPath); return ppidl == IntPtr.Zero ? E_FAIL : S_OK; }

    // ---------------------------------------------------------------- IFolderView / IFolderView2

    public int GetCurrentViewMode(out uint pViewMode) { pViewMode = 4; return S_OK; }   // FVM_DETAILS
    public int SetCurrentViewMode(uint ViewMode) => E_NOTIMPL;
    public int GetFolder(ref Guid riid, out IntPtr ppv) => Folder(riid, out ppv);
    public int Item(int iItemIndex, out IntPtr ppidl)
    {
        ppidl = IntPtr.Zero;
        var all = Shown(SVGIO_ALLVIEW);
        if (iItemIndex < 0 || iItemIndex >= all.Count) return E_FAIL;
        var abs = ItemPidl(all[iItemIndex]);
        if (abs == IntPtr.Zero) return E_FAIL;
        ppidl = ILClone(ILFindLastID(abs));
        Marshal.FreeCoTaskMem(abs);
        return S_OK;
    }
    public int ItemCount(uint uFlags, out int pcItems) { pcItems = Shown(uFlags).Count; return S_OK; }
    public int Items(uint uFlags, ref Guid riid, out IntPtr ppv) => ItemsAs(Shown(uFlags), riid, out ppv);
    public int GetSelectionMarkedItem(out int piItem) => IndexFrom(0, out piItem);
    public int GetFocusedItem(out int piItem) => IndexFrom(0, out piItem);
    public int GetItemPosition(IntPtr pidl, out long ppt) { ppt = 0; return E_NOTIMPL; }
    public int GetSpacing(IntPtr ppt) => E_NOTIMPL;
    public int GetDefaultSpacing(IntPtr ppt) => E_NOTIMPL;
    public int GetAutoArrange() => S_OK;
    public int SelectItem(int iItem, uint dwFlags) => E_NOTIMPL;
    public int SelectAndPositionItems(uint cidl, IntPtr apidl, IntPtr apt, uint dwFlags)
    {
        int hr = E_FAIL;
        for (int i = 0; i < cidl; i++) if (SelectItem(Marshal.ReadIntPtr(apidl, i * IntPtr.Size), i == 0 ? dwFlags : dwFlags & ~4u /*keep earlier ones*/) == S_OK) hr = S_OK;
        return hr;
    }

    public int SetGroupBy(IntPtr key, int fAscending) => E_NOTIMPL;
    public int GetGroupBy(IntPtr pkey, out int pfAscending) { pfAscending = 0; return E_NOTIMPL; }
    public int SetViewProperty(IntPtr pidl, IntPtr propkey, IntPtr propvar) => E_NOTIMPL;
    public int GetViewProperty(IntPtr pidl, IntPtr propkey, IntPtr ppropvar) => E_NOTIMPL;
    public int SetTileViewProperties(IntPtr pidl, IntPtr pszPropList) => E_NOTIMPL;
    public int SetExtendedTileViewProperties(IntPtr pidl, IntPtr pszPropList) => E_NOTIMPL;
    public int SetText(int iType, IntPtr pwszText) => E_NOTIMPL;
    public int SetCurrentFolderFlags(uint dwMask, uint dwFlags) => E_NOTIMPL;
    public int GetCurrentFolderFlags(out uint pdwFlags) { pdwFlags = 0; return S_OK; }
    public int GetSortColumnCount(out int pcColumns) { pcColumns = 1; return S_OK; }
    public int SetSortColumns(IntPtr rgSortColumns, int cColumns) => E_NOTIMPL;
    public int GetSortColumns(IntPtr rgSortColumns, int cColumns)
    {
        var sort = Ui(() => Pane is { } p ? (p.Tab.SortBy, p.Tab.SortDescending) : default);
        if (cColumns < 1 || sort.SortBy == null) return E_FAIL;
        string name = sort.SortBy switch
        {
            "Modified" => "System.DateModified", "Created" => "System.DateCreated", "Size" => "System.Size", "Type" => "System.ItemTypeText",
            "Extension" => "System.FileExtension", "Date" => "System.ItemDate", "Location" => "System.ItemFolderPathDisplay",
            var s when s.StartsWith("prop:") => s[5..], _ => "System.ItemNameDisplay",
        };
        if (PSGetPropertyKeyFromName(name, rgSortColumns) < 0) PSGetPropertyKeyFromName("System.ItemNameDisplay", rgSortColumns);
        Marshal.WriteInt32(rgSortColumns, 20, sort.SortDescending ? -1 : 1);   // SORTCOLUMN = PROPERTYKEY (20 bytes) + direction
        return S_OK;
    }
    public int GetItem(int iItem, ref Guid riid, out IntPtr ppv)
    {
        ppv = IntPtr.Zero;
        var all = Shown(SVGIO_ALLVIEW);
        if (iItem < 0 || iItem >= all.Count) return E_FAIL;
        var abs = ItemPidl(all[iItem]);
        if (abs == IntPtr.Zero) return E_FAIL;
        try { return SHCreateItemFromIDList(abs, ref riid, out ppv); } finally { Marshal.FreeCoTaskMem(abs); }
    }
    public int GetVisibleItem(int iStart, int fPrevious, out int piItem) { piItem = -1; return E_NOTIMPL; }
    public int GetSelectedItem(int iStart, out int piItem) => IndexFrom(iStart, out piItem);
    public int GetSelection(int fNoneImpliesFolder, out IntPtr ppsia)
    {
        var sel = Shown(SVGIO_SELECTION);
        if (sel.Count > 0 || fNoneImpliesFolder == 0) return ItemsAs(sel, IID_IShellItemArray, out ppsia);
        ppsia = IntPtr.Zero;
        var pidl = Pidl(FolderPath);
        if (pidl == IntPtr.Zero) return E_FAIL;
        try { return SHCreateShellItemArrayFromIDLists(1, [pidl], out ppsia); } finally { Marshal.FreeCoTaskMem(pidl); }
    }
    public int GetSelectionState(IntPtr pidl, out uint pdwFlags) { pdwFlags = 0; return E_NOTIMPL; }
    public int InvokeVerbOnSelection(IntPtr pszVerb) => E_NOTIMPL;
    public int SetViewModeAndIconSize(int uViewMode, int iImageSize) => E_NOTIMPL;
    public int GetViewModeAndIconSize(out int puViewMode, out int piImageSize) { puViewMode = 4; piImageSize = 16; return S_OK; }
    public int SetGroupSubsetCount(uint cVisibleRows) => E_NOTIMPL;
    public int GetGroupSubsetCount(out uint pcVisibleRows) { pcVisibleRows = 0; return E_NOTIMPL; }
    public int SetRedraw(int fRedrawOn) => E_NOTIMPL;
    public int IsMoveInSameFolder() => S_FALSE;
    public int DoRename() => E_NOTIMPL;

    // ---------------------------------------------------------------- IWebBrowser2 (what scripts and HWND lookups read)

    public nint HWND => _hwnd;
    public string LocationURL => FolderPath is { } p && Uri.TryCreate(p, UriKind.Absolute, out var u) ? u.AbsoluteUri : "";
    public string LocationName => Ui(() => Pane?.Tab.Title ?? "");
    public object Document => new FolderViewScript(this);
    public bool Visible { get => Ui(() => _win.IsVisible); set => throw new NotImplementedException(); }
    public int ReadyState => 4;   // READYSTATE_COMPLETE
    public bool Busy => false;
    public string Name => "FileHub";
    public string FullName => Environment.ProcessPath ?? "";
    public string Path => System.IO.Path.GetDirectoryName(Environment.ProcessPath) + "\\";
    public string Type => "FileHub";
    public object Application => this;
    public object Parent => this;
    public object Container => null!;
    public bool TopLevelContainer => true;

    void IWebBrowser2.GoBack() => throw new NotImplementedException();
    void IWebBrowser2.GoForward() => throw new NotImplementedException();
    void IWebBrowser2.GoHome() => throw new NotImplementedException();
    void IWebBrowser2.GoSearch() => throw new NotImplementedException();
    void IWebBrowser2.Navigate(string URL, ref object Flags, ref object TargetFrameName, ref object PostData, ref object Headers) => throw new NotImplementedException();
    void IWebBrowser2.Refresh() => throw new NotImplementedException();
    void IWebBrowser2.Refresh2(ref object Level) => throw new NotImplementedException();
    void IWebBrowser2.Stop() => throw new NotImplementedException();
    int IWebBrowser2.Left { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    int IWebBrowser2.Top { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    int IWebBrowser2.Width { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    int IWebBrowser2.Height { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    void IWebBrowser2.Quit() => throw new NotImplementedException();
    void IWebBrowser2.ClientToWindow(ref int pcx, ref int pcy) => throw new NotImplementedException();
    void IWebBrowser2.PutProperty(string Property, object vtValue) => throw new NotImplementedException();
    object IWebBrowser2.GetProperty(string Property) => throw new NotImplementedException();
    bool IWebBrowser2.StatusBar { get => false; set => throw new NotImplementedException(); }
    string IWebBrowser2.StatusText { get => ""; set => throw new NotImplementedException(); }
    int IWebBrowser2.ToolBar { get => 0; set => throw new NotImplementedException(); }
    bool IWebBrowser2.MenuBar { get => false; set => throw new NotImplementedException(); }
    bool IWebBrowser2.FullScreen { get => false; set => throw new NotImplementedException(); }
    void IWebBrowser2.Navigate2(ref object URL, ref object Flags, ref object TargetFrameName, ref object PostData, ref object Headers) => throw new NotImplementedException();
    int IWebBrowser2.QueryStatusWB(int cmdID) => throw new NotImplementedException();
    void IWebBrowser2.ExecWB(int cmdID, int cmdexecopt, ref object pvaIn, ref object pvaOut) => throw new NotImplementedException();
    void IWebBrowser2.ShowBrowserBar(ref object pvaClsid, ref object pvarShow, ref object pvarSize) => throw new NotImplementedException();
    bool IWebBrowser2.Offline { get => false; set => throw new NotImplementedException(); }
    bool IWebBrowser2.Silent { get => true; set => throw new NotImplementedException(); }
    bool IWebBrowser2.RegisterAsBrowser { get => false; set => throw new NotImplementedException(); }
    bool IWebBrowser2.RegisterAsDropTarget { get => false; set => throw new NotImplementedException(); }
    bool IWebBrowser2.TheaterMode { get => false; set => throw new NotImplementedException(); }
    bool IWebBrowser2.AddressBar { get => true; set => throw new NotImplementedException(); }
    bool IWebBrowser2.Resizable { get => true; set => throw new NotImplementedException(); }

    /// <summary>window.Document for scripts (Shell.Application): Folder, SelectedItems(), FocusedItem as shell32's own objects.</summary>
    [ComVisible(true), ClassInterface(ClassInterfaceType.None), ComDefaultInterface(typeof(IFolderViewScript))]
    public sealed class FolderViewScript(ShellWindow w) : IFolderViewScript, IOleServiceProvider, ICustomQueryInterface
    {
        // Windows' "open folder and select item" asks the document for the view (SID_SFolderView), as Explorer's answers
        public int QueryService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject) => w.QueryService(ref guidService, ref riid, out ppvObject);
        public CustomQueryInterfaceResult GetInterface(ref Guid iid, out IntPtr ppv) => NotAgile(ref iid, out ppv);
        public object? Folder => w.FolderPath is { } p ? ((dynamic)Activator.CreateInstance(System.Type.GetTypeFromProgID("Shell.Application")!)!).NameSpace(p) : null;
        public object? SelectedItems()
        {
            // shell32 can't build a FolderItems from a list, but its wildcard filter can: one exact name per pattern
            var names = w.Shown(SVGIO_SELECTION).Select(i => i.Name).Where(n => !n.Contains(';')).ToList();
            if (Folder is not { } f) return null;
            dynamic items = ((dynamic)f).Items();
            items.Filter(0x20 | 0x40 | 0x80, names.Count == 0 ? "|" : string.Join(";", names));   // folders | files | hidden; filters in place
            return items;
        }
        public object? FocusedItem => w.IndexFrom(0, out int i) == S_OK && Folder is { } f ? ((dynamic)f).ParseName(w.Shown(SVGIO_ALLVIEW)[i].Name) : null;
        public object Application => w;
        public object Parent => w;
    }

    /// <summary>Lists items as child PIDLs, made one at a time as they're asked for.</summary>
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class PidlEnum(FileItem[] items) : IEnumIDList, ICustomQueryInterface
    {
        public CustomQueryInterfaceResult GetInterface(ref Guid iid, out IntPtr ppv) => NotAgile(ref iid, out ppv);
        private int _i;
        public int Next(uint celt, IntPtr rgelt, IntPtr pceltFetched)
        {
            uint n = 0;
            while (n < celt && _i < items.Length)
            {
                var abs = ItemPidl(items[_i++]);
                if (abs == IntPtr.Zero) continue;
                Marshal.WriteIntPtr(rgelt, (int)n * IntPtr.Size, ILClone(ILFindLastID(abs)));
                Marshal.FreeCoTaskMem(abs);
                n++;
            }
            if (pceltFetched != IntPtr.Zero) Marshal.WriteInt32(pceltFetched, (int)n);
            return n == celt ? S_OK : S_FALSE;
        }
        public int Skip(uint celt) { _i = (int)Math.Min(items.Length, _i + (long)celt); return S_OK; }
        public int Reset() { _i = 0; return S_OK; }
        public int Clone(out IEnumIDList ppenum) { ppenum = new PidlEnum(items) { _i = _i }; return S_OK; }
    }

    // ---------------------------------------------------------------- native

    private static string? _tabClassName;
    private static string TabClass()
    {
        if (_tabClassName != null) return _tabClassName;
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = NativeLibrary.GetExport(NativeLibrary.Load("user32.dll"), "DefWindowProcW"),
            hInstance = GetModuleHandleW(null),
            lpszClassName = "ShellTabWindowClass",
        };
        RegisterClassExW(ref wc);
        return _tabClassName = "ShellTabWindowClass";
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName, lpszClassName; public IntPtr hIconSm;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(int exStyle, string cls, string? name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessageW(string name);
    [DllImport("shell32.dll")] private static extern IntPtr ILFindLastID(IntPtr pidl);
    [DllImport("shell32.dll")] private static extern IntPtr ILClone(IntPtr pidl);
    [DllImport("shell32.dll")] private static extern IntPtr ILCombine(IntPtr pidl1, IntPtr pidl2);
    [DllImport("shell32.dll")] private static extern int ILGetSize(IntPtr pidl);
    [DllImport("kernel32.dll")] private static extern int GetCurrentThreadId();
    [DllImport("shell32.dll")] private static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdn, out IntPtr ppszName);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SHSimpleIDListFromPath(string path);
    [DllImport("shell32.dll")] private static extern int SHCreateItemFromIDList(IntPtr pidl, ref Guid riid, out IntPtr ppv);
    [DllImport("shell32.dll")] private static extern int SHBindToObject(IntPtr psf, IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
    [DllImport("shell32.dll")] private static extern int SHCreateShellItemArrayFromIDLists(uint cidl, IntPtr[] rgpidl, out IntPtr ppsiItemArray);
    [DllImport("shell32.dll")] private static extern int SHCreateDataObject(IntPtr pidlFolder, uint cidl, IntPtr[] apidl, IntPtr pdtInner, ref Guid riid, out IntPtr ppv);
    [DllImport("propsys.dll", CharSet = CharSet.Unicode)] private static extern int PSGetPropertyKeyFromName(string name, IntPtr ppropkey);
}

// ---------------------------------------------------------------- COM interfaces (vtable order matters)

[ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IShellWindows
{
    [PreserveSig] int get_Count(out int count);
    [PreserveSig] int Item(object index, [MarshalAs(UnmanagedType.IDispatch)] out object folder);
    [PreserveSig] int _NewEnum([MarshalAs(UnmanagedType.IUnknown)] out object ppunk);
    [PreserveSig] int Register([MarshalAs(UnmanagedType.IDispatch)] object pid, int hwnd, int swClass, out int plCookie);
    [PreserveSig] int RegisterPending(int lThreadId, ref object pvarloc, ref object pvarlocRoot, int swClass, out int plCookie);
    [PreserveSig] int Revoke(int lCookie);
    [PreserveSig] int OnNavigate(int lCookie, ref object pvarLoc);
}

[ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IOleServiceProvider { [PreserveSig] int QueryService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject); }

[ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellBrowser
{
    [PreserveSig] int GetWindow(out IntPtr phwnd);
    [PreserveSig] int ContextSensitiveHelp(int fEnterMode);
    [PreserveSig] int InsertMenusSB(IntPtr hmenuShared, IntPtr lpMenuWidths);
    [PreserveSig] int SetMenuSB(IntPtr hmenuShared, IntPtr holemenuRes, IntPtr hwndActiveObject);
    [PreserveSig] int RemoveMenusSB(IntPtr hmenuShared);
    [PreserveSig] int SetStatusTextSB(IntPtr pszStatusText);
    [PreserveSig] int EnableModelessSB(int fEnable);
    [PreserveSig] int TranslateAcceleratorSB(IntPtr pmsg, ushort wID);
    [PreserveSig] int BrowseObject(IntPtr pidl, uint wFlags);
    [PreserveSig] int GetViewStateStream(uint grfMode, out IntPtr ppStrm);
    [PreserveSig] int GetControlWindow(uint id, out IntPtr phwnd);
    [PreserveSig] int SendControlMsg(uint id, uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr pret);
    [PreserveSig] int QueryActiveShellView(out IntPtr ppshv);
    [PreserveSig] int OnViewWindowActive(IntPtr pshv);
    [PreserveSig] int SetToolbarItems(IntPtr lpButtons, uint nButtons, uint uFlags);
}

[ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellView
{
    [PreserveSig] int GetWindow(out IntPtr phwnd);
    [PreserveSig] int ContextSensitiveHelp(int fEnterMode);
    [PreserveSig] int TranslateAccelerator(IntPtr pmsg);
    [PreserveSig] int EnableModeless(int fEnable);
    [PreserveSig] int UIActivate(uint uState);
    [PreserveSig] int Refresh();
    [PreserveSig] int CreateViewWindow(IntPtr psvPrevious, IntPtr pfs, IntPtr psb, IntPtr prcView, out IntPtr phWnd);
    [PreserveSig] int DestroyViewWindow();
    [PreserveSig] int GetCurrentInfo(IntPtr pfs);
    [PreserveSig] int AddPropertySheetPages(uint dwReserved, IntPtr pfn, IntPtr lparam);
    [PreserveSig] int SaveViewState();
    [PreserveSig] int SelectItem(IntPtr pidlItem, uint uFlags);
    [PreserveSig] int GetItemObject(uint uItem, ref Guid riid, out IntPtr ppv);
}

[ComImport, Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IFolderView
{
    [PreserveSig] int GetCurrentViewMode(out uint pViewMode);
    [PreserveSig] int SetCurrentViewMode(uint ViewMode);
    [PreserveSig] int GetFolder(ref Guid riid, out IntPtr ppv);
    [PreserveSig] int Item(int iItemIndex, out IntPtr ppidl);
    [PreserveSig] int ItemCount(uint uFlags, out int pcItems);
    [PreserveSig] int Items(uint uFlags, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int GetSelectionMarkedItem(out int piItem);
    [PreserveSig] int GetFocusedItem(out int piItem);
    [PreserveSig] int GetItemPosition(IntPtr pidl, out long ppt);
    [PreserveSig] int GetSpacing(IntPtr ppt);
    [PreserveSig] int GetDefaultSpacing(IntPtr ppt);
    [PreserveSig] int GetAutoArrange();
    [PreserveSig] int SelectItem(int iItem, uint dwFlags);
    [PreserveSig] int SelectAndPositionItems(uint cidl, IntPtr apidl, IntPtr apt, uint dwFlags);
}

[ComImport, Guid("1AF3A467-214F-4298-908E-06B03E0B39F9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IFolderView2
{
    [PreserveSig] int GetCurrentViewMode(out uint pViewMode);
    [PreserveSig] int SetCurrentViewMode(uint ViewMode);
    [PreserveSig] int GetFolder(ref Guid riid, out IntPtr ppv);
    [PreserveSig] int Item(int iItemIndex, out IntPtr ppidl);
    [PreserveSig] int ItemCount(uint uFlags, out int pcItems);
    [PreserveSig] int Items(uint uFlags, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int GetSelectionMarkedItem(out int piItem);
    [PreserveSig] int GetFocusedItem(out int piItem);
    [PreserveSig] int GetItemPosition(IntPtr pidl, out long ppt);
    [PreserveSig] int GetSpacing(IntPtr ppt);
    [PreserveSig] int GetDefaultSpacing(IntPtr ppt);
    [PreserveSig] int GetAutoArrange();
    [PreserveSig] int SelectItem(int iItem, uint dwFlags);
    [PreserveSig] int SelectAndPositionItems(uint cidl, IntPtr apidl, IntPtr apt, uint dwFlags);
    [PreserveSig] int SetGroupBy(IntPtr key, int fAscending);
    [PreserveSig] int GetGroupBy(IntPtr pkey, out int pfAscending);
    [PreserveSig] int SetViewProperty(IntPtr pidl, IntPtr propkey, IntPtr propvar);
    [PreserveSig] int GetViewProperty(IntPtr pidl, IntPtr propkey, IntPtr ppropvar);
    [PreserveSig] int SetTileViewProperties(IntPtr pidl, IntPtr pszPropList);
    [PreserveSig] int SetExtendedTileViewProperties(IntPtr pidl, IntPtr pszPropList);
    [PreserveSig] int SetText(int iType, IntPtr pwszText);
    [PreserveSig] int SetCurrentFolderFlags(uint dwMask, uint dwFlags);
    [PreserveSig] int GetCurrentFolderFlags(out uint pdwFlags);
    [PreserveSig] int GetSortColumnCount(out int pcColumns);
    [PreserveSig] int SetSortColumns(IntPtr rgSortColumns, int cColumns);
    [PreserveSig] int GetSortColumns(IntPtr rgSortColumns, int cColumns);
    [PreserveSig] int GetItem(int iItem, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int GetVisibleItem(int iStart, int fPrevious, out int piItem);
    [PreserveSig] int GetSelectedItem(int iStart, out int piItem);
    [PreserveSig] int GetSelection(int fNoneImpliesFolder, out IntPtr ppsia);
    [PreserveSig] int GetSelectionState(IntPtr pidl, out uint pdwFlags);
    [PreserveSig] int InvokeVerbOnSelection(IntPtr pszVerb);
    [PreserveSig] int SetViewModeAndIconSize(int uViewMode, int iImageSize);
    [PreserveSig] int GetViewModeAndIconSize(out int puViewMode, out int piImageSize);
    [PreserveSig] int SetGroupSubsetCount(uint cVisibleRows);
    [PreserveSig] int GetGroupSubsetCount(out uint pcVisibleRows);
    [PreserveSig] int SetRedraw(int fRedrawOn);
    [PreserveSig] int IsMoveInSameFolder();
    [PreserveSig] int DoRename();
}

[ComImport, Guid("1079ACFC-29BD-11D3-8E0D-00C04F6837D5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPersistIDList
{
    [PreserveSig] int GetClassID(out Guid pClassID);
    [PreserveSig] int SetIDList(IntPtr pidl);
    [PreserveSig] int GetIDList(out IntPtr ppidl);
}

[ComImport, Guid("000214F2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IEnumIDList
{
    [PreserveSig] int Next(uint celt, IntPtr rgelt, IntPtr pceltFetched);
    [PreserveSig] int Skip(uint celt);
    [PreserveSig] int Reset();
    [PreserveSig] int Clone(out IEnumIDList ppenum);
}

[ComVisible(true), Guid("5E0F7D52-3C61-4B8E-9C4D-2B7A61F0C3A9"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
public interface IFolderViewScript
{
    [DispId(1)] object? Folder { get; }
    [DispId(2)] object? SelectedItems();
    [DispId(3)] object? FocusedItem { get; }
    [DispId(4)] object Application { get; }
    [DispId(5)] object Parent { get; }
}

/// <summary>IWebBrowser2 as exdisp.idl lays it out (IWebBrowser → IWebBrowserApp → IWebBrowser2).</summary>
[ComImport, Guid("D30C1661-CDAF-11D0-8A3E-00C04FC9E26E"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
public interface IWebBrowser2
{
    [DispId(100)] void GoBack();
    [DispId(101)] void GoForward();
    [DispId(102)] void GoHome();
    [DispId(103)] void GoSearch();
    [DispId(104)] void Navigate(string URL, ref object Flags, ref object TargetFrameName, ref object PostData, ref object Headers);
    [DispId(-550)] void Refresh();
    [DispId(105)] void Refresh2(ref object Level);
    [DispId(106)] void Stop();
    [DispId(200)] object Application { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
    [DispId(201)] object Parent { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
    [DispId(202)] object Container { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
    [DispId(203)] object Document { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
    [DispId(204)] bool TopLevelContainer { get; }
    [DispId(205)] string Type { get; }
    [DispId(206)] int Left { get; set; }
    [DispId(207)] int Top { get; set; }
    [DispId(208)] int Width { get; set; }
    [DispId(209)] int Height { get; set; }
    [DispId(210)] string LocationName { get; }
    [DispId(211)] string LocationURL { get; }
    [DispId(212)] bool Busy { get; }
    [DispId(300)] void Quit();
    [DispId(301)] void ClientToWindow(ref int pcx, ref int pcy);
    [DispId(302)] void PutProperty(string Property, object vtValue);
    [DispId(303)] object GetProperty(string Property);
    [DispId(0)] string Name { get; }
    [DispId(-515)] nint HWND { get; }
    [DispId(400)] string FullName { get; }
    [DispId(401)] string Path { get; }
    [DispId(402)] bool Visible { get; set; }
    [DispId(403)] bool StatusBar { get; set; }
    [DispId(404)] string StatusText { get; set; }
    [DispId(405)] int ToolBar { get; set; }
    [DispId(406)] bool MenuBar { get; set; }
    [DispId(407)] bool FullScreen { get; set; }
    [DispId(500)] void Navigate2(ref object URL, ref object Flags, ref object TargetFrameName, ref object PostData, ref object Headers);
    [DispId(501)] int QueryStatusWB(int cmdID);
    [DispId(502)] void ExecWB(int cmdID, int cmdexecopt, ref object pvaIn, ref object pvaOut);
    [DispId(503)] void ShowBrowserBar(ref object pvaClsid, ref object pvarShow, ref object pvarSize);
    [DispId(-525)] int ReadyState { get; }
    [DispId(550)] bool Offline { get; set; }
    [DispId(551)] bool Silent { get; set; }
    [DispId(552)] bool RegisterAsBrowser { get; set; }
    [DispId(553)] bool RegisterAsDropTarget { get; set; }
    [DispId(554)] bool TheaterMode { get; set; }
    [DispId(555)] bool AddressBar { get; set; }
    [DispId(556)] bool Resizable { get; set; }
}
