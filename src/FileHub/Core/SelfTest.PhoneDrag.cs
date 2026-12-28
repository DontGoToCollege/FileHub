using System.IO;
using System.Windows.Threading;
using FileHub.Platform;

namespace FileHub.Core;

/// <summary>Self-check for dragging a phone's file out: the copy never holds the window's thread, a drop gets all or nothing.</summary>
public static partial class SelfTest
{
    /// <summary>"" when every case holds, else the ones that don't.</summary>
    private static string PhoneDragChecks()
    {
        var bad = new List<string>();
        string file = Path.Combine(Path.GetTempPath(), "FileHub-selftest-drag-" + Environment.ProcessId);
        var window = new Thread(() =>   // stands for the window's thread: it has a dispatcher, as that one does
        {
            try
            {
                File.WriteAllText(file, "abc");
                using var went = new ManualResetEventSlim();
                Dispatcher.CurrentDispatcher.BeginInvoke(went.Set);
                // the "phone" only answers once the window's thread has handled a message: a copy made on that thread never does
                var stream = new ShellDrag.FileStreamOnDemand(new ShellDrag.VirtualFile("a.txt", 3, DateTime.UtcNow, () => went.Wait(Stuck) ? file : null));
                var buf = new byte[8];
                stream.Read(buf, buf.Length, IntPtr.Zero);
                if (System.Text.Encoding.ASCII.GetString(buf, 0, 3) != "abc") bad.Add("the file's bytes");
                var none = new ShellDrag.FileStreamOnDemand(new ShellDrag.VirtualFile("b.txt", 3, DateTime.UtcNow, () => null));
                try { none.Read(buf, buf.Length, IntPtr.Zero); bad.Add("a failed copy was read"); } catch (System.Runtime.InteropServices.COMException) { }
            }
            catch (Exception e) { bad.Add(e.Message); }
            finally { try { File.Delete(file); } catch { } Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        window.SetApartmentState(ApartmentState.STA);
        window.Start();
        window.Join();
        return string.Join("; ", bad);
    }
}
