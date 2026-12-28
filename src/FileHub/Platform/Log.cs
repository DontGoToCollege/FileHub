using System.IO;
using System.Text.Json.Nodes;
using FileHub.Core.Settings;

namespace FileHub.Platform;

public static class Log
{
    private static readonly object _lock = new();
    public static string Directory => Path.Combine(Paths.DataDir, "logs");   // follows DataDir if it moves at startup
    private static string File => Path.Combine(Directory, $"filehub-{DateTime.Now:yyyyMMdd}.log");

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", ex == null ? message : message + Environment.NewLine + ex);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _broken = new();

    /// <summary>A rule checked while running: this call never runs on the UI thread. Breaking it writes "RULE BROKEN" and the
    /// call stack once per run (the app tests fail on that line); it never throws.</summary>
    public static void OffUiThread(string what)
    {
        if (System.Windows.Application.Current?.Dispatcher.CheckAccess() == true && _broken.TryAdd(what, true))
            Error($"RULE BROKEN: {what} on the UI thread{Environment.NewLine}{Environment.StackTrace}");
    }

    // a runaway loop logging the same line (0.3.173: 530,000 "Woke E:" lines in a minute) writes it once, then a count
    private static string _last = "";
    private static int _repeats;

    private static void Write(string level, string message)
    {
        try
        {
            lock (_lock)
            {
                string line = $"[{level}] {message}";
                if (line == _last)
                {
                    // still written now and then, so a flood that never stops is visible in the log
                    if (++_repeats % 10_000 == 0) Append($"[WARN] (the line above has repeated {_repeats:N0} times so far)");
                    return;
                }
                if (_repeats > 0) Append($"[INFO] (the line above repeated {_repeats:N0} more times)");
                _last = line; _repeats = 0;
                Append(line);
            }
        }
        catch { }
    }

    // written by a pool thread: with the disk kept busy by indexing, one log line held the window for 7.6 s (2026-12-22)
    private static readonly System.Text.StringBuilder Waiting = new();
    private static readonly object _file = new();

    static Log() => AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush();

    private static void Append(string line)
    {
        bool first = Waiting.Length == 0;
        Waiting.Append($"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        if (first) ThreadPool.UnsafeQueueUserWorkItem(_ => WriteOut(), null);
    }

    private static void WriteOut()
    {
        lock (_file)   // one at a time, so lines stay in order
        {
            string text;
            lock (_lock) { text = Waiting.ToString(); Waiting.Clear(); }
            if (text.Length == 0) return;
            for (int i = 0; i < 20; i++)
                try { System.IO.Directory.CreateDirectory(Directory); System.IO.File.AppendAllText(File, text); return; }
                catch (IOException) { Thread.Sleep(50); }   // a second launch is writing its own line
                catch { return; }
        }
    }

    /// <summary>Before the process ends or crashes: the lines still waiting are written, unless the disk takes over 2 s.</summary>
    public static void Flush() { var t = new Thread(WriteOut) { IsBackground = true }; t.Start(); t.Join(2000); }
}

public static class Paths
{
    // data lives next to the exe ("FileHub-Data"); older versions used %LocalAppData%\FileHub, which is moved over on first start.
    // FILEHUB_DATA overrides both (used to run a debug build against the real data).
    private static readonly string Portable = Path.Combine(AppContext.BaseDirectory, "FileHub-Data");
    private static readonly string Legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileHub");
    private static readonly string? Override = Environment.GetEnvironmentVariable("FILEHUB_DATA") is { Length: > 0 } o ? o : null;
    // a data folder the owner moved elsewhere ("Move data folder" in Settings) is recorded next to the exe
    private static readonly string LocationFile = Path.Combine(AppContext.BaseDirectory, "FileHub-Data.location");
    private static readonly string MoveFile = Path.Combine(AppContext.BaseDirectory, "FileHub-Data.move");   // pending move, done at next start

    /// <summary>The next start moves the data folder (<see cref="PrepareDataDir"/>), which can take minutes.</summary>
    public static bool MovePending => Override == null && ReadLine(MoveFile) != null;

    public static string DataDir { get; private set; } = Override ?? ReadLine(LocationFile) ?? (Directory.Exists(Portable) || !Directory.Exists(Legacy) ? Portable : Legacy);

    private static string? ReadLine(string file)
    {
        try { var s = File.Exists(file) ? File.ReadAllText(file).Trim() : ""; return s.Length > 0 ? s : null; } catch { return null; }
    }
    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string IndexFile => Path.Combine(DataDir, "index.fhdb");
    public static string MetaDbFile => Path.Combine(DataDir, "meta.db");
    public static string ThumbDbFile => Path.Combine(DataDir, "thumbs.db");
    public static string OcrDbFile => Path.Combine(DataDir, "ocr.db");

    static Paths()
    {
        try { Directory.CreateDirectory(DataDir); }
        catch { DataDir = Legacy; try { Directory.CreateDirectory(DataDir); } catch { } }   // exe folder not writable (e.g. Program Files)
    }

    /// <summary>
    /// Primary instance only, before anything opens the data: moves the old AppData folder next to the exe, then
    /// carries out a move scheduled from Settings.
    /// </summary>
    public static void PrepareDataDir()
    {
        if (Override != null) return;
        if (DataDir == Legacy && !File.Exists(LocationFile))
        {
            try { MoveTree(Legacy, Portable); DataDir = Portable; Repoint(Portable, Legacy, Portable); Log.Info($"Data moved from {Legacy} to {Portable}"); }
            catch (Exception ex) { Log.Warn($"Data stays in {Legacy}; moving it next to the exe failed: {ex.Message}"); }
        }

        string? to = ReadLine(MoveFile);
        if (to == null) return;
        try { File.Delete(MoveFile); } catch { }
        string from = DataDir;
        try { MoveTree(from, to); }
        catch (Exception ex) { Log.Error($"Moving the data folder to {to} failed; it stays in {from}", ex); return; }
        DataDir = to;
        Repoint(to, from, to);
        try
        {
            if (string.Equals(to, Portable, StringComparison.OrdinalIgnoreCase)) File.Delete(LocationFile);
            else File.WriteAllText(LocationFile, to);
        }
        catch (Exception ex) { Log.Error("Couldn't record the new data location next to FileHub.exe", ex); }
        Log.Info($"Data moved from {from} to {to}");
    }

    /// <summary>After a move: paths that settings.json and tags.json (in <paramref name="dir"/>) store under the old data folder,
    /// such as Start menu pins into Pins\, now point into the new one. A file that can't be rewritten is left as it is.</summary>
    internal static void Repoint(string dir, string from, string to)
    {
        from = from.TrimEnd('\\'); to = to.TrimEnd('\\');
        string New(string s) => s.StartsWith(from, StringComparison.OrdinalIgnoreCase) && (s.Length == from.Length || s[from.Length] == '\\') ? to + s[from.Length..] : s;
        JsonNode? Walk(JsonNode? node)
        {
            if (node is JsonArray a) return new JsonArray(a.Select(Walk).ToArray());
            if (node is JsonValue v && v.TryGetValue(out string? text)) return JsonValue.Create(New(text));
            if (node is not JsonObject o) return node?.DeepClone();
            var copy = new JsonObject();
            foreach (var (key, value) in o) copy[New(key)] = Walk(value);   // keys are paths too (tags, folder views)
            return copy;
        }
        foreach (var name in new[] { "settings.json", "tags.json" })
        {
            string file = Path.Combine(dir, name);
            try
            {
                if (!File.Exists(file) || JsonNode.Parse(File.ReadAllText(file)) is not { } old) continue;
                var moved = Walk(old)!;
                if (moved.ToJsonString() != old.ToJsonString()) SafeJsonFile.Write(file, moved.ToJsonString(new() { WriteIndented = true }));
            }
            catch (Exception ex) { Log.Error($"Couldn't point {name} at the new data folder", ex); }
        }
    }

    /// <summary>Validates a folder picked in Settings and records it for the move at the next start. Returns an error, or null.</summary>
    public static string? ScheduleMove(string folder)
    {
        try
        {
            string full = Path.GetFullPath(folder.Trim().Trim('"'));
            // the picked folder gets a FileHub-Data folder inside it, unless it already is one
            string to = string.Equals(Path.GetFileName(full.TrimEnd('\\')), "FileHub-Data", StringComparison.OrdinalIgnoreCase) ? full.TrimEnd('\\') : Path.Combine(full, "FileHub-Data");
            string cur = DataDir.TrimEnd('\\');
            if (string.Equals(to, cur, StringComparison.OrdinalIgnoreCase)) return "FileHub's data is already in that folder.";
            if (to.StartsWith(cur + "\\", StringComparison.OrdinalIgnoreCase)) return "Pick a folder outside the current data folder.";
            if (Directory.Exists(to) && Directory.EnumerateFileSystemEntries(to).Any()) return $"{to} already has files in it. Pick another folder.";
            File.WriteAllText(MoveFile, to);
            return null;
        }
        catch (Exception ex) { return "Couldn't prepare the move: " + ex.Message; }
    }

    /// <summary>Moves a folder (renames on the same drive, copies then deletes across drives). 'to' must not exist or be empty.</summary>
    private static void MoveTree(string from, string to)
    {
        if (Directory.Exists(to)) Directory.Delete(to);   // empty (checked when scheduled); throws if not, leaving everything as is
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (string.Equals(Path.GetPathRoot(from), Path.GetPathRoot(to), StringComparison.OrdinalIgnoreCase)) { Directory.Move(from, to); return; }
        try { CopyTree(from, to); }
        catch { try { Directory.Delete(to, true); } catch { } throw; }   // half a copy: drop it, the original is untouched
        try { Directory.Delete(from, true); }
        catch (Exception ex) { Log.Warn($"Data copied to {to}, but the old folder {from} couldn't be fully removed: {ex.Message}"); }
    }

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(from)) CopyTree(d, Path.Combine(to, Path.GetFileName(d)));
    }
}
