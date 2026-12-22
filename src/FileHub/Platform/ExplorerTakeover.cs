using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace FileHub.Platform;

/// <summary>
/// With "Open folders in FileHub" on, a real Explorer window that opens on an ordinary folder is swapped for a FileHub
/// window on the same folder with the same file selected. Windows' "open folder and select item" (other programs'
/// "show in folder", explorer.exe /select) only ever uses Explorer's own windows, so this is the one way to catch it.
/// Explorer keeps windows on places that aren't folders on disk (Home, This PC, Control Panel, the Recycle Bin).
/// </summary>
internal static class ExplorerTakeover
{
    /// <summary>--test-takeover: on in test mode too (it would otherwise never run there).</summary>
    public static bool TestTakeover { get; set; }

    private static IntPtr _hook;
    private static readonly Native.WinEventProc _proc = OnShow;
    [ThreadStatic] private static dynamic? _shell;   // one per takeover thread
    private static long _letUntil;

    /// <summary>FileHub's own "Open in Windows Explorer": the next Explorer window (within 5 s) stays Explorer.</summary>
    public static void LetNextOpen() => _letUntil = Environment.TickCount64 + 5000;

    public static void Set(bool on)
    {
        if (on && _hook == IntPtr.Zero)
            _hook = Native.SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, _proc, 0, 0, Native.WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        else if (!on && _hook != IntPtr.Zero) { Native.UnhookWinEvent(_hook); _hook = IntPtr.Zero; }
    }

    private static void OnShow(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || idChild != 0) return;
        var cls = new StringBuilder(32);
        if (GetClassNameW(hwnd, cls, cls.Capacity) == 0 || cls.ToString() != "CabinetWClass") return;
        if (Environment.TickCount64 < _letUntil) { _letUntil = 0; return; }
        Take(hwnd);
    }

    /// <summary>A takeover not done by then means Explorer hangs: its window is shown again and left alone.</summary>
    private const int GiveUpMs = 8000;

    /// <summary>Each takeover runs on a thread of its own: its calls into Explorer can take seconds, or never come back.</summary>
    private static void Take(IntPtr hwnd)
    {
        int state = 0;   // 0 reading Explorer, 1 done with it, 2 given up: whoever leaves 0 first decides
        IntPtr styleBefore = IntPtr.Zero;
        bool seeThrough = false;
        void ShowAgain()
        {
            if (!seeThrough || !IsWindow(hwnd)) return;
            SetLayeredWindowAttributes(hwnd, 0, 255, 2);   // first: unlike the style, it asks nothing of a hung window
            SetWindowLongPtrW(hwnd, -20 /*GWL_EXSTYLE*/, styleBefore);
        }
        void Run()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string? folder = null, select = null;
            int count = 0;
            long stableSince = -1;
            // wait for its folder, then for "show in folder" to select the file (it does that once the view has loaded;
            // a window in front selects its first item before that, so wait for the selection to settle)
            while (sw.ElapsedMilliseconds < 4000)
            {
                Thread.Sleep(40);
                if (!IsWindow(hwnd) || Volatile.Read(ref state) != 0) return;
                var (path, selected, n, ready) = Read(hwnd, all: false);
                if (path == null) continue;   // still navigating
                if (folder == null)
                {
                    if (path.StartsWith("::") || !Directory.Exists(path)) return;   // not a folder on disk: Explorer keeps it
                    folder = path;
                    // see-through rather than hidden: a hidden Explorer window holds back the selection and Windows waits ~10 s on it
                    styleBefore = GetWindowLongPtrW(hwnd, -20 /*GWL_EXSTYLE*/);
                    seeThrough = true;
                    SetWindowLongPtrW(hwnd, -20, styleBefore | 0x80000 /*WS_EX_LAYERED*/);
                    SetLayeredWindowAttributes(hwnd, 0, 0, 2 /*LWA_ALPHA*/);
                    if (Volatile.Read(ref state) != 0) { ShowAgain(); return; }   // given up in between
                }
                if (!ready) { stableSince = -1; continue; }
                if (stableSince < 0 || selected?[0] != select || n != count) { select = selected?[0]; count = n; stableSince = sw.ElapsedMilliseconds; continue; }
                if (sw.ElapsedMilliseconds - stableSince >= (select != null ? 250 : 400)) break;   // settled (nothing selected: a plain folder window)
            }
            if (folder == null) return;
            var also = count > 1 ? Read(hwnd, all: true).Selected?.Skip(1).ToList() : null;   // the whole selection, read once
            if (Interlocked.CompareExchange(ref state, 1, 0) != 0) return;
            Native.PostMessageW(hwnd, 0x0010 /*WM_CLOSE*/, IntPtr.Zero, IntPtr.Zero);
            Log.Info($"Explorer window on {folder} taken over in {sw.ElapsedMilliseconds} ms" + (select != null ? $", selecting {Path.GetFileName(select)}" + (also is { Count: > 0 } ? $" and {also.Count} more" : "") : ""));
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => App.OpenFolderWindow(folder, select, also));
        }
        var thread = new Thread(() =>
        {
            try { Run(); }
            catch (Exception ex) { Log.Warn("Explorer takeover: " + ex.Message); if (Volatile.Read(ref state) == 0) ShowAgain(); }
            finally { Interlocked.CompareExchange(ref state, 1, 0); }
        }) { IsBackground = true, Name = "Explorer takeover" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        _ = Task.Delay(GiveUpMs).ContinueWith(_ =>
        {
            if (Interlocked.CompareExchange(ref state, 2, 0) != 0) return;
            Log.Warn($"Explorer didn't answer in {GiveUpMs / 1000} s: its window is left as it is");
            ShowAgain();
        });
    }

    /// <summary>An Explorer window's folder, its first (or every) selected item, how many are selected and whether it has
    /// finished loading (Shell Windows).</summary>
    private static (string? Folder, List<string>? Selected, int Count, bool Ready) Read(IntPtr hwnd, bool all)
    {
        try
        {
            _shell ??= Activator.CreateInstance(System.Type.GetTypeFromProgID("Shell.Application")!)!;
            foreach (dynamic w in _shell!.Windows())
            {
                if (w is null || (long)w.HWND != (long)hwnd) continue;
                dynamic doc = w.Document;
                string? folder = doc?.Folder?.Self?.Path;
                dynamic? sel = doc?.SelectedItems();
                int n = sel != null ? (int)sel.Count : 0;
                List<string>? items = n == 0 ? null : new();
                for (int i = 0; i < (all ? n : Math.Min(n, 1)); i++) items!.Add((string)sel!.Item(i).Path);
                return (folder, items, n, !(bool)w.Busy && (int)w.ReadyState == 4);
            }
        }
        catch (Exception) { /* mid-navigation: try again on the next tick */ }
        return (null, null, 0, false);
    }

    private const uint EVENT_OBJECT_SHOW = 0x8002, WINEVENT_SKIPOWNPROCESS = 2;
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hwnd, StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
}
