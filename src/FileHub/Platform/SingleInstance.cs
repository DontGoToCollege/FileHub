using System.IO;
using System.IO.Pipes;

namespace FileHub.Platform;

/// <summary>Mutex + named pipe so a second launch forwards its arguments to the running instance.</summary>
public sealed class SingleInstance : IDisposable
{
    // FILEHUB_INSTANCE (background tests): a test copy of its own beside the owner's running FileHub; launches with the same variable reach it
    private static readonly string Suffix = Environment.GetEnvironmentVariable("FILEHUB_INSTANCE") is { Length: > 0 } v ? "." + v : "";
    internal static readonly string MutexName = "Local\\FileHub.SingleInstance.v1" + Suffix;
    private static readonly string PipeName = "FileHub.Pipe.v1" + Suffix;
    private static readonly string QueryPipeName = "FileHub.Query.v1" + Suffix;
    private Mutex? _mutex;
    private CancellationTokenSource? _cts;

    public bool IsFirstInstance { get; private set; }
    public event Action<string[]>? ArgsReceived;
    /// <summary>Answers a second launch's question (e.g. "selected") with text it prints; called on a pool thread.</summary>
    public Func<string, string>? QueryHandler;

    public bool TryAcquire(int waitMs = 0)
    {
        _mutex = new Mutex(true, MutexName, out bool created);
        if (!created && waitMs > 0)
        {
            try { created = _mutex.WaitOne(waitMs); }
            catch (AbandonedMutexException) { created = true; }   // the old instance ended without releasing it: ours now
        }
        IsFirstInstance = created;
        return created;
    }

    public void StartServer()
    {
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(ct);
                    using var reader = new StreamReader(server);
                    var text = await reader.ReadToEndAsync(ct);
                    var args = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => s.TrimEnd('\r')).ToArray();
                    ArgsReceived?.Invoke(args);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log.Error("Pipe server error", ex); await Task.Delay(500, CancellationToken.None); }
            }
        }, ct);
        Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(QueryPipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(ct);
                    using var reader = new StreamReader(server, leaveOpen: true);
                    string question = (await reader.ReadLineAsync(ct)) ?? "";
                    using var w = new StreamWriter(server, new System.Text.UTF8Encoding(false));
                    await w.WriteAsync(QueryHandler?.Invoke(question) ?? "");
                    await w.FlushAsync(ct);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log.Error("Query pipe error", ex); await Task.Delay(500, CancellationToken.None); }
            }
        }, ct);
    }

    /// <summary>Asks the running instance; null when none answers.</summary>
    public static string? Query(string question)
    {
        try
        {
            if (!IsRunning) return null;   // no 2 s wait for a pipe
            using var client = new NamedPipeClientStream(".", QueryPipeName, PipeDirection.InOut);
            client.Connect(2000);
            var w = new StreamWriter(client, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
            w.WriteLine(question);
            return new StreamReader(client, System.Text.Encoding.UTF8).ReadToEnd();
        }
        catch { return null; }
    }

    /// <summary>A copy with this name is running (asked without becoming one).</summary>
    public static bool IsRunning
    {
        get
        {
            if (!Mutex.TryOpenExisting(MutexName, out var m)) return false;
            m.Dispose();
            return true;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);

    public static bool SendToRunningInstance(string[] args)
    {
        try
        {
            AllowSetForegroundWindow(-1);   // this launch may come to the front, so the running copy's window may
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(2000);
            using var w = new StreamWriter(client);
            foreach (var a in args) w.WriteLine(a);
            if (args.Length == 0) w.WriteLine("--show");
            w.Flush();
            return true;
        }
        catch { return false; }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        if (IsFirstInstance) { try { _mutex?.ReleaseMutex(); } catch { } }
        _mutex?.Dispose();
    }
}
