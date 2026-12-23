using System.IO;
using System.Text;
using System.Text.Json;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>
/// The record of a running copy or move (FileHub-Data\filework\&lt;id&gt;.jsonl): what was planned, on the disk before the first
/// byte, then each file as it's finished. It goes when the job ends, so one found at the next start is a job that was cut off;
/// that start tells the user what finished and what didn't. Nothing resumes or gets deleted by itself.
/// </summary>
public sealed class FileRecord : IDisposable
{
    public static string Dir => Path.Combine(Paths.DataDir, "filework");
    private readonly FileStream _file;
    private readonly string _path;
    private readonly object _lock = new();
    private long _flushed = Environment.TickCount64;
    private bool _closed;

    private FileRecord(string path)
    {
        _path = path;
        _file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 16);
    }

    public static FileRecord Start(string dir, string id, bool move, IEnumerable<(string From, string To, string? Part, bool Replace)> files)
    {
        Directory.CreateDirectory(dir);
        var r = new FileRecord(Path.Combine(dir, id + ".jsonl"));
        try
        {
            r.Write(false, "job", 1, move, DateTime.Now.ToString("O"));
            int i = 0;
            foreach (var (from, to, part, replace) in files) r.Write(false, "file", i++, from, to, part, replace);
            r.Write(true, "go");
            return r;
        }
        catch { r.End(); throw; }
    }

    /// <summary>File i is at its new place (for a move or replace: proven).</summary>
    public void Done(int i) => Write(null, "done", i);
    /// <summary>File i's old one is about to step aside.</summary>
    public void Replacing(int i) => Write(null, "replacing", i);   // (the caller flushes once for the lot)
    public void OldAside(int i, string where) => Write(null, "aside", i, where);
    /// <summary>An original went: its $R path, or null for good.</summary>
    public void Binned(string from, string? bin) => Write(null, "went", from, bin);
    /// <summary>Puts all of it on the disk; false when that failed, and then nothing that relies on it may go on.</summary>
    public bool Flush()
    {
        lock (_lock)
            try { if (_closed) return false; _file.Flush(true); _flushed = Environment.TickCount64; return true; }
            catch (IOException ex) { Log.Warn("File work record: " + ex.Message); return false; }
    }

    /// <summary><paramref name="toDisk"/>: true waits for the disk, null does so once a second, false leaves it in the buffer.
    /// Trouble with the record in mid-job never stops the file work.</summary>
    private void Write(bool? toDisk, params object?[] line)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(line);
        lock (_lock)
        {
            if (_closed) return;
            try
            {
                _file.Write(bytes); _file.WriteByte((byte)'\n');
                if (toDisk == false) return;
                bool now = toDisk == true || Environment.TickCount64 - _flushed > 1000;
                _file.Flush(now);
                if (now) _flushed = Environment.TickCount64;
            }
            catch (IOException ex) when (line[0] is not ("job" or "file" or "go")) { Log.Warn("File work record: " + ex.Message); }
        }
    }

    /// <summary>The job is over: nothing to tell at the next start.</summary>
    public void End()
    {
        Dispose();
        try { File.Delete(_path); } catch (Exception ex) { Log.Warn("File work record: " + ex.Message); }
    }

    public void Dispose()
    {
        lock (_lock) { if (_closed) return; _closed = true; try { _file.Dispose(); } catch (IOException ex) { Log.Warn("File work record: " + ex.Message); } }
    }

    // ------------------------------------------------------------------ the next start

    private sealed class Entry { public string From = "", To = ""; public string? Part, Aside; public bool Replace, Done, Replacing; }

    /// <summary>Every job that was cut off, as text to show, a line each. Each is told once: its record is then renamed to *.told.</summary>
    public static List<string> Leftovers(string dir)
    {
        var lines = new List<string>();
        if (!Directory.Exists(dir)) return lines;
        foreach (var path in Directory.GetFiles(dir, "*.jsonl").OrderBy(File.GetLastWriteTimeUtc))
        {
            try
            {
                string text;
                using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))   // still being written by another FileHub: not a leftover
                using (var r = new StreamReader(f, Encoding.UTF8)) text = r.ReadToEnd();
                if (lines.Count > 0) lines.Add("");
                lines.AddRange(Tell(text));
                File.Move(path, Path.ChangeExtension(path, ".told"), true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"File work record {path}: {ex.Message}"); }
        }
        return lines;
    }

    private static IEnumerable<string> Tell(string text)
    {
        bool move = false, started = false;
        string when = "?";
        var files = new List<Entry>();
        var went = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            JsonElement[]? e;
            try { e = JsonSerializer.Deserialize<JsonElement[]>(line); } catch (JsonException) { continue; }   // the power went in the middle of a line
            if (e is not { Length: > 0 }) continue;
            switch (e[0].GetString())
            {
                case "job": move = e[2].GetBoolean(); when = DateTime.Parse(e[3].GetString()!).ToString("g"); break;
                case "file": files.Add(new() { From = e[2].GetString()!, To = e[3].GetString()!, Part = e[4].GetString(), Replace = e[5].GetBoolean() }); break;
                case "go": started = true; break;
                case "done": files[e[1].GetInt32()].Done = true; break;
                case "replacing": files[e[1].GetInt32()].Replacing = true; break;
                case "aside": files[e[1].GetInt32()].Aside = e[2].GetString(); break;
                case "went": went[e[1].GetString()!] = e[2].GetString(); break;
            }
        }
        string what = move ? "move" : "copy";
        if (!started) { yield return $"A {what} from {when} was cut off before it started. Nothing was touched."; yield break; }
        bool Went(string from) { for (string? p = from; p != null; p = Path.GetDirectoryName(p)) if (went.ContainsKey(p)) return true; return false; }
        int done = files.Count(f => f.Done);
        yield return $"A {what} from {when} was cut off. {done} of {files.Count} files were finished.";
        if (move)
        {
            int gone = files.Count(f => f.Done && Went(f.From)), stay = done - gone;
            if (stay > 0) yield return $"{stay} of the finished ones may still have their original too: FileHub hadn't noted it as gone yet. Look at both before you delete one.";
            if (went.Values.Any(b => b != null)) yield return "Originals that went are in the Recycle Bin.";
        }
        foreach (var f in files.Where(f => !f.Done))
        {
            string at = There(f.From) switch { true => "still at " + f.From, false => "not found at " + f.From, null => "at " + f.From + " (drive asleep, not looked at)" };
            yield return $"Not finished: {Path.GetFileName(f.From)}, {at}";
            if (f.Part != null) { if (There(f.Part) != false) yield return "    Temporary file left: " + f.Part; }
            else if (!move && There(f.To) != false) yield return "    May be only half copied: " + f.To;
            if (f.Aside != null) yield return $"    The old file it was replacing is {(Path.GetFileName(f.Aside).StartsWith("$R", StringComparison.OrdinalIgnoreCase) ? "in the Recycle Bin (it was " + f.To + ")" : "now called " + f.Aside)}.";
            else if (f.Replacing && There(f.To) == false && Directory.GetFiles(Path.GetDirectoryName(f.To)!, "*.fhold").FirstOrDefault(h => h.StartsWith(f.To + ".", StringComparison.OrdinalIgnoreCase)) is { } held)
                yield return "    The old file it was replacing is now called " + held;
            else if (f.Replacing && There(f.To) == false) yield return $"    The old file it was replacing may be in the Recycle Bin (it was {f.To}).";
        }
    }

    /// <summary>Null: its drive is asleep, and telling about an old job is no reason to wake it.</summary>
    private static bool? There(string path) => DriveState.IsAsleep(path) ? null : Path.Exists(FastCopy.Long(path));   // (a folder being zipped too)
}
