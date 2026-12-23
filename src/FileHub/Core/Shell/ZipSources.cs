using System.IO;

namespace FileHub.Core.Shell;

/// <summary>A file or folder on its way into a zip.</summary>
internal sealed class ZipSource
{
    public required string From, Leaf;
    public required Found Is;                 // as planned, then as it was read
    public ZipSource? Parent;
    public required string Into;              // the folder in the zip its top item goes to ("" = the zip's top)
    public bool Merge;                        // a folder the zip has already
    public bool Skip;
    /// <summary>It takes the place of a file the zip has, so without it the zip has to stay as it is.</summary>
    public bool Replaces;
    /// <summary>Its bytes are in the zip.</summary>
    public bool Done;
    /// <summary>Why it, or something in it, isn't in the zip.</summary>
    public string? Error;
    /// <summary>Of a top item: a link in it was left out.</summary>
    public bool HasLink;
    public bool Skipped => Skip || Parent?.Skipped == true;
    public ZipSource Top => Parent?.Top ?? this;
    /// <summary>Its name in the zip, folders with "/" between them (none at the end).</summary>
    public string Name => (Parent?.Name ?? Into) is { Length: > 0 } up ? up + "/" + Leaf : Leaf;
}

/// <summary>What goes into a zip: everything in the items picked, links left out, and the names that are taken there.</summary>
/// <param name="into">the folder in the zip ("" = its top)</param>
/// <param name="there">what the zip has under a name, null when nothing</param>
internal sealed class ZipSources(FileJob job, string into, Func<string, Found?> there)
{
    private readonly HashSet<string> _taken = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(ZipSource New, Found Old)> _clashes = new();
    /// <summary>Folders before what's in them.</summary>
    public List<ZipSource> All { get; } = new();
    public List<string> Links { get; } = new();
    public IEnumerable<ZipSource> Wanted => All.Where(s => !s.Skipped);
    public List<string> NotDone => All.Where(s => s.Error != null).Select(s => $"{s.From}: {s.Error}").ToList();

    /// <summary>A link or junction. Files that only look like one to Windows (compressed, deduplicated, in the cloud) read as any other.</summary>
    internal static bool IsLink(string path, Found f)
        => (f.Attributes & FileAttributes.ReparsePoint) != 0 && (f.IsDir ? (FileSystemInfo)new DirectoryInfo(FastCopy.Long(path)) : new FileInfo(FastCopy.Long(path))).LinkTarget != null;

    public void Add(string path)
    {
        path = path.TrimEnd('\\');
        var f = FastCopy.Stat(path) ?? throw new FileNotFoundException(path + " isn't there any more.");
        Visit(new ZipSource { From = path, Leaf = Path.GetFileName(path), Is = f, Into = into }, mayExist: true);
    }

    private void Visit(ZipSource s, bool mayExist)
    {
        job.Step();
        if (IsLink(s.From, s.Is)) { Links.Add(s.From); s.Top.HasLink = true; return; }
        All.Add(s);
        if (!_taken.Add(s.Name)) Rename(s);   // two of them have one name
        else if (mayExist && there(s.Name) is { } old)
        {
            if (s.Is.IsDir && old.IsDir) s.Merge = true;
            else _clashes.Add((s, old));
        }
        if (!s.Is.IsDir) return;
        List<(string Name, Found Is)> inside;
        try { inside = FastCopy.List(s.From); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { s.Error = "Couldn't be read: " + ex.Message; return; }
        foreach (var (name, what) in inside) Visit(new ZipSource { From = s.From + "\\" + name, Leaf = name, Is = what, Parent = s, Into = into }, s.Merge);
    }

    private void Rename(ZipSource s)
    {
        string dir = s.Name[..^s.Leaf.Length];
        s.Leaf = FastCopy.FreeName(s.Leaf, s.Is.IsDir, n => _taken.Contains(dir + n) || there(dir + n) != null);
        _taken.Add(s.Name);
    }

    /// <summary>One question for every taken name; false when it's cancelled.</summary>
    public bool Ask(string zip, Func<List<FileClash>, bool>? ask)
    {
        if (_clashes.Count == 0) return true;
        var asked = _clashes.Select(c => new FileClash
        {
            From = c.New.From, To = zip + "\\" + c.New.Name.Replace('/', '\\'), Size = c.New.Is.Size, Written = c.New.Is.Written, IsFolder = c.New.Is.IsDir,
            OldSize = c.Old.Size, OldWritten = c.Old.Written, OldIsFolder = c.Old.IsDir, CanReplace = !c.New.Is.IsDir && !c.Old.IsDir,
        }).ToList();
        if (ask != null && !ask(asked)) return false;
        for (int i = 0; i < asked.Count; i++)
            if (asked[i].Answer == ClashAnswer.KeepBoth) Rename(_clashes[i].New);
            else if (asked[i].Answer != ClashAnswer.Replace || !asked[i].CanReplace) _clashes[i].New.Skip = true;
            else _clashes[i].New.Replaces = true;
        return true;
    }
}
