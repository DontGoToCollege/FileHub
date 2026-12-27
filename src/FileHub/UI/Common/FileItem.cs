using System.IO;
using System.Windows.Media;
using FileHub.Core.Indexing;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.Core.Shell;

namespace FileHub.UI.Common;

/// <summary>Row / tile view-model for a file or folder used by every list in the app.</summary>
public sealed class FileItem : ObservableObject
{
    public string Name { get; private set; } = "";
    public string FullPath { get; private set; } = "";
    public string Extension { get; private set; } = "";
    public bool IsDirectory { get; private set; }
    public long Size { get; private set; }
    public DateTime ModifiedUtc { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public FileAttributes Attributes { get; private set; }
    /// <summary>Virtual items (Home, This PC, drives) carry a special path starting with "::" or a drive root.</summary>
    public bool IsVirtual { get; init; }
    /// <summary>A file or folder on a portable (MTP/WPD) device, e.g. an iPhone. Its FullPath is a "::WPD:…" path, not on
    /// disk: it's listed and thumbnailed through WpdService and opened/dragged by copying from the device.</summary>
    public bool IsDevice { get; private init; }
    public string? Subtitle { get; set; }
    /// <summary>A drive root in This PC or Home, and what it has free (null: not known).</summary>
    public bool IsDrive { get; private init; }
    public DriveSpace? Space { get; private set; }
    public bool HasSpace => Space is { Total: > 0 };
    public double UsedPercent => Space?.UsedPercent ?? 0;
    public bool SpaceLow => Space?.IsLow == true;
    public string SpaceText => IsDrive ? Subtitle ?? "" : "";
    /// <summary>An icon-font glyph shown instead of a shell icon (Start menu calculator and web rows).</summary>
    public string? Glyph { get; init; }
    /// <summary>Second line in the Start menu: the subtitle, else the folder.</summary>
    public string Detail => Subtitle ?? Location;
    public int IndexId { get; init; } = -1;

    private string? _typeName;
    private ImageSource? _icon;
    private bool _requested;
    private int _iconPx = 20, _iconDip = 20;   // the physical pixels asked for, and the size shown
    private double _scale = 1;
    private bool _thumb;

    /// <summary>Where a Recycle Bin item came from (its FullPath is the recycled data).</summary>
    public string? OriginalPath { get; init; }
    public string Location => IsDevice ? DeviceLocation ?? "" : IsVirtual ? "" : (Path.GetDirectoryName(OriginalPath ?? FullPath) ?? "");
    /// <summary>A phone search result's folder as a readable path ("Apple iPhone\Internal Storage\202611_a").</summary>
    public string? DeviceLocation { get; init; }
    public string DisplayName => !IsDirectory && !IsVirtual && !AppSettings.Current.Explorer.ShowExtensions && Extension.Length > 0 ? Name[..^(Extension.Length + 1)] : Name;
    public string TypeName => _typeName ?? Subtitle ?? (IsVirtual ? "" : _typeName = ShellImaging.GetTypeName(Name, IsDirectory));   // a subtitle isn't cached: it can arrive late

    /// <summary>A drive root shown with its volume label and free-space subtitle (real path, so it can be opened/dropped on).</summary>
    /// <param name="kind">Shown as its Type ("Local Disk"); null: the subtitle is.</param>
    public static FileItem DriveVirtual(string label, string root, string? kind)
        => new() { Name = label, FullPath = root, IsDirectory = true, Attributes = FileAttributes.Directory, IsDrive = true, _typeName = kind };

    /// <summary>What was read about a drive; may arrive on a background thread, after the row is on screen.</summary>
    public void SetDrive(string label, DriveSpace? space, string subtitle)
    {
        Name = label; Space = space; Subtitle = subtitle;
        foreach (var p in new[] { nameof(Name), nameof(DisplayName), nameof(TypeName), nameof(SpaceText), nameof(HasSpace), nameof(UsedPercent), nameof(SpaceLow) }) OnPropertyChanged(p);
    }
    public string SizeText => IsVirtual || IsDirectory && Size <= 0 ? "" : SizeRange.Format(Size);   // folders: total from the index
    public string ModifiedText => IsVirtual || ModifiedUtc == default ? "" : ModifiedUtc.ToLocalTime().ToString("g");
    public string CreatedText => IsVirtual || CreatedUtc == default ? "" : CreatedUtc.ToLocalTime().ToString("g");
    public string AttributesText => IsVirtual ? "" : AttrString(Attributes);
    public bool IsHidden => (Attributes & FileAttributes.Hidden) != 0;
    public double Opacity => IsHidden ? 0.55 : 1.0;

    private static readonly Dictionary<string, Brush> TagBrushes = new(StringComparer.OrdinalIgnoreCase);
    private bool _tagRead;
    private Brush? _tagBrush;

    /// <summary>The colour tag's dot (null when untagged); read once, again after <see cref="RefreshTag"/>.</summary>
    public Brush? TagBrush
    {
        get
        {
            if (_tagRead || IsVirtual) return _tagBrush;
            _tagRead = true;
            if (Tags.ColorOf(Tags.Of(FullPath)) is { } hex)
                lock (TagBrushes)
                    if (!TagBrushes.TryGetValue(hex, out _tagBrush)) { var b = (Brush)new BrushConverter().ConvertFromString(hex)!; b.Freeze(); TagBrushes[hex] = _tagBrush = b; }
            return _tagBrush;
        }
    }
    public double TagWidth => TagBrush == null ? 0 : 8;

    private CompareMark? _mark;
    /// <summary>What comparing the two panes' folders says about it (null: nothing is compared).</summary>
    public CompareMark? Mark { get => _mark; set => Set(ref _mark, value); }

    public void RefreshTag() { _tagRead = false; _tagBrush = null; OnPropertyChanged(nameof(TagBrush)); OnPropertyChanged(nameof(TagWidth)); }

    public ImageSource? Icon
    {
        get
        {
            if (_sharp != null) return _sharp;
            if (_icon == null && !_requested && !IsVirtual)
            {
                _requested = true;
                int px = _iconPx;
                bool thumb = _thumb;
                _icon = App.Images.Request(FullPath, IsDirectory, px, thumb, ModifiedUtc.Ticks, img =>
                {
                    if (_iconPx != px || _thumb != thumb) return; // stale
                    if (img == null) { _requested = false; return; }   // not loaded (or dropped from the queue): ask again next time it's shown
                    _icon = img;
                    OnPropertyChanged(nameof(Icon));
                });
            }
            return _icon;
        }
    }

    private ImageSource? _badge;
    private bool _badgeRequested;

    /// <summary>The default program's small icon in a thumbnail's corner, as Explorer draws it (medium icons and up).</summary>
    public ImageSource? Badge
    {
        get
        {
            if (!AppSettings.Current.Explorer.ShowTypeBadges) return null;
            if (_badgeRequested || !_thumb || _iconDip < 48 || IsDirectory || IsVirtual || !FileTypes.HasThumbnail(Extension) || !ShellImaging.ShowsTypeOverlay(Extension)) return _badge;
            _badgeRequested = true;
            int px = _iconPx;
            // a non-thumbnail request is the type's icon, cached once per extension
            _badge = App.Images.Request(FullPath, false, Math.Max(32, Sizing.Pixels(BadgePx, _scale)), false, ModifiedUtc.Ticks, img => { if (_iconPx != px) return; _badge = img; OnPropertyChanged(nameof(Badge)); });
            return _badge;
        }
    }
    public double BadgePx => Math.Clamp(_iconDip / 7.0, 16, 32);

    /// <param name="dip">The size shown; the picture is asked for in the window's physical pixels, a thumbnail never
    /// past the stored 256 (<see cref="AskSharp"/> does that for tiles on screen).</param>
    public void SetIconSize(int dip, bool thumbnail, double scale)
    {
        int px = Sizing.Pixels(dip, scale);
        if (thumbnail) px = Math.Min(px, Core.Database.ThumbDb.Size);
        if (_iconPx == px && _iconDip == dip && _scale == scale && _thumb == thumbnail) return;
        _iconPx = px; _iconDip = dip; _scale = scale; _thumb = thumbnail; _icon = null; _requested = false; _badge = null; _badgeRequested = false;
        _noSharp = false; DropSharp();
        OnPropertyChanged(nameof(Icon)); OnPropertyChanged(nameof(Badge)); OnPropertyChanged(nameof(BadgePx));
    }

    private ImageSource? _sharp;
    private bool _sharpWanted, _noSharp;
    public bool HasSharp => _sharp != null;
    /// <summary>Whether there may be a 512 px picture to be had: a folder's preview or a file's thumbnail.</summary>
    public bool CanSharpen => !_noSharp && !IsVirtual && !IsDevice && !InArchive && (IsDirectory || FileTypes.HasThumbnail(Extension));

    /// <summary>The request for it; its picture is taken only while the tile is still wanted.</summary>
    public SharpRequest AskSharp()
    {
        _sharpWanted = true;
        return new SharpRequest(FullPath, IsDirectory, ModifiedUtc.Ticks, img =>
        {
            if (!_sharpWanted) return;
            if (img == null) { _noSharp = !Platform.DriveState.IsAsleep(FullPath); return; }   // asleep: not read, so ask again once awake
            _sharp = img;
            OnPropertyChanged(nameof(Icon));
        });
    }

    /// <summary>Scrolled away: the big picture is left to the memory cache, which counts it and lets it go.</summary>
    public void DropSharp() { _sharpWanted = false; _sharp = null; }

    public void SetIcon(ImageSource? icon) { _icon = icon; _requested = true; OnPropertyChanged(nameof(Icon)); }

    public static FileItem FromInfo(FileSystemInfo info)
    {
        bool dir = (info.Attributes & FileAttributes.Directory) != 0;
        return new FileItem
        {
            Name = info.Name, FullPath = info.FullName, IsDirectory = dir,
            Extension = dir ? "" : FileTypes.ExtensionOf(info.Name),
            Size = dir ? IndexedFolderSize(info.FullName) : (info as FileInfo)?.Length ?? 0,
            ModifiedUtc = SafeUtc(() => info.LastWriteTimeUtc), CreatedUtc = SafeUtc(() => info.CreationTimeUtc),
            Attributes = info.Attributes,
        };
    }

    /// <summary>A Recycle Bin item: its original name, deletion time as the date, the folder it came from as its location.</summary>
    public static FileItem FromBin(BinItem b)
    {
        bool dir = Directory.Exists(b.DataPath);
        string name = Path.GetFileName(b.OriginalPath);
        return new FileItem
        {
            Name = name, FullPath = b.DataPath, IsDirectory = dir, OriginalPath = b.OriginalPath,
            Extension = dir ? "" : FileTypes.ExtensionOf(name), Size = b.Size, ModifiedUtc = b.DeletedUtc,
            Attributes = dir ? FileAttributes.Directory : FileAttributes.Normal,
        };
    }

    /// <summary>Something inside a .zip (its path runs through the zip file; nothing on disk until it's extracted).</summary>
    public bool InArchive { get; private init; }

    public static FileItem FromZip(ZipFolder.Item z) => new()
    {
        Name = z.Name, FullPath = z.FullPath, IsDirectory = z.IsDirectory, Extension = z.IsDirectory ? "" : FileTypes.ExtensionOf(z.Name),
        Size = z.Size, ModifiedUtc = z.ModifiedUtc, Attributes = z.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal, InArchive = true,
    };

    public static FileItem FromPath(string path)
    {
        if (Directory.Exists(path)) return FromInfo(new DirectoryInfo(path));
        if (File.Exists(path)) return FromInfo(new FileInfo(path));
        return new FileItem { Name = Path.GetFileName(path), FullPath = path, Extension = FileTypes.ExtensionOf(path) };
    }

    public static FileItem FromEntry(FileIndex index, int id)
    {
        ref var e = ref index[id];
        string name = index.NameOf(id);
        return new FileItem
        {
            Name = name, FullPath = index.PathOf(id), IsDirectory = e.IsDirectory,
            Extension = e.IsDirectory ? "" : FileTypes.ExtensionOf(name),
            Size = e.IsDirectory ? index.FolderSize(id) : e.Size, ModifiedUtc = new DateTime(Math.Max(0, e.Modified), DateTimeKind.Utc), CreatedUtc = new DateTime(Math.Max(0, e.Created), DateTimeKind.Utc),
            Attributes = e.Attributes, IndexId = id,
        };
    }

    /// <summary>A file or folder on a portable (MTP/WPD) device, listed through <see cref="WpdService"/>.</summary>
    public static FileItem Wpd(WpdService.Entry e) => new()
    {
        Name = e.Name, FullPath = e.Path, IsDirectory = e.IsFolder, IsDevice = true,
        Extension = e.IsFolder ? "" : FileTypes.ExtensionOf(e.Name), Size = e.Size, ModifiedUtc = e.ModifiedUtc,
        Attributes = e.IsFolder ? FileAttributes.Directory : FileAttributes.Normal,
    };

    /// <summary>A phone file or folder found by search, with its folder shown as a readable path.</summary>
    public static FileItem WpdResult(WpdService.SearchItem s) => new()
    {
        Name = s.Entry.Name, FullPath = s.Entry.Path, IsDirectory = s.Entry.IsFolder, IsDevice = true, DeviceLocation = s.Folder,
        Extension = s.Entry.IsFolder ? "" : FileTypes.ExtensionOf(s.Entry.Name), Size = s.Entry.Size,
        ModifiedUtc = s.Entry.ModifiedUtc, CreatedUtc = s.Entry.ModifiedUtc,
        Attributes = s.Entry.IsFolder ? FileAttributes.Directory : FileAttributes.Normal,
    };

    /// <summary>
    /// A search's rows: the drives' matches, then the phone's merged in by the search's sort (both are already in that
    /// order); with no sort (disk or best-match order) the phone's follow.
    /// </summary>
    /// <summary>A later version of the same search: rows already shown keep their object, so their icon and selection stay.</summary>
    public static List<FileItem> Reuse(IEnumerable<FileItem> shown, List<FileItem> next)
    {
        var old = new Dictionary<string, FileItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in shown) old[i.FullPath] = i;
        for (int i = 0; i < next.Count; i++) if (old.TryGetValue(next[i].FullPath, out var kept)) next[i] = kept;
        return next;
    }

    public static List<FileItem> FromSearch(SearchResult r, SortKey sort, bool desc)
    {
        var items = new List<FileItem>(r.Ids.Length + r.Device.Count);
        foreach (var id in r.Ids) items.Add(FromEntry(r.Index, id));
        if (r.Device.Count == 0) return items;
        var phone = r.Device.Select(WpdResult).ToList();
        if (sort == SortKey.None || r.Ranked) { items.AddRange(phone); return items; }
        var merged = new List<FileItem>(items.Count + phone.Count);
        int i = 0, j = 0;
        while (i < items.Count && j < phone.Count) merged.Add(Compare(items[i], phone[j], sort, desc) <= 0 ? items[i++] : phone[j++]);
        while (i < items.Count) merged.Add(items[i++]);
        while (j < phone.Count) merged.Add(phone[j++]);
        return merged;
    }

    private static int Compare(FileItem a, FileItem b, SortKey key, bool desc)
    {
        static string PathOf(FileItem f) => f.IsDevice ? f.Location + "\\" + f.Name : f.FullPath;
        int c = key switch
        {
            SortKey.Path => string.Compare(PathOf(a), PathOf(b), StringComparison.OrdinalIgnoreCase),
            SortKey.Size => a.Size.CompareTo(b.Size),
            SortKey.Modified => a.ModifiedUtc.CompareTo(b.ModifiedUtc),
            SortKey.Created => a.CreatedUtc.CompareTo(b.CreatedUtc),
            SortKey.Extension or SortKey.Type => string.Compare(a.Extension, b.Extension, StringComparison.OrdinalIgnoreCase) is var e and not 0 ? e : SearchEngine.CompareNames(a.Name, b.Name),
            _ => SearchEngine.CompareNames(a.Name, b.Name),
        };
        return desc ? -c : c;
    }

    public static FileItem Virtual(string name, string path, string? subtitle = null, ImageSource? icon = null, string? glyph = null)
    {
        var item = new FileItem { Name = name, FullPath = path, IsDirectory = true, IsVirtual = true, Subtitle = subtitle, Glyph = glyph };
        if (icon != null) item.SetIcon(icon);
        return item;
    }

    public void Refresh()
    {
        try
        {
            FileSystemInfo info = IsDirectory ? new DirectoryInfo(FullPath) : new FileInfo(FullPath);
            if (!info.Exists) return;
            Name = info.Name; if (!IsDirectory) Size = (info as FileInfo)?.Length ?? 0; ModifiedUtc = info.LastWriteTimeUtc; Attributes = info.Attributes;
            OnPropertyChanged(nameof(Name)); OnPropertyChanged(nameof(DisplayName)); OnPropertyChanged(nameof(SizeText)); OnPropertyChanged(nameof(ModifiedText));
        }
        catch { }
    }

    private static long IndexedFolderSize(string path)
    {
        try { var index = App.Index.Index; return index.FolderSize(index.FindDirectory(path)); } catch { return 0; }
    }

    private static DateTime SafeUtc(Func<DateTime> f) { try { return f(); } catch { return default; } }

    private static string AttrString(FileAttributes a)
    {
        var sb = new System.Text.StringBuilder(6);
        if ((a & FileAttributes.ReadOnly) != 0) sb.Append('R');
        if ((a & FileAttributes.Hidden) != 0) sb.Append('H');
        if ((a & FileAttributes.System) != 0) sb.Append('S');
        if ((a & FileAttributes.Archive) != 0) sb.Append('A');
        if ((a & FileAttributes.ReparsePoint) != 0) sb.Append('L');
        if ((a & FileAttributes.Compressed) != 0) sb.Append('C');
        if ((a & FileAttributes.Encrypted) != 0) sb.Append('E');
        return sb.ToString();
    }

    public override string ToString() => FullPath;
}
