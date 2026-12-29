using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FileHub.Platform;

namespace FileHub.Core.Settings;

/// <summary>Keeps what this version doesn't know (written by a newer one) and writes it back.</summary>
public abstract class Extensible
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? UnknownSettings { get; set; }
}

/// <summary>Keeps settings.json: saves changes by itself, and loads what it can from a damaged or newer file.</summary>
public static class SettingsStore
{
    private static SettingsFile? _file;
    private static Timer? _timer;

    public static AppSettings Load()
    {
        var s = (_file = new SettingsFile(Paths.SettingsFile)).Load();
        // a second after a change, and every 30 s for what doesn't announce itself (lists, plain properties);
        // an unchanged file is never rewritten
        _timer ??= new Timer(_ => AutoSave(), null, 30_000, 30_000);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush();   // whatever way out was taken
        return s;
    }

    /// <summary>At start, beside loading WPF: reading settings for the first time compiles about 1,300 small methods (300 ms or
    /// more on the window's thread), whatever is read. Reads and writes defaults in memory only, never a file.</summary>
    public static void Warm() => Task.Run(() => SettingsFile.Parse(SettingsFile.Text(new AppSettings())));

    public static bool Save(AppSettings s) => (_file ??= new SettingsFile(Paths.SettingsFile)).Save(s);

    /// <summary>Writes what's still on its way to settings.json and tags.json, and returns once it's on disk: before the
    /// process ends, or anything else reads them.</summary>
    public static void Flush() { _file?.Flush(); Shell.Tags.Flush(); }

    /// <summary>The last write, while this copy still holds the single-instance lock: nothing is written or tried again after
    /// it, as the next copy may move the data folder.</summary>
    public static void Close() { Flush(); LatestWrite.Closed = true; Flush(); }

    /// <summary>A setting changed: save shortly (each further change puts it off again).</summary>
    public static void Touched() => _timer?.Change(1000, 30_000);

    private static void AutoSave()
    {
        // on the window's thread, where the settings are changed
        if (System.Windows.Application.Current?.Dispatcher is { } ui) ui.BeginInvoke(() => AppSettings.Current.Save());
        else AppSettings.Current.Save();
    }
}

/// <summary>One settings file.</summary>
public sealed class SettingsFile(string path)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly object _gate = new();
    private readonly LatestWrite _write = new(path);
    private string? _last;    // the newest text handed to _write, or what Load found in the file
    private bool _readOnly;   // it couldn't even be opened: never write over it

    public AppSettings Load()
    {
        var s = SafeJsonFile.Read(path, Parse, out bool rewrite, out _readOnly)
                ?? new AppSettings { Version = SettingsMigrations.Latest };   // new settings need no migrating
        int was = s.Version;
        SettingsMigrations.Run(s);
        rewrite |= was != s.Version;
        _last = _write.OnDisk = rewrite ? null : Text(s);
        if (rewrite && File.Exists(path)) Save(s);
        return s;
    }

    internal static string Text(AppSettings s) => JsonSerializer.Serialize(s, Options);

    /// <summary>Takes the settings as they are now and writes them in the background; true when they changed.</summary>
    public bool Save(AppSettings s)
    {
        if (_readOnly) return false;
        lock (_gate)   // the newest settings are handed over last
        {
            try
            {
                var json = Text(s);
                bool changed = json != _last;
                _write.Post(_last = json);   // unchanged too: a deleted file or a failed write is made good
                return changed;
            }
            catch (Exception ex) { Log.Error("Failed to save settings", ex); return false; }
        }
    }

    public void Flush() => _write.Flush();

    /// <summary>A value that can't be read (a wrong type, an enum name from a newer version) costs only that setting.
    /// Null when the text isn't a settings file at all.</summary>
    internal static (AppSettings Value, bool Lossy)? Parse(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root) return null;
            DropNulls(root);   // every setting that may be null is null by default
            for (int dropped = 0; dropped < 500; dropped++)
            {
                try { return root.Deserialize<AppSettings>(Options) is { } s ? (s, dropped > 0) : null; }
                catch (JsonException e)
                {
                    if (!Drop(root, e.Path)) return null;
                    Log.Warn($"Setting {e.Path} can't be read: using its default");
                }
            }
            return null;
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException) { return null; }
    }

    private static void DropNulls(JsonNode? node)
    {
        if (node is JsonObject o)
            foreach (var (key, value) in o.ToList()) { if (value == null) o.Remove(key); else DropNulls(value); }
        else if (node is JsonArray a)
            for (int i = a.Count - 1; i >= 0; i--) { if (a[i] == null) a.RemoveAt(i); else DropNulls(a[i]); }
    }

    /// <summary>Removes the value at a JsonException path such as $.Explorer.FolderViews['C:\x'].View.</summary>
    private static bool Drop(JsonObject root, string? at)
    {
        JsonNode? node = root, parent = null;
        string? key = null;
        int index = 0;
        foreach (Match m in Regex.Matches(at ?? "", @"\.(?<n>[^.\[]+)|\['(?<n>.*?)'\](?=$|[.\[])|\[(?<i>\d+)\]"))
        {
            JsonNode? next;
            if (m.Groups["n"].Success && node is JsonObject o && o.TryGetPropertyValue(m.Groups["n"].Value, out next)) { key = m.Groups["n"].Value; }
            else if (m.Groups["i"].Success && node is JsonArray a && int.TryParse(m.Groups["i"].Value, out int i) && i < a.Count) { next = a[i]; index = i; key = null; }
            else break;
            parent = node; node = next;
        }
        if (parent is JsonObject po && key != null) return po.Remove(key);
        if (parent is JsonArray pa) { pa.RemoveAt(index); return true; }
        return false;
    }
}

/// <summary>Changes to older settings files, oldest first. Add new steps at the end; never reorder or remove one.</summary>
internal static class SettingsMigrations
{
    private static readonly Action<AppSettings>[] Steps =
    {
        // 1 (0.3.22): Start menu content search became the default; it was off, and every PC had to tick it by hand
        s => s.StartMenu.SearchContent = true,
        // 2 (0.3.51): Springboard's Classic menu became the default style (the owner's choice); Tiles and List stay in Settings
        s => s.StartMenu.Style = StartMenuStyle.Classic,
        // 3 (0.3.122): PDFs' text is searched (read by PDFium); lists saved before it don't have them
        s => { if (!s.Index.ContentExtensions.Contains("pdf", StringComparer.OrdinalIgnoreCase)) s.Index.ContentExtensions.Add("pdf"); },
        // 4 (0.3.234): "Make this volume the default" became the last volume used; the one set there carries on
        s => { if (s.Viewer.UnknownSettings?.TryGetValue("DefaultVolume", out var v) == true && v.ValueKind == JsonValueKind.Number) s.Viewer.Volume = v.GetDouble(); },
        // 5 (0.3.236): archives are searched by the names of the files inside them
        s => { foreach (var x in new[] { "zip", "cbz", "7z", "rar" }) if (!s.Index.ContentExtensions.Contains(x, StringComparer.OrdinalIgnoreCase)) s.Index.ContentExtensions.Add(x); },
    };

    public static int Latest => Steps.Length;

    public static void Run(AppSettings s)
    {
        for (int v = Math.Max(0, s.Version); v < Steps.Length; v++) { Steps[v](s); s.Version = v + 1; }
    }
}

/// <summary>Writes one file's newest text on a pool thread: a busy disk held the window while it flushed. Writes never
/// overlap, texts that pile up behind one are skipped but the newest, and <see cref="Flush"/> writes what's left.</summary>
internal sealed class LatestWrite(string path, Action<string, string>? write = null)
{
    private readonly object _gate = new(), _file = new();
    private string? _next;    // not yet taken by a writer (under _gate)
    private bool _queued;     // a pool thread is on its way (under _gate)

    /// <summary>What the file holds, as far as we know: that text again is skipped while the file is there.</summary>
    public string? OnDisk;

    /// <summary>Set by <see cref="SettingsStore.Close"/>: later texts and failed writes are dropped.</summary>
    internal static volatile bool Closed;

    public void Post(string text)
    {
        lock (_gate)
        {
            if (Closed) return;
            _next = text;
            if (_queued) return;
            _queued = true;
        }
        ThreadPool.QueueUserWorkItem(_ => Flush());
    }

    /// <summary>Returns once the newest text posted so far is on disk (or its write failed, which is logged).</summary>
    public void Flush()
    {
        lock (_file)   // waits for a write under way; taken in here, so an older text never lands on a newer one
        {
            string? text;
            lock (_gate) { text = _next; _next = null; _queued = false; }
            if (text == null || text == OnDisk && File.Exists(path)) return;
            try { (write ?? SafeJsonFile.Write)(path, text); OnDisk = text; }
            catch (Exception e)
            {
                Log.Error($"Failed to save {Path.GetFileName(path)}", e);
                lock (_gate) if (!Closed) _next ??= text;   // tried again by the next save or flush
            }
        }
    }
}

/// <summary>A small JSON file that is never half-written, keeps daily copies and falls back to them when damaged.</summary>
internal static class SafeJsonFile
{
    private const int BackupsKept = 10;

    /// <summary>Temp file beside it, flushed to disk, then swapped in; today's backup is made from the first good content.</summary>
    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            f.Write(Encoding.UTF8.GetBytes(text));
            f.Flush(flushToDisk: true);
        }
        for (int i = 0; ; i++)
        {
            try { File.Move(tmp, path, overwrite: true); break; }
            catch (Exception e) when (i < 6 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(10 << i); }   // a scanner has it open
        }
        Backup(path);
    }

    private static string BackupDir(string path) => Path.Combine(Path.GetDirectoryName(path)!, "backups");

    /// <summary>Newest first.</summary>
    private static IEnumerable<string> Backups(string path) => Directory.Exists(BackupDir(path))
        ? Directory.GetFiles(BackupDir(path), Path.GetFileNameWithoutExtension(path) + "-????????.json").OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase)
        : [];

    private static void Backup(string path)
    {
        try
        {
            string to = Path.Combine(BackupDir(path), $"{Path.GetFileNameWithoutExtension(path)}-{DateTime.Now:yyyyMMdd}.json");
            if (File.Exists(to)) return;
            Directory.CreateDirectory(BackupDir(path));
            File.Copy(path, to);
            foreach (var old in Backups(path).Skip(BackupsKept).ToList()) File.Delete(old);
        }
        catch (Exception e) { Log.Warn($"Backup of {Path.GetFileName(path)}: {e.Message}"); }
    }

    /// <summary>The file, or its newest readable backup when it is damaged (the damaged one is kept beside it); null when
    /// there is no file or nothing readable. <paramref name="rewrite"/>: what is returned differs from the file.</summary>
    public static T? Read<T>(string path, Func<string, (T Value, bool Lossy)?> parse, out bool rewrite, out bool locked) where T : class
    {
        rewrite = locked = false;
        if (!File.Exists(path)) return null;
        string? text = null;
        for (int i = 0; i < 6 && text == null; i++)
        {
            try { text = File.ReadAllText(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (i == 5) Log.Error($"{Path.GetFileName(path)} can't be opened", e); else Thread.Sleep(20 << i); }
        }
        if (text != null)
        {
            var read = parse(text);
            if (read is { Lossy: false }) { Backup(path); return read.Value.Value; }
            rewrite = true;
            try { File.Copy(path, $"{path}.bad-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true); }
            catch (Exception e) { Log.Warn($"Keeping a copy of the damaged {Path.GetFileName(path)}: {e.Message}"); }
            if (read is { } lossy) return lossy.Value;
        }
        else locked = true;
        foreach (var backup in Backups(path))
        {
            try
            {
                if (parse(File.ReadAllText(backup)) is not { } good) continue;
                Log.Warn($"{Path.GetFileName(path)} is damaged: using {Path.GetFileName(backup)}");
                return good.Value;
            }
            catch (IOException) { }
        }
        Log.Error($"{Path.GetFileName(path)} is unreadable and has no good backup: using defaults");
        return null;
    }
}
