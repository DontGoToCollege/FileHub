using System.IO;
using System.Runtime.InteropServices;
using FileHub.Platform;
using IShellItem = FileHub.UI.Taskbar.JumpList.IShellItem;

namespace FileHub.Core.Shell;

/// <summary>
/// The Recycle Bin through Windows' own engine (IFileOperation), for what can't simply be renamed into it. The engine asks a
/// guard before each item, and the guard stops it wherever it would delete for good instead. Windows' own word isn't enough for
/// that: it says "recycling" of an item too big for the bin and then deletes it (seen 2026-12-23), so the guard measures again.
/// </summary>
public static partial class RecycleBin
{
    /// <summary>Done: each item with its $R path, checked to be there. Left: the rest, with why where it can't be recycled (null: it wouldn't go).</summary>
    internal static (List<(string From, string BinPath)> Done, List<(string Path, string? Why)> Left) ByWindows(IReadOnlyList<string> paths)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) return Recycle(paths);
        (List<(string, string)>, List<(string, string?)>) r = default;
        var t = new Thread(() => r = Recycle(paths)) { IsBackground = true, Name = "Recycle Bin" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start(); t.Join();
        return r;
    }

    private static (List<(string, string)>, List<(string, string?)>) Recycle(IReadOnlyList<string> paths)
    {
        const string wont = "Windows wouldn't put it there";
        var done = new List<(string, string)>(); var left = new List<(string, string?)>();
        var guard = new RecycleGuard();
        // one run per item: a no from the guard ends the run, and Windows calls no item recyclable in a run with one that isn't
        foreach (var path in paths)
        {
            string p = FastDelete.Normal(path);
            guard.Refused = false; guard.BinPath = null;
            IFileOperation? op = null;
            try
            {
                var iid = typeof(IShellItem).GUID;
                // a name the shell reads as another ("x." as "x") must not reach it
                if (!FastDelete.Plain(p) || SHCreateItemFromParsingName(p, IntPtr.Zero, ref iid, out var item) < 0 || item == null) guard.Refused = true;
                else
                {
                    op = (IFileOperation)new FileOperationClass();
                    op.SetOperationFlags(Native.FOF_ALLOWUNDO | Native.FOF_NOCONFIRMATION | Native.FOF_SILENT | Native.FOF_NOERRORUI | 0x00080000u /* FOFX_RECYCLEONDELETE */);
                    op.DeleteItem(item, guard);
                    op.PerformOperations();
                }
            }
            catch (Exception e) { Log.Info($"Recycle Bin, Windows' engine: {path}: {e.Message}"); }   // also how a no from the guard ends
            finally { if (op != null) Marshal.FinalReleaseComObject(op); }

            if (guard.BinPath is { } data && ForDataPath(data) != null) done.Add((path, data));
            else
            {
                if (!FastDelete.Exists(path)) Log.Error($"Gone, but not found in the Recycle Bin: {path}");
                left.Add((path, guard.Refused ? wont : null));
            }
        }
        return (done, left);
    }

    /// <summary>Lets an item go only where Windows says it's going to the Recycle Bin and it surely fits, and notes where it went.</summary>
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class RecycleGuard : IFileOperationProgressSink
    {
        private readonly Dictionary<string, (DriveBin Bin, long At)> _bins = new(StringComparer.OrdinalIgnoreCase);
        private long _room;
        public bool Refused;
        public string? BinPath;

        public int PreDeleteItem(uint flags, IShellItem item)
        {
            if ((flags & 0x80 /* TSF_DELETE_RECYCLE_IF_POSSIBLE */) != 0 && Fits(NameOf(item))) return 0;
            Refused = true;
            return unchecked((int)0x80004004);   // E_ABORT
        }

        public int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? made)
        {
            if (result < 0 || made == null) return 0;
            BinPath = NameOf(made);
            if (_bins.TryGetValue(System.IO.Path.GetPathRoot(NameOf(item)) ?? "", out var b)) b.Bin.Held += _room;
            return 0;
        }

        private bool Fits(string path)
        {
            try
            {
                string root = System.IO.Path.GetPathRoot(path) ?? "";
                // read again after a second: other programs use the bin too
                if (!_bins.TryGetValue(root, out var b) || Environment.TickCount64 - b.At > 1000) _bins[root] = b = (ReadBin(root) with { Own = false }, Environment.TickCount64);
                if (!b.Bin.Has) return false;
                (_, _room, bool online) = Measure(path);
                return Judge(b.Bin, _room, online).Why == null;
            }
            catch (Exception e) { Log.Warn($"Not sent to the Recycle Bin: {path}: {e.Message}"); return false; }
        }

        private static string NameOf(IShellItem item)
        {
            if (item.GetDisplayName(0x80058000 /* SIGDN_FILESYSPATH */, out var p) < 0) return "";
            try { return Marshal.PtrToStringUni(p) ?? ""; } finally { Marshal.FreeCoTaskMem(p); }
        }

        public int StartOperations() => 0;
        public int FinishOperations(int result) => 0;
        public int PreRenameItem(uint f, IntPtr a, IntPtr n) => 0;
        public int PostRenameItem(uint f, IntPtr a, IntPtr n, int r, IntPtr m) => 0;
        public int PreMoveItem(uint f, IntPtr a, IntPtr d, IntPtr n) => 0;
        public int PostMoveItem(uint f, IntPtr a, IntPtr d, IntPtr n, int r, IntPtr m) => 0;
        public int PreCopyItem(uint f, IntPtr a, IntPtr d, IntPtr n) => 0;
        public int PostCopyItem(uint f, IntPtr a, IntPtr d, IntPtr n, int r, IntPtr m) => 0;
        public int PreNewItem(uint f, IntPtr d, IntPtr n) => 0;
        public int PostNewItem(uint f, IntPtr d, IntPtr n, IntPtr t, uint a, int r, IntPtr m) => 0;
        public int UpdateProgress(uint total, uint done) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IShellItem? item);

    [ComImport, Guid("3ad05575-8857-4850-9277-11b85bdb8e09")] private class FileOperationClass { }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        uint Advise(IFileOperationProgressSink sink);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string text);
        void SetProgressDialog(IntPtr dialog);
        void SetProperties(IntPtr changes);
        void SetOwnerWindow(IntPtr hwnd);
        void ApplyPropertiesToItem(IntPtr item);
        void ApplyPropertiesToItems(IntPtr items);
        void RenameItem(IntPtr item, IntPtr name, IntPtr sink);
        void RenameItems(IntPtr items, IntPtr name);
        void MoveItem(IntPtr item, IntPtr folder, IntPtr name, IntPtr sink);
        void MoveItems(IntPtr items, IntPtr folder);
        void CopyItem(IntPtr item, IntPtr folder, IntPtr name, IntPtr sink);
        void CopyItems(IntPtr items, IntPtr folder);
        void DeleteItem(IShellItem item, IFileOperationProgressSink sink);
        void DeleteItems(IntPtr items);
        void NewItem(IntPtr folder, uint attributes, IntPtr name, IntPtr template, IntPtr sink);
        void PerformOperations();
        [return: MarshalAs(UnmanagedType.Bool)] bool GetAnyOperationsAborted();
    }

    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int result);
        [PreserveSig] int PreRenameItem(uint flags, IntPtr item, IntPtr name);
        [PreserveSig] int PostRenameItem(uint flags, IntPtr item, IntPtr name, int result, IntPtr made);
        [PreserveSig] int PreMoveItem(uint flags, IntPtr item, IntPtr folder, IntPtr name);
        [PreserveSig] int PostMoveItem(uint flags, IntPtr item, IntPtr folder, IntPtr name, int result, IntPtr made);
        [PreserveSig] int PreCopyItem(uint flags, IntPtr item, IntPtr folder, IntPtr name);
        [PreserveSig] int PostCopyItem(uint flags, IntPtr item, IntPtr folder, IntPtr name, int result, IntPtr made);
        [PreserveSig] int PreDeleteItem(uint flags, IShellItem item);
        [PreserveSig] int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? made);
        [PreserveSig] int PreNewItem(uint flags, IntPtr folder, IntPtr name);
        [PreserveSig] int PostNewItem(uint flags, IntPtr folder, IntPtr name, IntPtr template, uint attributes, int result, IntPtr made);
        [PreserveSig] int UpdateProgress(uint total, uint done);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }
}
