using System.IO;
using System.Text.Json;
using FileHub.Core.Settings;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>Colour tags on files and folders (`tag:red` in searches), kept in FileHub-Data\tags.json by full path.
/// Tags follow FileHub's own renames and moves, other programs' renames (the watcher) and journal-replayed moves.
/// shortcut: another program's move to a different folder reaches the watcher as Deleted + Created and drops the tag;
/// pair them through the change journal (admin, a journal read per tagged delete) or key tags by NTFS file id if that matters.</summary>
public static class Tags
{
    public static readonly (string Name, string Color)[] Colors =
    {
        ("Red", "#E5484D"), ("Orange", "#F76B15"), ("Yellow", "#E2B400"), ("Green", "#30A46C"),
        ("Blue", "#3E8EED"), ("Purple", "#8E4EC6"), ("Grey", "#8B8D98"),
    };

    private static readonly object Lock = new();
    private static Dictionary<string, string>? _tags;
    private static readonly Dictionary<string, (string Tag, long At)> MovedAway = new(StringComparer.OrdinalIgnoreCase);   // under Lock
    private static string FilePath => Path.Combine(Paths.DataDir, "tags.json");

    public static event Action? Changed;

    /// <summary>Explorer's place for one colour's tagged items: "::tag:Red".</summary>
    public const string PlacePrefix = "::tag:";

    /// <summary>How many items carry each colour, in colour order (colours with none left out).</summary>
    public static List<(string Name, int Count)> Counts()
    {
        var t = All();
        lock (Lock) return Colors.Select(c => (c.Name, t.Values.Count(v => v.Equals(c.Name, StringComparison.OrdinalIgnoreCase)))).Where(x => x.Item2 > 0).ToList();
    }

    private static Dictionary<string, string> All()
    {
        if (_tags != null) return _tags;
        lock (Lock)
        {
            if (_tags != null) return _tags;
            _write = new LatestWrite(FilePath);
            var read = SafeJsonFile.Read(FilePath, Parse, out bool rewrite, out _readOnly);
            _tags = new Dictionary<string, string>(read ?? new(), StringComparer.OrdinalIgnoreCase);
            if (rewrite && read != null) _write.Post(JsonSerializer.Serialize(_tags));
            return _tags;
        }
    }

    internal static (Dictionary<string, string> Value, bool Lossy)? Parse(string json)
    {
        try { return (JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new(), false); }
        catch (JsonException) { return null; }
    }

    /// <summary>The tag's colour name ("Red"…) or null.</summary>
    public static string? Of(string path) { var t = All(); lock (Lock) return t.TryGetValue(path, out var c) ? c : null; }

    public static string? ColorOf(string? tag) => tag == null ? null : Colors.FirstOrDefault(c => c.Name.Equals(tag, StringComparison.OrdinalIgnoreCase)).Color;

    /// <summary>Sets (or with null clears) the tag of each path.</summary>
    public static void Set(IEnumerable<string> paths, string? tag)
    {
        var t = All();
        lock (Lock) foreach (var p in paths) { if (tag == null) t.Remove(p); else t[p] = tag; }
        Save();
    }

    /// <summary>Paths tagged with this colour (for `tag:`); "any" or "*" lists every tagged path.</summary>
    public static List<string> PathsWith(string tag)
    {
        var t = All();
        bool any = tag is "*" or "any";
        lock (Lock) return t.Where(kv => any || kv.Value.Equals(tag, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList();
    }

    /// <summary>Carries tags along after FileHub renamed or moved items (a folder's tagged contents too).</summary>
    public static void Moved(IEnumerable<(string From, string To)> moves)
    {
        var t = All();
        bool any = false;
        lock (Lock)
        {
            if (t.Count == 0) return;
            foreach (var (from, to) in moves)
            {
                string prefix = from.TrimEnd('\\') + "\\";
                foreach (var key in t.Keys.Where(k => k.Equals(from, StringComparison.OrdinalIgnoreCase) || k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    t[to.TrimEnd('\\') + key[from.TrimEnd('\\').Length..]] = t[key];
                    t.Remove(key);
                    any = true;
                }
                // a safe-save (Word: x.docx → ~WRL0001.tmp, then the new copy → x.docx) moves the tag away and straight back
                long now = Environment.TickCount64;
                if (t.TryGetValue(to, out var tag)) { if (MovedAway.Count > 64) MovedAway.Clear(); MovedAway[from] = (tag, now); }
                else if (MovedAway.Remove(to, out var away) && now - away.At < 10_000) { t[to] = away.Tag; any = true; }
            }
        }
        if (any) Save();
    }

    /// <summary>Carries tags along when a drive's letter changes or it is parked ("D:\" or "::key\", both ending in '\').</summary>
    public static void DriveMoved(string from, string to, Func<string, bool>? stays = null)
    {
        var t = All();
        if (stays != null)   // the looks at the disk happen here, not under the lock the window waits on
        {
            string[] keys;
            lock (Lock) keys = [.. t.Keys];
            foreach (var key in keys) stays(key);
        }
        lock (Lock) if (!Carry(t, from, to, stays)) return;
        Save();
    }

    /// <summary>Never drops a tag: a different one already at the new path (another drive's) is kept under "::displaced\".
    /// Apart from <see cref="Moved"/>, whose safe-save memory would copy a tagged drive root's colour when letters swap.</summary>
    internal static bool Carry(Dictionary<string, string> t, string from, string to, Func<string, bool>? stays = null)
    {
        var moving = t.Where(kv => kv.Key.StartsWith(from, StringComparison.OrdinalIgnoreCase) && stays?.Invoke(kv.Key) != true).ToList();
        foreach (var kv in moving) t.Remove(kv.Key);
        foreach (var (key, tag) in moving)
        {
            string at = to + key[from.Length..];
            if (t.TryGetValue(at, out var there) && there != tag)
            {
                string aside = at;
                do aside = "::displaced\\" + aside; while (t.ContainsKey(aside));
                t[aside] = there;
            }
            t[at] = tag;
        }
        return moving.Count > 0;
    }

    private static readonly object SaveLock = new();
    private static bool _readOnly;   // tags.json couldn't be opened: never write over it
    private static LatestWrite? _write;

    internal static void Flush() => _write?.Flush();

    private static void Save()
    {
        lock (SaveLock)   // one writer at a time, and the newest tags last
        {
            string json;
            lock (Lock) json = JsonSerializer.Serialize(_tags);
            if (!_readOnly) _write!.Post(json);
        }
        Changed?.Invoke();
    }
}
