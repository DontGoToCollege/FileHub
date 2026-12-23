using FileHub.Core.Shell;

namespace FileHub.Core.Indexing;

/// <summary>
/// Holds one background pass between two files while a copy, move, delete or unzip uses the same drive: a copy
/// beside the content pass took 2 to 3 times as long on the SATA SSD and up to 7 on a hard drive, no longer on the NVMe
/// (timed 2026-12-23). Nothing queued is dropped, it's only read later.
/// </summary>
public sealed class StepAside
{
    private readonly object _lock = new();
    private int _waiting;
    private volatile string _note = "";

    /// <summary>For the end of the pass's status text: why it isn't getting on ("" when it isn't held).</summary>
    public string Note => _note;
    public event Action? Changed;

    /// <summary>Waits while a job uses this path's drive (FileJob.BusyOn stops counting a long or paused one). Never throws: on
    /// exit it just returns. Don't call it with a database lock held.</summary>
    public void For(string path, CancellationToken ct)
    {
        if (!FileJob.BusyOn(path)) return;
        lock (_lock) if (_waiting++ == 0) _note = ", waiting for file work to finish";
        Changed?.Invoke();
        try { while (FileJob.BusyOn(path) && !ct.WaitHandle.WaitOne(250)) { } }
        finally { lock (_lock) if (--_waiting == 0) _note = ""; }
        Changed?.Invoke();
    }
}
