using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace FileHub.Platform;

/// <summary>
/// Logs every time the UI thread is stuck for over 300 ms (clicks and double-clicks wait while it is), and what it was doing
/// meanwhile: its own processor time, garbage collection, or waiting (for a processor, or for something else).
/// A stall over 1 s also saves every thread's stack with dotnet-stack, when installed, so the log says what blocked it.
/// </summary>
public static class UiWatchdog
{
    private static readonly string StackTool = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", "tools", "dotnet-stack.exe");
    private static int drags;   // +1 when a drag starts and again when it ends: odd while one runs

    /// <summary>Runs a drag-and-drop loop. Windows' modal drag loop doesn't let the watchdog's probe through, but the UI
    /// isn't frozen, so time spent in it is neither logged nor dumped.</summary>
    public static void Drag(Action loop)
    {
        Interlocked.Increment(ref drags);
        try { loop(); } finally { Interlocked.Increment(ref drags); }
    }

    /// <summary>BeginInvoke for background threads. It holds the lock of the window's message queue for a moment, and on a PC whose
    /// processors are all full a thread can lose its own right then: the window would wait as long.</summary>
    public static void Post(this Dispatcher ui, Action what, DispatcherPriority at = DispatcherPriority.Normal)
    {
        var me = Thread.CurrentThread; var usual = me.Priority;
        me.Priority = ThreadPriority.Highest;
        try { ui.BeginInvoke(at, what); } finally { me.Priority = usual; }
    }

    public static void Start(Dispatcher ui)
    {
        var t = new Thread(() =>
        {
            // attaching dotnet-stack costs FileHub seconds of CPU, so at most every 10 min, and not for the known startup freeze
            DateTime lastDump = DateTime.UtcNow - TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(30);
            uint id = 0;
            // above the usual: on a PC whose processors are all busy (a build, an install) the window still gets its turn
            ui.BeginInvoke(DispatcherPriority.Send, () => { id = Native.GetCurrentThreadId(); Thread.CurrentThread.Priority = ThreadPriority.AboveNormal; }).Wait();
            bool raised = false;
            while (!ui.HasShutdownStarted)
            {
                Thread.Sleep(250);
                if (!raised) try { raised = RaiseRenderer(); } catch { }   // Windows short of memory: at the next look
                int drag0 = Volatile.Read(ref drags);
                bool InDrag() => drag0 % 2 != 0 || Volatile.Read(ref drags) != drag0;   // a drag ran at some point of this measurement
                var (cpu, gc, state) = (CpuMs(id), GC.GetTotalPauseDuration(), "");
                var sw = Stopwatch.StartNew();
                var op = ui.BeginInvoke(DispatcherPriority.Send, () => { });   // Send: measures only the work running now, not the queue
                long queued = sw.ElapsedMilliseconds;   // over a few ms: another thread held the message queue's lock
                Task<string?>? dump = null;
                if (op.Wait(TimeSpan.FromMilliseconds(300)) != DispatcherOperationStatus.Completed) state = StateOf(id);
                if (op.Wait(TimeSpan.FromMilliseconds(700)) != DispatcherOperationStatus.Completed
                    && !InDrag() && File.Exists(StackTool) && DateTime.UtcNow - lastDump > TimeSpan.FromMinutes(10))
                {
                    lastDump = DateTime.UtcNow;
                    dump = Task.Run(() => DumpStacks(op));   // beside the measurement: the logged time is the freeze, not the dump
                }
                op.Wait();
                long ms = sw.ElapsedMilliseconds;
                if (ms > 300 && !InDrag())
                    Log.Warn($"UI thread busy {ms} ms (running {CpuMs(id) - cpu}, GC {(GC.GetTotalPauseDuration() - gc).TotalMilliseconds:F0}{(queued > 30 ? $", message queue held {queued}" : "")}{state})" + (dump?.Result is { } f ? $" (stacks: {f})" : ""));
            }
        }) { IsBackground = true, Name = "UI watchdog", Priority = ThreadPriority.AboveNormal };
        t.Start();
    }

    /// <summary>WPF draws on a thread of its own and the window's thread often waits for it: it gets the same priority, or on a PC
    /// whose processors are all full the window waits until it has one (0.2 to 0.7 s, again and again). False while there's none yet.</summary>
    private static bool RaiseRenderer()
    {
        var wpf = GetModuleHandleW("wpfgfx_cor3.dll");
        if (wpf == IntPtr.Zero) return false;
        bool found = false;
        using var me = Process.GetCurrentProcess();
        foreach (ProcessThread t in me.Threads)
        {
            var h = OpenThread(0x60 /* query, set */, false, (uint)t.Id);
            if (h == IntPtr.Zero) continue;
            if (NtQueryInformationThread(h, 9 /* start address */, out var start, IntPtr.Size, IntPtr.Zero) == 0
                && GetModuleHandleExW(6 /* by address, not counted */, start, out var module) && module == wpf)
                found |= SetThreadPriority(h, 1 /* above normal */);
            CloseHandle(h);
        }
        return found;
    }

    /// <summary>Processor time a thread of ours has used, in ms.</summary>
    private static long CpuMs(uint id)
    {
        var h = OpenThread(0x800 /* query limited */, false, id);
        if (h == IntPtr.Zero) return 0;
        try { return GetThreadTimes(h, out _, out _, out long kernel, out long user) ? (kernel + user) / 10_000 : 0; } finally { CloseHandle(h); }
    }

    /// <summary>", waiting for a processor", ", waiting: UserRequest"… or nothing while it runs.</summary>
    private static string StateOf(uint id)
    {
        try
        {
            using var me = Process.GetCurrentProcess();
            var t = me.Threads.Cast<ProcessThread>().First(t => t.Id == id);
            return (int)t.ThreadState switch { 5 => ", waiting: " + t.WaitReason, 2 => "", _ => ", waiting for a processor" };   // 5 waiting, 2 running, else ready or on its way
        }
        catch { return ""; }
    }

    [DllImport("kernel32.dll")] private static extern IntPtr OpenThread(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll")] private static extern bool SetThreadPriority(IntPtr thread, int priority);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string name);
    [DllImport("kernel32.dll")] private static extern bool GetModuleHandleExW(uint flags, IntPtr address, out IntPtr module);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationThread(IntPtr thread, int what, out IntPtr value, int size, IntPtr got);
    [DllImport("kernel32.dll")] private static extern bool GetThreadTimes(IntPtr thread, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

    private static string? DumpStacks(DispatcherOperation probe)
    {
        try
        {
            string file = Path.Combine(Log.Directory, $"stall-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            var psi = new ProcessStartInfo(StackTool, $"report -p {Environment.ProcessId}")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEndAsync();
            // the tool couldn't even attach: the whole process wasn't running, not just its window thread (2026-12-20: Windows'
            // own services hung on starting at the same moment, so the PC as a whole was stalled)
            if (!p.WaitForExit(15_000)) { try { p.Kill(); } catch { } Log.Warn("Stack dump got no answer in 15 s: all of FileHub was stalled, most likely the whole PC"); return null; }
            // the freeze ended before the tool read the UI thread (its stack is just the message wait): no use as a record
            if (probe.Status == DispatcherOperationStatus.Completed && UiThreadIdle(output.Result)) return null;
            File.WriteAllText(file, output.Result + p.StandardError.ReadToEnd());
            return Path.GetFileName(file);
        }
        catch (Exception ex) { Log.Warn("Stack dump failed: " + ex.Message); return null; }
    }

    /// <summary>True when the report's UI thread (the one under Program.Main) sits in Dispatcher.GetMessage, its first managed frame.</summary>
    private static bool UiThreadIdle(string report)
    {
        foreach (var block in report.Split("Thread ("))
        {
            if (!block.Contains("FileHub.Program.Main")) continue;
            var first = block.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Contains('!'));
            return first != null && first.Contains("Dispatcher.GetMessage");
        }
        return false;
    }
}
