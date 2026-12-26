using System.IO;

namespace FileHub.Core.Indexing;

/// <summary>
/// When a changed file is read again. A file saved now and then: at once. One that keeps changing (another program's log):
/// only after a wait that doubles each time it's still changing, from 5 minutes to about an hour, or as soon as it has been
/// quiet for 5 minutes, so its last state is always read. Temporary folders: only once quiet (or after an hour), as most of their files are gone
/// by then. Not thread-safe: the content indexer's thread only.
/// </summary>
internal sealed class RereadTimes(TimeSpan shortest)
{
    private sealed class Seen { public DateTime? Read, Changed; public TimeSpan Wait; }   // Changed: since the last read, not read yet

    private readonly Dictionary<string, Seen> _files = new(StringComparer.OrdinalIgnoreCase);
    private TimeSpan Longest => shortest * 12;

    /// <summary>A change came in. True: read the file now; false: it's noted, and <see cref="Due"/> gives it when its time comes.</summary>
    public bool Change(string path, DateTime now)
    {
        bool temp = InTemp(path);
        if (!_files.TryGetValue(path, out var f))
        {
            if (!temp) return true;
            _files[path] = f = new Seen { Wait = shortest };
        }
        if (f.Changed == null && (f.Read == null || now - f.Read >= f.Wait))
        {
            f.Wait = temp ? Longest : shortest;   // quiet for the whole wait: back to normal
            if (!temp) return true;
            f.Read = now;   // as if just read
        }
        f.Changed = now;
        return false;
    }

    /// <summary>To be read as soon as it can be (a copy is using its drive now).</summary>
    public void Hold(string path, DateTime now)
    {
        if (!_files.TryGetValue(path, out var f)) _files[path] = f = new Seen { Wait = shortest };
        f.Changed = now;
    }

    /// <summary>Takes up to <paramref name="count"/> noted files whose time has come.</summary>
    public List<string> Due(DateTime now, int count, Func<string, bool> busy)
    {
        var due = _files.Where(kv => kv.Value.Changed is { } c && (kv.Value.Read is not { } r || now >= r + kv.Value.Wait || now >= c + shortest) && !busy(kv.Key)).Take(count).ToList();
        foreach (var (_, f) in due)
        {
            f.Wait = f.Read != null && now - f.Changed < shortest ? f.Wait * 2 < Longest ? f.Wait * 2 : Longest : shortest;
            f.Changed = null;
        }
        return due.Select(kv => kv.Key).ToList();
    }

    /// <summary>These were looked at, in a batch begun at <paramref name="now"/>.</summary>
    public void Done(IEnumerable<string> paths, DateTime now)
    {
        if (_files.Count > 5000)
            foreach (var old in _files.Where(kv => kv.Value.Changed == null && (kv.Value.Read is not { } r || now - r >= kv.Value.Wait)).Select(kv => kv.Key).ToList()) _files.Remove(old);
        foreach (var p in paths)
            if (_files.TryGetValue(p, out var f)) f.Read = now; else _files[p] = new Seen { Read = now, Wait = shortest };
    }

    private static readonly string[] Temp =
        new[] { Path.GetTempPath(), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp") }.Select(p => Path.GetFullPath(p).TrimEnd('\\') + "\\").ToArray();

    internal static bool InTemp(string path) => Temp.Any(t => path.StartsWith(t, StringComparison.OrdinalIgnoreCase));
}
