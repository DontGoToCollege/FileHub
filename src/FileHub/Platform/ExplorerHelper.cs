using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace FileHub.Platform;

/// <summary>
/// From Springboard: loads FileHubHook.dll (src\FileHubHook, C++) into the shell's explorer.exe and keeps a pipe open
/// to it. The DLL reports in over the pipe and unloads itself when the pipe closes, so disposing this (exit, or the
/// setting turned off) takes it back out of Explorer. After Explorer restarts (TaskbarCreated) it's loaded into the new one.
/// Groundwork for taskbar features: it does nothing visible yet. Its own pipe and file names, so it never meets
/// Springboard's helper when both apps run.
/// </summary>
public sealed class ExplorerHelper : IDisposable
{
    public static string PipeName => "FileHub-Hook-" + Process.GetCurrentProcess().SessionId;
    public static string DllPath => Path.Combine(Paths.DataDir, $"FileHubHook-{App.Version}.dll");

    private readonly CancellationTokenSource _stop = new();
    private Task? _server;
    private CancellationTokenSource? _connection;   // the DLL currently connected; cancelled to send it away
    private TaskbarWatcher? _watcher;
    private int _lastPid;

    public void Start()
    {
        if (!Extract()) return;
        _server = Task.Run(Serve);
        _watcher = new TaskbarWatcher(() => Task.Run(Inject));
        Task.Run(Inject);
    }

    /// <summary>Saves the embedded DLL as FileHubHook-&lt;version&gt;.dll; a new version gets a new file, so an update never collides with a loaded one.</summary>
    public static bool Extract()
    {
        try
        {
            using var res = typeof(ExplorerHelper).Assembly.GetManifestResourceStream("FileHubHook.dll");
            if (res == null) { Log.Warn("Explorer helper: not in this build"); return false; }
            var bytes = new byte[res.Length];
            res.ReadExactly(bytes);
            Directory.CreateDirectory(Paths.DataDir);
            if (!File.Exists(DllPath) || !File.ReadAllBytes(DllPath).AsSpan().SequenceEqual(bytes)) File.WriteAllBytes(DllPath, bytes);
            foreach (var old in Directory.GetFiles(Paths.DataDir, "FileHubHook-*.dll").Where(f => !string.Equals(f, DllPath, StringComparison.OrdinalIgnoreCase)))
                try { File.Delete(old); } catch { }   // still loaded somewhere: it goes next time
            return true;
        }
        catch (Exception e) { Log.Warn("Explorer helper: couldn't save the DLL: " + e.Message); return false; }
    }

    private async Task Serve()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                // shortcut: default pipe security assumes FileHub runs unelevated like Explorer; set a PipeSecurity if it ever runs elevated
                using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                using var conn = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                _connection = conn;
                await pipe.WaitForConnectionAsync(conn.Token);
                using var reader = new StreamReader(pipe);
                while (await reader.ReadLineAsync(conn.Token) is { } line) Log.Info("Explorer helper: " + line);
                Log.Info("Explorer helper: Explorer closed the pipe");
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { Log.Warn("Explorer helper: pipe error: " + e.Message); await Task.Delay(1000); }
        }
    }

    private void Inject()
    {
        lock (_stop)
        {
            if (_stop.IsCancellationRequested) return;
            int pid = ShellPid();
            if (pid == 0 || pid == _lastPid) return;   // TaskbarCreated also fires without a restart (DPI, theme): same Explorer, already loaded
            try
            {
                // an old copy may still be unloading (FileHub restarted quickly): loading the same file again would only bump its count
                for (int i = 0; i < 20 && IsLoaded(pid); i++) Thread.Sleep(100);
                if (IsLoaded(pid)) { Log.Info($"Explorer helper: already loaded in Explorer {pid}"); _lastPid = pid; return; }
                // the old shell process can outlive its taskbar (it keeps open folder windows), and its DLL would keep the
                // only pipe: close that connection, which unloads it, so the new shell's DLL can connect
                if (_lastPid != 0) try { _connection?.Cancel(); } catch (ObjectDisposedException) { }
                bool ok = Injector.Load(pid, DllPath);
                Log.Info(ok ? $"Explorer helper: loaded into Explorer {pid}" : $"Explorer helper: loading into Explorer {pid} failed ({Marshal.GetLastPInvokeErrorMessage()})");
                if (ok) _lastPid = pid;
            }
            catch (Exception e) { Log.Warn("Explorer helper: " + e.Message); }
        }
    }

    private static int ShellPid()
    {
        IntPtr tray = Native.FindWindowW("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) return 0;
        Native.GetWindowThreadProcessId(tray, out uint pid);
        return (int)pid;
    }

    private static bool IsLoaded(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.Modules.Cast<ProcessModule>().Any(m => string.Equals(m.FileName, DllPath, StringComparison.OrdinalIgnoreCase)); }
        catch { return false; }   // Explorer gone
    }

    public void Dispose()
    {
        if (_server == null || _stop.IsCancellationRequested) return;
        lock (_stop) _stop.Cancel();
        _watcher?.DestroyHandle();
        _server.Wait(2000);   // closes the pipe, which tells the DLL to unload
        int pid = _lastPid;
        var sw = Stopwatch.StartNew();
        while (pid != 0 && IsLoaded(pid) && sw.ElapsedMilliseconds < 3000) Thread.Sleep(50);
        if (pid != 0) Log.Info(IsLoaded(pid) ? $"Explorer helper: still loaded in Explorer {pid} after stopping" : $"Explorer helper: unloaded from Explorer {pid}");
    }

    /// <summary>A hidden top-level window: Explorer broadcasts TaskbarCreated to those when it (re)starts.</summary>
    private sealed class TaskbarWatcher : System.Windows.Forms.NativeWindow
    {
        private static readonly int TaskbarCreated = Injector.RegisterWindowMessage("TaskbarCreated");
        private readonly Action _onCreated;
        public TaskbarWatcher(Action onCreated) { _onCreated = onCreated; CreateHandle(new System.Windows.Forms.CreateParams()); }
        protected override void WndProc(ref System.Windows.Forms.Message m) { if (m.Msg == TaskbarCreated) _onCreated(); base.WndProc(ref m); }
    }
}

/// <summary>Loads a DLL into another process: write its path there, then run LoadLibraryW on a remote thread.</summary>
internal static class Injector
{
    private const int PROCESS_ACCESS = 0x0002 | 0x0008 | 0x0010 | 0x0020 | 0x0400;   // create thread, VM operation/read/write, query information
    private const int MEM_COMMIT_RESERVE = 0x3000, MEM_RELEASE = 0x8000, PAGE_READWRITE = 0x04;

    public static bool Load(int pid, string dll)
    {
        IntPtr proc = OpenProcess(PROCESS_ACCESS, false, pid);
        if (proc == IntPtr.Zero) return false;
        try
        {
            byte[] path = Encoding.Unicode.GetBytes(dll + "\0");
            IntPtr mem = VirtualAllocEx(proc, IntPtr.Zero, path.Length, MEM_COMMIT_RESERVE, PAGE_READWRITE);
            if (mem == IntPtr.Zero) return false;
            bool done = false;
            try
            {
                if (!WriteProcessMemory(proc, mem, path, path.Length, out _)) return false;
                // kernel32 sits at the same address in every process of a session, so our LoadLibraryW is Explorer's too
                IntPtr loadLibrary = GetProcAddress(GetModuleHandle("kernel32.dll"), "LoadLibraryW");
                IntPtr thread = CreateRemoteThread(proc, IntPtr.Zero, 0, loadLibrary, mem, 0, IntPtr.Zero);
                if (thread == IntPtr.Zero) return false;
                done = WaitForSingleObject(thread, 5000) == 0;
                GetExitCodeThread(thread, out uint module);   // low 32 bits of the HMODULE; 0 = LoadLibraryW failed
                CloseHandle(thread);
                return done && module != 0;
            }
            finally { if (done) VirtualFreeEx(proc, mem, 0, MEM_RELEASE); }   // still running after 5 s: leave the few bytes rather than free them under it
        }
        finally { CloseHandle(proc); }
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr VirtualAllocEx(IntPtr proc, IntPtr addr, int size, int type, int protect);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool VirtualFreeEx(IntPtr proc, IntPtr addr, int size, int type);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool WriteProcessMemory(IntPtr proc, IntPtr addr, byte[] data, int size, out IntPtr written);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateRemoteThread(IntPtr proc, IntPtr attrs, int stack, IntPtr start, IntPtr param, int flags, IntPtr id);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeThread(IntPtr thread, out uint code);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int RegisterWindowMessage(string name);
}
