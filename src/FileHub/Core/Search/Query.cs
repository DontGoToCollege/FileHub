using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using FileHub.Core.Indexing;

namespace FileHub.Core.Search;

public enum SortKey { None, Name, Path, Size, Modified, Created, Extension, Type }

public sealed class SearchOptions
{
    public int MaxResults { get; set; } = 5000;
    public bool RegexMode { get; set; }
    public bool MatchCase { get; set; }
    public bool WholeWord { get; set; }
    public bool MatchPath { get; set; }
    /// <summary>Restrict results to this folder subtree (Explorer in-folder search).</summary>
    public string? ScopePath { get; set; }
    /// <summary>Quick filter chip: picture/video/audio/document/code/archive/executable/folder/file.</summary>
    public string? TypeFilter { get; set; }
    public SortKey Sort { get; set; } = SortKey.None;
    public bool SortDescending { get; set; }
    /// <summary>Advanced sort: further levels, each used only where the ones before it tie (Excel's "Then by").</summary>
    public List<(SortKey Key, bool Descending)>? ThenBy { get; set; }
    /// <summary>Callback used to resolve content:/meta: terms against the full-text database.</summary>
    public Func<string, int, List<string>>? ContentSearch { get; set; }
    public int ContentLimit { get; set; } = 20000;
    /// <summary>Callback used to resolve artist:, width:, near: and the other file-detail terms.</summary>
    public Func<DetailTerm, DetailSet>? DetailSearch { get; set; }
    /// <summary>Plain-word searches also list files whose contents match, after the name matches.</summary>
    public bool IncludeContent { get; set; }
}

// ---------------------------------------------------------------------------------------------
// Query AST
// ---------------------------------------------------------------------------------------------

public abstract class QueryNode
{
    public abstract bool Match(FileIndex index, int id, ref Entry e, ReadOnlySpan<char> name, ref string? path);
    public virtual bool NeedsPath => false;
    public virtual bool IsMatchAll => false;
    /// <summary>Length of the text every matching name must contain (0: none).</summary>
    public virtual int Needle => 0;
    /// <summary>A cheap test run before this node on every entry, or null when there is none (see FileIndex.PoolFilter).</summary>
    public virtual EntryFilter? Filter(FileIndex index) => null;
}

public sealed class TrueNode : QueryNode
{
    public static readonly TrueNode Instance = new();
    public override bool Match(FileIndex index, int id, ref Entry e, ReadOnlySpan<char> name, ref string? path) => true;
    public override bool IsMatchAll => true;
}

public sealed class AndNode : QueryNode
{
    public readonly QueryNode[] Children;
    public AndNode(IEnumerable<QueryNode> children) => Children = children.ToArray();
    public override bool Match(FileIndex index, int id, ref Entry e, ReadOnlySpan<char> name, ref string? path)
    {
        foreach (var c in Children) if (!c.Match(index, id, ref e, name, ref path)) return false;
        return true;
    }
    public override bool NeedsPath => Children.Any(c => c.NeedsPath);
    public override bool IsMatchAll => Children.All(c => c.IsMatchAll);
    // every child has to match, so any one child's test will do: the longest text's lets the fewest names through
    public override EntryFilter? Filter(FileIndex index) => Children.OrderByDescending(c => c.Needle).Select(c => c.Filter(index)).FirstOrDefault(f => f != null);
}

public sealed class OrNode : QueryNode
{
    public readonly QueryNode[] Children;
    public OrNode(IEnumerable<QueryNode> children) => Children = children.ToArray();
    public override bool Match(FileIndex index, int id, ref Entry e, ReadOnlySpan<char> name, ref string? path)
    {
        foreach (var c in Children) if (c.Match(index, id, ref e, name, ref path)) return true;
        return false;
    }
    public override bool NeedsPath => Children.Any(c => c.NeedsPath);
    public override EntryFilter? Filter(FileIndex index)
    {
        var any = new EntryFilter[Children.Length];
        for (int i = 0; i < any.Length; i++)
            if (Children[i].Filter(index) is { } f) any[i] = f; else return null;
        return (in Entry e) => { foreach (var f in any) if (f(in e)) return true; return false; };
    }
}

public sealed class NotNode : QueryNode
{
    public readonly QueryNode Child;
    public NotNode(QueryNode child) => Child = child;
    public override bool Match(FileIndex index, int id, ref Entry e, ReadOnlySpan<char> name, ref string? path) => !Child.Match(index, id, ref e, name, ref path);
    public override bool NeedsPath => Child.NeedsPath;
}

/// <summary>Substring match on name (or full path).</summary>
public sealed class ContainsNode : QueryNode
{
    private readonly string _text; private readonly StringComparison _cmp; private readonly bool _onPath;
    public ContainsNode(string text, bool matchCase, bool onPath) { _text = text; _cmp = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase; _onPath = onPath; }
    public override bool NeedsPath => _onPath;
    public override int Needle => _onPath ? 0 : _text.Length;
    public override EntryFilter? Filter(FileIndex index) => _onPath ? null : index.PoolFilter(_text, _cmp == StringComparison.Ordinal);
    public override bool Match(FileIndex index, int id, ref Entry e, ReadOnlySpan<char> name, ref string? path)
    {
        if (_onPath) { path ??= index.PathOf(id); return path.Contains(_text, _cmp); }
        return name.Contains(_text, _cmp);
    }
}

public sealed class StartsWithNode : QueryNode
{
    private readonly string _text; private readonly StringComparison _cmp;
    public StartsWithNode(string text, bool matchCase) { _text = text; _cmp = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase; }
    public override bool Match(FileIndex index, int id, ref Entry e, ReadOnlySpan<char> name, ref string? path) => name.StartsWith(_text, _cmp);
}

public sealed class EndsWithNode : QueryNode
{
    private readonly string _text; private readonly StringComparison _cmp;
    public EndsWithNode(string text, bool matchCase) { _text = text; _cmp = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase; }
    public override bool Match(FileIndex index, int id, ref Entry e, ReadOnlySpan<char> name, ref string? path) => name.EndsWith(_text, _cmp);
}

public sealed class RegexNode : QueryNode
{
    private readonly Regex _regex; private readonly bool _onPath;
    public RegexNode(Regex regex, bool onPath) { _regex = regex; _onPath = onPath; }
    public override bool NeedsPath => _onPath;
    public override bool Match(FileIndex index, int id, ref Entry e, ReadOnlySpan<char> name, ref string? path)
    {
        if (_onPath) { path ??= index.PathOf(id); return _regex.IsMatch(path); }
        return _regex.IsMatch(name);
    }
}

public sealed class ExtNode : QueryNode
{
    private readonly ExtSet _exts;
    public ExtNode(IEnumerable<string> exts) => _exts = new ExtSet(exts.Select(x => x.TrimStart('.')));
    public override bool Match(FileIndex index, int id, ref Entry e, ReadOnlySpan<char> name, ref string? path)
    {
        if (e.IsDirectory) return false;
        int dot = name.LastIndexOf('.');
        return _exts.Contains(dot < 0 ? default : name[(dot + 1)..]);
    }
}

/// <summary>
/// A set of extensions looked up by a view into a name, so matching 2.6M names copies none of them (a HashSet&lt;string&gt;
/// needs a string; its span lookup only came in .NET 9). Grouped by length, compared ignoring case like the old set.
/// </summary>
public sealed class ExtSet
{
    private readonly string[][] _byLength;
    public ExtSet(IEnumerable<string> exts)
    {
        var distinct = exts.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _byLength = new string[(distinct.Length == 0 ? 0 : distinct.Max(x => x.Length)) + 1][];
        for (int len = 0; len < _byLength.Length; len++) _byLength[len] = distinct.Where(x => x.Length == len).ToArray();
    }
    public bool Contains(ReadOnlySpan<char> ext)
    {
        if (ext.Length >= _byLength.Length) return false;
        foreach (var x in _byLength[ext.Length]) if (ext.Equals(x, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}

public sealed class TypeNode : QueryNode
{
    private readonly string _group; private readonly ExtSet? _set;
    public TypeNode(string group) { _group = group; if (FileTypes.Groups.TryGetValue(group, out var set)) _set = new ExtSet(set); }
    public override bool Match(FileIndex index, int id, ref Entry e, ReadOnlySpan<char> name, ref string? path)
    {
        if (_group == "folder") return e.IsDirectory;
        if (_group == "file") return !e.IsDirectory;
        if (e.IsDirectory || _set == null) return false;
        int dot = name.LastIndexOf('.');
        return dot >= 0 && _set.Contains(name[(dot + 1)..]);
    }
}

public sealed class SizeNode : QueryNode
{
    private readonly long _min, _max;
    public SizeNode(long min, long max) { _min = min; _max = max; }
    public override bool Match(FileIndex index, int id, ref Entry e, ReadOnlySpan<char> name, ref string? path) => !e.IsDirectory && e.Size >= _min && e.Size <= _max;
}

public sealed class DateNode : QueryNode
{
    private readonly bool _created; private readonly long _min, _max;
    public DateNode(bool created, long minTicks, long maxTicks) { _created = created; _min = minTicks; _max = maxTicks; }
    public override bool Match(FileIndex index, int id, ref Entry e, ReadOnlySpan<char> name, ref string? path)
    {
        long t = _created ? e.Created : e.Modified;
        return t >= _min && t <= _max;
    }
}

public sealed class AttrNode : QueryNode
{
    private readonly FileAttributes _must;
    public AttrNode(FileAttributes must) => _must = must;
    public override bool Match(FileIndex index, int id, ref Entry e, ReadOnlySpan<char> name, ref string? path) => (e.Attributes & _must) == _must;
}

public sealed class InFolderNode : QueryNode
{
    private readonly int _dirId; private readonly bool _recursive;
    public InFolderNode(int dirId, bool recursive) { _dirId = dirId; _recursive = recursive; }
    public override bool Match(FileIndex index, int id, ref Entry e, ReadOnlySpan<char> name, ref string? path)
        => _dirId >= 0 && id >= 0 && (_recursive ? index.IsDescendantOf(id, _dirId) : e.Parent == _dirId);   // id -1: a phone file, in no drive folder
}

public sealed class PathSetNode : QueryNode
{
    // keyed by parent folder id + name: the folder lookup is a dictionary hit, whereas FindByPath's first visit to each
    // folder scans the whole index (a content search touching ~1,000 folders took 27 s). The names are found by their
    // case-blind hash, so a name read from the pool needs no string.
    private readonly Dictionary<(int parent, int hash), List<string>> _byParent = new();
    public PathSetNode(FileIndex index, IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            int sep = p.LastIndexOf('\\');
            if (sep <= 0 || sep == p.Length - 1) continue;
            int dir = index.FindDirectory(sep == 2 && p[1] == ':' ? p[..3] : p[..sep]);
            if (dir < 0) continue;
            var file = p[(sep + 1)..];
            var key = (dir, string.GetHashCode(file, StringComparison.OrdinalIgnoreCase));
            if (!_byParent.TryGetValue(key, out var names)) _byParent[key] = names = new List<string>(1);
            names.Add(file);
        }
    }
    public override bool Match(FileIndex index, int id, ref Entry e, ReadOnlySpan<char> name, ref string? path)
    {
        if (e.IsDeleted || !_byParent.TryGetValue((e.Parent, string.GetHashCode(name, StringComparison.OrdinalIgnoreCase)), out var names)) return false;
        foreach (var n in names) if (name.Equals(n, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
    public override EntryFilter? Filter(FileIndex index)
    {
        var folders = _byParent.Keys.Select(k => k.parent).ToHashSet();
        return (in Entry e) => folders.Contains(e.Parent);
    }
}

public sealed class EmptyNode : QueryNode
{
    public override bool Match(FileIndex index, int id, ref Entry e, ReadOnlySpan<char> name, ref string? path) => !e.IsDirectory && e.Size == 0;
}

// ---------------------------------------------------------------------------------------------
// Parser
// ---------------------------------------------------------------------------------------------

/// <summary>
/// Everything-style query language.
///   words                 AND (substring, case-insensitive) on the file name
///   a|b                   OR      !term    NOT     ( )   grouping     "quoted phrase"
///   *.jpg  ?              wildcards (match whole name)
///   ext:jpg;png  type:picture|video|audio|document|code|archive|executable|folder|file
///   size:&gt;10mb  size:1mb..5mb  size:empty|tiny|small|medium|large|huge|gigantic
///   dm:today|yesterday|thisweek|lastweek|thismonth|lastmonth|thisyear|2024|2024-05|2024-05-01|&gt;2024-01-01|a..b   (dc: created)
///   path:text  infolder:C:\dir  parent:C:\dir  regex:pattern  startwith:  endwith:  case:term  ww:term
///   attrib:h|s|r|a   empty:   content:text (full-text)  meta:text (extracted properties)  tag:red|any (colour tags)
///   artist: album: genre: title: author: camera:   width: height: duration: bitrate: year: taken:   near:lat,lon[,5km]  has:location
/// </summary>
public static class QueryParser
{
    private static readonly HashSet<string> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        "name","file","folder","ext","type","size","dm","dc","datemodified","datecreated","path","infolder","parent","regex","re",
        "content","meta","tag","startwith","sw","endwith","ew","case","nocase","wholeword","ww","attrib","attr","empty","wildcard","wfn","len",
        "artist","album","genre","title","author","camera","width","height","duration","bitrate","year","taken","near","has"
    };

    public sealed class ParseResult
    {
        public QueryNode Root { get; init; } = TrueNode.Instance;
        public bool HasContentTerm { get; init; }
        public int ContentMatches { get; init; }
        /// <summary>Path → position in the first content:/meta: term's best-match-first list (for ordering unsorted results).</summary>
        public IReadOnlyDictionary<string, int>? ContentRank { get; init; }
        /// <summary>Set when IncludeContent added content matches: the name-only part of the query.</summary>
        public QueryNode? NameRoot { get; init; }
        public string? Error { get; init; }
    }

    /// <summary>The words IncludeContent looks for in file contents, or null when this query doesn't: plain words only (no key:,
    /// operators or wildcards), 3+ characters so a one-letter prefix doesn't scan the whole FTS index.</summary>
    public static string? PlainContentText(string? text, SearchOptions options)
    {
        string plain = (text ?? "").Trim();
        return options.IncludeContent && !options.RegexMode && plain.Length >= 3 && plain.IndexOfAny(new[] { ':', '|', '!', '(', ')', '*', '?' }) < 0 ? plain : null;
    }

    public static ParseResult Parse(string text, SearchOptions options, FileIndex index)
    {
        var p = new Parser(text ?? string.Empty, options, index);
        try
        {
            var root = p.ParseExpression();
            QueryNode? nameRoot = null;
            if (options.ContentSearch != null && !root.IsMatchAll && PlainContentText(text, options) is { } plain)
            {
                var paths = options.ContentSearch(plain, options.ContentLimit);
                if (paths.Count > 0)
                {
                    nameRoot = root;
                    root = new OrNode(new[] { root, new PathSetNode(index, paths) });
                    p.ContentMatches += paths.Count;
                    p.ContentRank = new Dictionary<string, int>(paths.Count, StringComparer.OrdinalIgnoreCase);
                    for (int k = 0; k < paths.Count; k++) p.ContentRank.TryAdd(paths[k], k);
                }
            }
            var extra = new List<QueryNode>();
            if (!root.IsMatchAll) extra.Add(root);
            if (!string.IsNullOrEmpty(options.ScopePath))
            {
                int dir = index.FindDirectory(options.ScopePath);
                extra.Add(new InFolderNode(dir, true));
            }
            if (!string.IsNullOrEmpty(options.TypeFilter))
            {
                var g = FileTypes.Canonical(options.TypeFilter) ?? options.TypeFilter;
                extra.Add(new TypeNode(g));
            }
            QueryNode final = extra.Count == 0 ? TrueNode.Instance : extra.Count == 1 ? extra[0] : new AndNode(extra);
            return new ParseResult { Root = final, HasContentTerm = p.HasContent, ContentMatches = p.ContentMatches, ContentRank = p.ContentRank, NameRoot = nameRoot };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)   // a content: term's query, interrupted
        {
            return new ParseResult { Root = new AndNode(new QueryNode[] { new ContainsNode(text ?? "", options.MatchCase, options.MatchPath) }), Error = ex.Message };
        }
    }

    private sealed class Parser
    {
        private readonly string _s; private int _i;
        private readonly SearchOptions _o; private readonly FileIndex _index;
        public bool HasContent; public int ContentMatches;
        public Dictionary<string, int>? ContentRank;

        public Parser(string s, SearchOptions o, FileIndex index) { _s = s; _o = o; _index = index; }

        private void SkipWs() { while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++; }
        private bool AtEnd { get { SkipWs(); return _i >= _s.Length; } }
        private char Peek => _s[_i];

        public QueryNode ParseExpression()
        {
            var terms = new List<QueryNode>();
            var ors = new List<QueryNode>();
            while (!AtEnd)
            {
                if (Peek == ')') break;
                if (Peek == '|')
                {
                    _i++;
                    if (terms.Count > 0) ors.Add(Wrap(terms));   // an empty side ("notes|" while typing) adds nothing, not match-all
                    terms = new List<QueryNode>();
                    continue;
                }
                terms.Add(ParseUnary());
            }
            if (terms.Count > 0 || ors.Count == 0) ors.Add(Wrap(terms));
            return ors.Count == 1 ? ors[0] : new OrNode(ors);
        }

        private static QueryNode Wrap(List<QueryNode> terms) => terms.Count == 0 ? TrueNode.Instance : terms.Count == 1 ? terms[0] : new AndNode(terms);

        private QueryNode ParseUnary()
        {
            SkipWs();
            if (Peek == '!') { _i++; return new NotNode(ParseUnary()); }
            if (Peek == '(')
            {
                _i++;
                var inner = ParseExpression();
                SkipWs();
                if (_i < _s.Length && Peek == ')') _i++;
                return inner;
            }
            return ParseTerm();
        }

        private string ReadValue()
        {
            SkipWs();
            var sb = new StringBuilder();
            if (_i < _s.Length && Peek == '"')
            {
                _i++;
                while (_i < _s.Length && Peek != '"') sb.Append(_s[_i++]);
                if (_i < _s.Length) _i++;
                return sb.ToString();
            }
            int depth = 0;
            while (_i < _s.Length)
            {
                char c = Peek;
                if (char.IsWhiteSpace(c)) break;
                if (c == '|' && depth == 0) break;
                if (c == '(' ) depth++;
                if (c == ')') { if (depth == 0) break; depth--; }
                if (c == '"') { _i++; while (_i < _s.Length && Peek != '"') sb.Append(_s[_i++]); if (_i < _s.Length) _i++; continue; }
                sb.Append(c); _i++;
            }
            return sb.ToString();
        }

        private QueryNode ParseTerm()
        {
            SkipWs();
            // key:value ?
            int colon = -1;
            for (int j = _i; j < _s.Length && !char.IsWhiteSpace(_s[j]) && _s[j] != '"'; j++)
            {
                if (_s[j] == ':') { colon = j; break; }
                if (!char.IsLetter(_s[j])) break;
            }
            if (colon > _i && Keys.Contains(_s[_i..colon]))
            {
                string key = _s[_i..colon].ToLowerInvariant();
                _i = colon + 1;
                string value = ReadValue();
                return BuildKeyed(key, value);
            }
            string term = ReadValue();
            return BuildPlain(term, _o.RegexMode, _o.MatchCase, _o.WholeWord, _o.MatchPath);
        }

        private QueryNode BuildPlain(string term, bool regex, bool matchCase, bool wholeWord, bool matchPath)
        {
            if (term.Length == 0) return TrueNode.Instance;
            bool onPath = matchPath || term.Contains('\\') || term.Contains('/');
            var ro = matchCase ? RegexOptions.None : RegexOptions.IgnoreCase;
            if (regex) return new RegexNode(new Regex(term, ro | RegexOptions.CultureInvariant | RegexOptions.Compiled), onPath);
            if (wholeWord) return new RegexNode(new Regex(@"\b" + Regex.Escape(term) + @"\b", ro | RegexOptions.CultureInvariant | RegexOptions.Compiled), onPath);
            if (term.IndexOfAny(new[] { '*', '?' }) >= 0)
            {
                string pattern = "^" + Regex.Escape(term).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
                if (onPath) pattern = Regex.Escape(term).Replace(@"\*", ".*").Replace(@"\?", ".");
                return new RegexNode(new Regex(pattern, ro | RegexOptions.CultureInvariant | RegexOptions.Compiled), onPath);
            }
            return new ContainsNode(term.Replace('/', '\\'), matchCase, onPath);
        }

        private QueryNode BuildKeyed(string key, string value)
        {
            switch (key)
            {
                case "name": case "file":
                    return value.Length == 0 ? new TypeNode("file") : new AndNode(new[] { new TypeNode("file"), BuildPlain(value, _o.RegexMode, _o.MatchCase, _o.WholeWord, false) });
                case "folder":
                    return value.Length == 0 ? new TypeNode("folder") : new AndNode(new[] { new TypeNode("folder"), BuildPlain(value, _o.RegexMode, _o.MatchCase, _o.WholeWord, false) });
                case "ext":
                    return new ExtNode(value.Split(new[] { ';', ',', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                case "type":
                {
                    var groups = value.Split(new[] { ';', ',', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(g => FileTypes.Canonical(g) ?? g.ToLowerInvariant()).ToList();
                    if (groups.Count == 1) return new TypeNode(groups[0]);
                    return new OrNode(groups.Select(g => new TypeNode(g)));
                }
                case "size":
                    return SizeRange.TryParse(value, out long smin, out long smax) ? new SizeNode(smin, smax) : throw new FormatException("Bad size: " + value);
                case "dm": case "datemodified":
                    return DateRange.TryParse(value, out long dmin, out long dmax) ? new DateNode(false, dmin, dmax) : throw new FormatException("Bad date: " + value);
                case "dc": case "datecreated":
                    return DateRange.TryParse(value, out long cmin, out long cmax) ? new DateNode(true, cmin, cmax) : throw new FormatException("Bad date: " + value);
                case "path":
                    return BuildPlain(value, _o.RegexMode, _o.MatchCase, _o.WholeWord, true);
                case "infolder":
                    return new InFolderNode(_index.FindDirectory(value.Trim('"')), true);
                case "parent":
                    return new InFolderNode(_index.FindDirectory(value.Trim('"')), false);
                case "regex": case "re":
                    return new RegexNode(new Regex(value, (_o.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant | RegexOptions.Compiled), _o.MatchPath || value.Contains(@"\\"));
                case "startwith": case "sw":
                    return new StartsWithNode(value, _o.MatchCase);
                case "endwith": case "ew":
                    return new EndsWithNode(value, _o.MatchCase);
                case "case":
                    return BuildPlain(value, _o.RegexMode, true, _o.WholeWord, _o.MatchPath);
                case "nocase":
                    return BuildPlain(value, _o.RegexMode, false, _o.WholeWord, _o.MatchPath);
                case "wholeword": case "ww":
                    return BuildPlain(value, false, _o.MatchCase, true, _o.MatchPath);
                case "wildcard": case "wfn":
                    return BuildPlain(value.Contains('*') || value.Contains('?') ? value : "*" + value + "*", false, _o.MatchCase, false, false);
                case "attrib": case "attr":
                {
                    FileAttributes a = 0;
                    foreach (char c in value.ToLowerInvariant())
                        a |= c switch { 'h' => FileAttributes.Hidden, 's' => FileAttributes.System, 'r' => FileAttributes.ReadOnly, 'a' => FileAttributes.Archive, 'd' => FileAttributes.Directory, 'l' => FileAttributes.ReparsePoint, 'c' => FileAttributes.Compressed, 'e' => FileAttributes.Encrypted, _ => 0 };
                    return new AttrNode(a);
                }
                case "empty":
                    return new EmptyNode();
                case "len":
                {
                    if (SizeRange.TryParse(value, out long lmin, out long lmax)) return new LenNode((int)Math.Min(int.MaxValue, lmin), (int)Math.Min(int.MaxValue, lmax));
                    throw new FormatException("Bad len: " + value);
                }
                case "artist": case "album": case "genre": case "title": case "author": case "camera":
                case "width": case "height": case "duration": case "bitrate": case "year": case "taken": case "near": case "has":
                {
                    var detail = DetailTerm.Parse(key, value) ?? throw new FormatException($"Bad {key}: {value}");
                    return new DetailNode(_o.DetailSearch?.Invoke(detail) ?? new DetailSet());
                }
                case "tag":
                    return new PathSetNode(_index, Core.Shell.Tags.PathsWith(value.Trim('"')));
                case "content": case "meta":
                {
                    HasContent = true;
                    if (_o.ContentSearch == null || value.Length == 0) return new PathSetNode(_index, Array.Empty<string>());
                    var paths = _o.ContentSearch(value, _o.ContentLimit);
                    ContentMatches += paths.Count;
                    if (ContentRank == null)
                    {
                        ContentRank = new Dictionary<string, int>(paths.Count, StringComparer.OrdinalIgnoreCase);
                        for (int k = 0; k < paths.Count; k++) ContentRank.TryAdd(paths[k], k);
                    }
                    return new PathSetNode(_index, paths);
                }
            }
            return BuildPlain(key + ":" + value, _o.RegexMode, _o.MatchCase, _o.WholeWord, _o.MatchPath);
        }
    }

    public sealed class LenNode : QueryNode
    {
        private readonly int _min, _max;
        public LenNode(int min, int max) { _min = min; _max = max; }
        public override bool Match(FileIndex index, int id, ref Entry e, ReadOnlySpan<char> name, ref string? path) => name.Length >= _min && name.Length <= _max;
    }
}

public static class SizeRange
{
    public static bool TryParse(string text, out long min, out long max)
    {
        min = 0; max = long.MaxValue;
        text = text.Trim().ToLowerInvariant();
        if (text.Length == 0) return false;
        switch (text)
        {
            case "empty": max = 0; return true;
            case "tiny": max = 10 * 1024; return true;
            case "small": min = 10 * 1024; max = 100 * 1024; return true;
            case "medium": min = 100 * 1024; max = 1024 * 1024; return true;
            case "large": min = 1024 * 1024; max = 16L * 1024 * 1024; return true;
            case "huge": min = 16L * 1024 * 1024; max = 128L * 1024 * 1024; return true;
            case "gigantic": min = 128L * 1024 * 1024; return true;
        }
        int range = text.IndexOf("..", StringComparison.Ordinal);
        if (range >= 0)
        {
            var a = text[..range]; var b = text[(range + 2)..];
            if (a.Length > 0 && !TryBytes(a, out min)) return false;
            if (b.Length > 0 && !TryBytes(b, out max)) return false;
            return true;
        }
        if (text.StartsWith(">=")) { return TryBytes(text[2..], out min); }
        if (text.StartsWith("<=")) { return TryBytes(text[2..], out max); }
        if (text.StartsWith('>')) { if (!TryBytes(text[1..], out min)) return false; min += 1; return true; }
        if (text.StartsWith('<')) { if (!TryBytes(text[1..], out max)) return false; max -= 1; return true; }
        if (text.StartsWith('=')) text = text[1..];
        if (!TryBytes(text, out long v)) return false;
        // exact value with unit tolerance: "1mb" means [1MB, 2MB)
        min = v; max = v;
        var unitPart = text.TrimStart("0123456789. ".ToCharArray());
        if (unitPart.Length > 0 && TryBytes("1" + unitPart, out long unit)) max = v + unit - 1;
        return true;
    }

    public static bool TryBytes(string text, out long bytes)
    {
        bytes = 0;
        text = text.Trim().ToLowerInvariant();
        int i = 0;
        while (i < text.Length && (char.IsDigit(text[i]) || text[i] == '.')) i++;
        if (i == 0) return false;
        if (!double.TryParse(text[..i], NumberStyles.Float, CultureInfo.InvariantCulture, out double num)) return false;
        string unit = text[i..].Trim();
        double mult = unit switch
        {
            "" or "b" or "bytes" => 1,
            "k" or "kb" or "kib" => 1024,
            "m" or "mb" or "mib" => 1024.0 * 1024,
            "g" or "gb" or "gib" => 1024.0 * 1024 * 1024,
            "t" or "tb" or "tib" => 1024.0 * 1024 * 1024 * 1024,
            _ => -1,
        };
        if (mult < 0) return false;
        bytes = (long)(num * mult);
        return true;
    }

    public static string Format(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        double v = bytes / 1024.0;
        if (v < 1024) return v.ToString("0.#") + " KB";
        v /= 1024; if (v < 1024) return v.ToString("0.#") + " MB";
        v /= 1024; if (v < 1024) return v.ToString("0.##") + " GB";
        v /= 1024; return v.ToString("0.##") + " TB";
    }
}

public static class DateRange
{
    /// <summary>Parses to inclusive UTC tick range.</summary>
    public static bool TryParse(string text, out long minTicks, out long maxTicks)
    {
        minTicks = 0; maxTicks = long.MaxValue;
        text = text.Trim().ToLowerInvariant();
        if (text.Length == 0) return false;
        var now = DateTime.Now;
        var today = now.Date;
        DateTime a, b;
        switch (text)
        {
            case "today": a = today; b = today.AddDays(1); return Out(a, b, out minTicks, out maxTicks);
            case "yesterday": a = today.AddDays(-1); b = today; return Out(a, b, out minTicks, out maxTicks);
            case "thisweek": a = today.AddDays(-(int)today.DayOfWeek); b = a.AddDays(7); return Out(a, b, out minTicks, out maxTicks);
            case "lastweek": b = today.AddDays(-(int)today.DayOfWeek); a = b.AddDays(-7); return Out(a, b, out minTicks, out maxTicks);
            case "thismonth": a = new DateTime(today.Year, today.Month, 1); b = a.AddMonths(1); return Out(a, b, out minTicks, out maxTicks);
            case "lastmonth": b = new DateTime(today.Year, today.Month, 1); a = b.AddMonths(-1); return Out(a, b, out minTicks, out maxTicks);
            case "thisyear": a = new DateTime(today.Year, 1, 1); b = a.AddYears(1); return Out(a, b, out minTicks, out maxTicks);
            case "lastyear": b = new DateTime(today.Year, 1, 1); a = b.AddYears(-1); return Out(a, b, out minTicks, out maxTicks);
        }
        var m = Regex.Match(text, @"^last(\d+)(day|days|week|weeks|month|months|year|years|hour|hours|minute|minutes)$");
        if (m.Success)
        {
            int n = int.Parse(m.Groups[1].Value);
            a = m.Groups[2].Value switch
            {
                "day" or "days" => now.AddDays(-n),
                "week" or "weeks" => now.AddDays(-7 * n),
                "month" or "months" => now.AddMonths(-n),
                "year" or "years" => now.AddYears(-n),
                "hour" or "hours" => now.AddHours(-n),
                _ => now.AddMinutes(-n),
            };
            return Out(a, DateTime.MaxValue, out minTicks, out maxTicks);
        }
        int range = text.IndexOf("..", StringComparison.Ordinal);
        if (range >= 0)
        {
            var s1 = text[..range]; var s2 = text[(range + 2)..];
            DateTime lo = DateTime.MinValue, hi = DateTime.MaxValue;
            if (s1.Length > 0 && !TryPoint(s1, out lo, out _)) return false;
            if (s2.Length > 0 && !TryPoint(s2, out _, out hi)) return false;
            return Out(lo, hi, out minTicks, out maxTicks);
        }
        if (text.StartsWith(">=")) { return TryPoint(text[2..], out a, out _) && Out(a, DateTime.MaxValue, out minTicks, out maxTicks); }
        if (text.StartsWith("<=")) { return TryPoint(text[2..], out _, out b) && Out(DateTime.MinValue, b, out minTicks, out maxTicks); }
        if (text.StartsWith('>')) { return TryPoint(text[1..], out _, out a) && Out(a, DateTime.MaxValue, out minTicks, out maxTicks); }
        if (text.StartsWith('<')) { return TryPoint(text[1..], out b, out _) && Out(DateTime.MinValue, b, out minTicks, out maxTicks); }
        if (text.StartsWith('=')) text = text[1..];
        return TryPoint(text, out a, out b) && Out(a, b, out minTicks, out maxTicks);
    }

    /// <summary>Parses "2024", "2024-05", "2024-05-13", "5/13/2024" into a [start, end) window.</summary>
    private static bool TryPoint(string s, out DateTime start, out DateTime end)
    {
        try { return TryPointCore(s, out start, out end); }
        catch (ArgumentOutOfRangeException) { start = default; end = default; return false; }   // month 13, day 32, year 0 or 9999's end
    }

    private static bool TryPointCore(string s, out DateTime start, out DateTime end)
    {
        start = default; end = default;
        if (Regex.IsMatch(s, @"^\d{4}$")) { start = new DateTime(int.Parse(s), 1, 1); end = start.AddYears(1); return true; }
        var m = Regex.Match(s, @"^(\d{4})[-/](\d{1,2})$");
        if (m.Success) { start = new DateTime(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), 1); end = start.AddMonths(1); return true; }
        m = Regex.Match(s, @"^(\d{4})[-/](\d{1,2})[-/](\d{1,2})$");
        if (m.Success) { start = new DateTime(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)); end = start.AddDays(1); return true; }
        if (DateTime.TryParse(s, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out var d)) { start = d.Date; end = start.AddDays(1); return true; }
        return false;
    }

    private static bool Out(DateTime a, DateTime b, out long min, out long max)
    {
        min = a == DateTime.MinValue ? 0 : a.ToUniversalTime().Ticks;
        max = b == DateTime.MaxValue ? long.MaxValue : b.ToUniversalTime().Ticks - 1;
        return true;
    }
}
