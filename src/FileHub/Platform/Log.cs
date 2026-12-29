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
            if (text.Length == 0 || Paths.Lost) return;   // a log line would make the missing folder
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
    internal static readonly string Portable = Path.Combine(AppContext.BaseDirectory, "FileHub-Data");
    internal static readonly string Legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileHub");
    internal static readonly string? Override = Environment.GetEnvironmentVariable("FILEHUB_DATA") is { Length: > 0 } o ? o : null;
    // a data folder the owner moved elsewhere (Hub → Migration) is recorded next to the exe
    private static readonly string LocationFile = Path.Combine(AppContext.BaseDirectory, "FileHub-Data.location");
    private static readonly string MoveFile = Path.Combine(AppContext.BaseDirectory, "FileHub-Data.move");   // asked for, done at next start: folder, DataOp
    private static readonly string RunningFile = Path.Combine(AppContext.BaseDirectory, "FileHub-Data.copying");   // being done; found at a start: cut off

    /// <summary>A start moves or copies the data folder (<see cref="PrepareDataDir"/>), which can take minutes.</summary>
    public static bool MovePending => Override == null && (File.Exists(MoveFile) || File.Exists(RunningFile));

    public static string DataDir { get; private set; } = null!;

    // once the location file is there, the folder it names is the only one that will do
    private static bool Pointed => Override == null && File.Exists(LocationFile);

    /// <summary>The location file names a data folder that has no settings.json (its drive unplugged, the folder gone):
    /// nothing may be made there, and nothing else used instead.</summary>
    internal static bool Lost => Pointed && !File.Exists(SettingsFile);

    /// <summary>Null when the data can be used, else the folder that isn't there. Reads the location file afresh, for a retry.</summary>
    internal static string? MissingData()
    {
        Find();
        return Lost ? DataDir : null;
    }

    private static void Find()
    {
        // an unreadable location file stands for itself: nothing is under a file
        DataDir = Override ?? (File.Exists(LocationFile) ? ReadLine(LocationFile) ?? LocationFile
            : Directory.Exists(Portable) || !Directory.Exists(Legacy) ? Portable : Legacy);
        if (Pointed) return;
        try { Directory.CreateDirectory(DataDir); }
        catch { DataDir = Legacy; try { Directory.CreateDirectory(DataDir); } catch { } }   // exe folder not writable (e.g. Program Files)
    }

    private static string? ReadLine(string file)
    {
        try { var s = File.Exists(file) ? File.ReadAllText(file).Trim() : ""; return s.Length > 0 ? s : null; } catch { return null; }
    }
    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string IndexFile => Path.Combine(DataDir, "index.fhdb");
    public static string MetaDbFile => Path.Combine(DataDir, "meta.db");
    public static string ThumbDbFile => Path.Combine(DataDir, "thumbs.db");
    public static string OcrDbFile => Path.Combine(DataDir, "ocr.db");

    static Paths() => Find();

    /// <summary>
    /// Primary instance only, before anything opens the data: moves the old AppData folder next to the exe, then carries
    /// out what the Migration page asked for (<see cref="DataFolder"/>).
    /// </summary>
    public static void PrepareDataDir()
    {
        if (Override != null) return;
        DataFolder.Recover(RunningFile, DataDir);
        // never from a test copy: that AppData folder may be the owner's
        if (DataDir == Legacy && !File.Exists(LocationFile) && !App.TestMode) Carry(DataOp.Move, Portable);
        if (File.Exists(MoveFile))
        {
            string[] job = [];
            try { job = File.ReadAllLines(MoveFile); File.Delete(MoveFile); }
            catch (Exception ex) { Log.Error("Couldn't read what was asked for the data folder", ex); }
            // a move scheduled by an older version is just the folder
            if (job.Length > 0) Carry(job.Length > 1 && Enum.TryParse(job[1], out DataOp op) ? op : DataOp.Move, job[0]);
        }
        DataFolder.WriteMarker(DataDir, DataDir);

        static void Carry(DataOp op, string folder) => DataFolder.Run(op, folder, DataDir, Portable, Legacy, RunningFile, SwitchTo);
    }

    /// <summary>The one switch: the location file next to the exe (none: the folder beside it), flushed and swapped in.</summary>
    private static void SwitchTo(string to)
    {
        if (string.Equals(to, Portable, StringComparison.OrdinalIgnoreCase)) File.Delete(LocationFile);
        else
        {
            using (var f = File.Create(LocationFile + ".tmp")) { f.Write(System.Text.Encoding.UTF8.GetBytes(to)); f.Flush(true); }
            File.Move(LocationFile + ".tmp", LocationFile, overwrite: true);
        }
        DataDir = to;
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

    /// <summary>Checks what was asked and records it for the next start. Returns an error, or null.</summary>
    public static string? Schedule(DataOp op, string folder)
    {
        if (Override != null) return "The data folder is set by FILEHUB_DATA, so it can't be changed here.";
        var (error, source, target) = DataFolder.Check(op, folder, DataDir, Portable);
        if (error != null) return error;
        try { File.WriteAllLines(MoveFile, [op is DataOp.Use or DataOp.Bring ? source : target, op.ToString()]); return null; }
        catch (Exception ex) { return "Couldn't prepare it: " + ex.Message; }
    }
}
