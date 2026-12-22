using System.Globalization;
using System.Text.RegularExpressions;
using FileHub.Core.Indexing;

namespace FileHub.Core.Search;

/// <summary>Search filters on file details (artist:, width:, taken:, near:…): what they ask for, and matching the answer against the name index.</summary>
public sealed record DetailTerm
{
    /// <summary>A column of the details table ("width"…), or null for a text filter.</summary>
    public string? Column { get; init; }
    public long Min { get; init; }
    public long Max { get; init; }
    /// <summary>A text filter's FTS5 query ("" matches nothing).</summary>
    public string? Match { get; init; }
    /// <summary>near: and has:location (Meters is infinite for the latter).</summary>
    public (double Lat, double Lon, double Meters)? Near { get; init; }

    public static readonly string[] TextKeys = { "artist", "album", "genre", "title", "author", "camera" };

    /// <summary>The term for key:value, or null when the value makes no sense.</summary>
    public static DetailTerm? Parse(string key, string value)
    {
        string v = value.Trim().ToLowerInvariant();
        if (TextKeys.Contains(key)) return new DetailTerm { Match = TextMatch(key, value) };
        switch (key)
        {
            case "width": case "height": return Numbers(key, v, Pixels);
            case "year": return Numbers(key, v, Year);
            case "bitrate": return Numbers(key, v, Bitrate);
            case "duration": return Numbers(key, v, Duration);
            case "taken": return DateRange.TryParse(v, out long a, out long b) ? new DetailTerm { Column = "taken", Min = a, Max = b } : null;
            case "has": return v == "location" ? new DetailTerm { Near = (0, 0, double.PositiveInfinity) } : null;
            case "near": return TryNear(v, out var near) ? new DetailTerm { Near = near } : null;
            default: return null;
        }
    }

    /// <summary>Words are taken as word starts; a value with a space in it (it was quoted) as a phrase of whole words.</summary>
    private static string TextMatch(string column, string value)
    {
        value = value.Trim();
        if (!value.Any(char.IsLetterOrDigit)) return "";
        return column + " : \"" + value.Replace("\"", "\"\"") + "\"" + (value.Any(char.IsWhiteSpace) ? "" : "*");
    }

    /// <summary>a..b, &gt;a, &gt;=a, &lt;a, &lt;=a, =a, a; <paramref name="point"/> gives the values one written value covers.</summary>
    private static DetailTerm? Numbers(string column, string v, Func<string, (long Lo, long Hi)?> point)
    {
        DetailTerm R(long min, long max) => new() { Column = column, Min = min, Max = max };
        int dots = v.IndexOf("..", StringComparison.Ordinal);
        if (dots >= 0)
        {
            string s1 = v[..dots], s2 = v[(dots + 2)..];
            var lo = s1.Length == 0 ? (0L, 0L) : point(s1);
            var hi = s2.Length == 0 ? (long.MaxValue, long.MaxValue) : point(s2);
            return lo is { } l && hi is { } h && s1.Length + s2.Length > 0 ? R(l.Item1, h.Item1) : null;
        }
        string op = v.StartsWith(">=") || v.StartsWith("<=") ? v[..2] : v.Length > 0 && v[0] is '>' or '<' or '=' ? v[..1] : "";
        if (point(v[op.Length..]) is not { } p) return null;
        return op switch
        {
            ">" => R(p.Lo + 1, long.MaxValue), ">=" => R(p.Lo, long.MaxValue),
            "<" => R(0, p.Lo - 1), "<=" => R(0, p.Lo), _ => R(p.Lo, p.Hi),
        };
    }

    private static bool Num(string s, out double d) => double.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out d) && d < 1e12;

    private static (long, long)? Pixels(string s) => Num(s.EndsWith("px") ? s[..^2] : s, out var d) ? ((long)d, (long)d) : null;
    private static (long, long)? Year(string s) => s.Length == 4 && Num(s, out var d) ? ((long)d, (long)d) : null;

    /// <summary>kbps unless it says mbps; the stored value is bits per second.</summary>
    private static (long, long)? Bitrate(string s)
    {
        var m = Regex.Match(s, @"^([\d.]+)(k|kbps|m|mbps)?$");
        if (!m.Success || !Num(m.Groups[1].Value, out var d)) return null;
        long bits = (long)(d * (m.Groups[2].Value.StartsWith('m') ? 1_000_000 : 1000));
        return (bits, bits + 999);
    }

    /// <summary>90 or 90s, 3m, 1h30m, 3:05, 1:02:03; "3m" alone covers that whole minute.</summary>
    private static (long, long)? Duration(string s)
    {
        if (s.Contains(':'))
        {
            var parts = s.Split(':');
            if (parts.Length > 3 || !parts.All(x => x.Length > 0 && x.All(char.IsAsciiDigit))) return null;
            long t = 0;
            foreach (var x in parts) { if (!long.TryParse(x, out var n) || n > 1_000_000) return null; t = t * 60 + n; }
            return (t, t);
        }
        var m = Regex.Match(s, @"^(?:([\d.]+)h)?(?:([\d.]+)(?:min|m))?(?:([\d.]+)s?)?$");
        if (s.Length == 0 || !m.Success) return null;
        double total = 0; long span = 0;
        foreach (var (group, seconds) in new[] { (1, 3600), (2, 60), (3, 1) })
        {
            if (!m.Groups[group].Success) continue;
            if (!Num(m.Groups[group].Value, out var d)) return null;
            total += d * seconds; span = seconds - 1;
        }
        return ((long)total, (long)total + span);
    }

    /// <summary>"lat,lon" or "lat,lon,radius" (m, km or mi; km when no unit; 1 km when none).</summary>
    public static bool TryNear(string v, out (double Lat, double Lon, double Meters) near)
    {
        near = default;
        var parts = v.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length is < 2 or > 3) return false;
        const NumberStyles style = NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign;
        if (!double.TryParse(parts[0], style, CultureInfo.InvariantCulture, out var lat) || !double.TryParse(parts[1], style, CultureInfo.InvariantCulture, out var lon)
            || Math.Abs(lat) > 90 || Math.Abs(lon) > 180) return false;
        double meters = 1000;
        if (parts.Length == 3)
        {
            var m = Regex.Match(parts[2], @"^([\d.]+)\s*(m|km|mi)?$");
            if (!m.Success || !Num(m.Groups[1].Value, out var d)) return false;
            meters = d * (m.Groups[2].Value switch { "m" => 1, "mi" => 1609.344, _ => 1000 });
        }
        near = (lat, lon, meters);
        return true;
    }

    /// <summary>Great-circle distance in metres.</summary>
    public static double Distance(double lat1, double lon1, double lat2, double lon2)
    {
        const double rad = Math.PI / 180;
        double a = Math.Pow(Math.Sin((lat2 - lat1) * rad / 2), 2) + Math.Cos(lat1 * rad) * Math.Cos(lat2 * rad) * Math.Pow(Math.Sin((lon2 - lon1) * rad / 2), 2);
        return 2 * 6_371_000 * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }
}

/// <summary>
/// The files a detail filter found, as 64-bit hashes (FNV-1a, ignoring case) of their names and of their full paths: a
/// broad filter finds hundreds of thousands, and reading that many paths as strings would cost more than the search.
/// </summary>
public sealed class DetailSet
{
    public readonly HashSet<long> Names = new(), Paths = new();

    public const long Seed = unchecked((long)0xCBF29CE484222325);

    public static long Hash(ReadOnlySpan<char> s, long h = Seed)
    {
        foreach (char c in s) h = unchecked((h ^ (c < 128 ? (uint)(c - 'a') <= 'z' - 'a' ? c - 32 : c : char.ToUpperInvariant(c))) * 0x100000001B3);
        return h;
    }

    /// <summary>The hash of a stored path's last part.</summary>
    public static long NameHash(string path) => Hash(path.AsSpan(path.LastIndexOf('\\') + 1));

    /// <summary>The hash state of a folder's path with its closing "\", walked up the index (the same as hashing the string).</summary>
    [System.Runtime.CompilerServices.SkipLocalsInit]
    public static long FolderHash(FileIndex index, int dir)
    {
        if (dir < 0) return Seed;
        ref var e = ref index.Entries[dir];
        long h = FolderHash(index, e.Parent);
        var name = index.Name(in e, stackalloc char[256]);
        h = Hash(name, h);
        return name.EndsWith("\\") ? h : Hash("\\", h);
    }
}

public sealed class DetailNode : QueryNode
{
    private readonly DetailSet _set;
    public DetailNode(DetailSet set) => _set = set;
    public override bool Match(FileIndex index, int id, ref Entry e, ReadOnlySpan<char> name, ref string? path)
        => id >= 0 && !e.IsDirectory && _set.Names.Count > 0 && _set.Names.Contains(DetailSet.Hash(name))
           && _set.Paths.Contains(DetailSet.Hash(name, DetailSet.FolderHash(index, e.Parent)));
}
