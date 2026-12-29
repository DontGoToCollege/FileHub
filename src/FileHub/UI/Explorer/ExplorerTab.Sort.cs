using System.Windows.Input;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.UI.Common;
using FileHub.Platform;

namespace FileHub.UI.Explorer;

/// <summary>A tab's sort: how the list is ordered, picking a sort, and which sorts Sort by offers.</summary>
public sealed partial class ExplorerTab
{
    // ------------------------------------------------------------------ sorting / view

    private void SortItems(List<FileItem> items) => SortList(items, _sort, hurry: true);   // on the window's thread

    /// <summary>Sorts the list by every level in turn. Some levels need file details from the database: <paramref name="hurry"/>
    /// waits 150 ms for all of them at most (indexing can keep the disk busy for seconds) and then sorts without; false when
    /// that happened.</summary>
    private static bool SortList(List<FileItem> items, SortLevel[] sort, bool hurry = false)
    {
        // "Date" like Explorer's: when a photo was taken, otherwise when the item was last modified
        // file details ("prop:Artist"…) come from the metadata index; files without one sort as empty
        var keys = sort.Select(l => l.Key).Where(k => k == "Date" || k.StartsWith("prop:")).ToList();
        Dictionary<string, DateTime>? taken = null;
        var props = new Dictionary<string, Dictionary<string, string>>();
        bool inTime = true;
        if (keys.Count > 0 && items.Where(i => !i.IsDirectory && !i.IsVirtual).Select(i => i.FullPath).ToList() is { Count: > 0 } files)
        {
            (Dictionary<string, DateTime>?, Dictionary<string, Dictionary<string, string>>) Read() =>
                (keys.Contains("Date") ? App.Db.GetDatesTaken(files) : null,
                 keys.Where(k => k != "Date").ToDictionary(k => k, k => App.Db.GetPropValues(files, k[5..])));
            if (!hurry) (taken, props) = Read();
            else
            {
                var reading = Task.Run(Read);
                if (inTime = reading.Wait(150)) (taken, props) = reading.Result;
            }
        }
        items.Sort(Comparer(sort, AppSettings.Current.Explorer.FoldersFirst,
            i => taken != null && taken.TryGetValue(i.FullPath, out var d) ? d : i.ModifiedUtc,
            (key, i) => props.TryGetValue(key, out var of) && of.TryGetValue(i.FullPath, out var v) ? v.Trim('‪', '‬', ' ') : ""));
        return inTime;
    }

    /// <summary>The order a sort puts two items in: folders first stays outermost, each level has its own direction, and ties
    /// end by name in the first level's direction.</summary>
    internal static Comparison<FileItem> Comparer(SortLevel[] sort, bool foldersFirst, Func<FileItem, DateTime> dateOf, Func<string, FileItem, string> propOf)
    {
        Comparison<FileItem> Level(SortLevel l)
        {
            // This PC's sorts keep what they can't place (a phone, an unknown size) last in either order
            if (l.Key == "Drive") return (a, b) => DriveSpace.CompareLetters(a.FullPath, b.FullPath, l.Descending);
            if (l.Key == "Space") return (a, b) => DriveSpace.CompareFree(a.Space, b.Space, l.Descending);
            Comparison<FileItem> cmp = l.Key switch
            {
                _ when l.Key.StartsWith("prop:") => (a, b) => SearchEngine.CompareNames(propOf(l.Key, a), propOf(l.Key, b)),
                "Date" => (a, b) => dateOf(a).CompareTo(dateOf(b)),
                "Modified" => (a, b) => a.ModifiedUtc.CompareTo(b.ModifiedUtc),
                "Created" => (a, b) => a.CreatedUtc.CompareTo(b.CreatedUtc),
                "Size" => (a, b) => a.Size.CompareTo(b.Size),
                "Type" => (a, b) => string.Compare(a.TypeName, b.TypeName, StringComparison.OrdinalIgnoreCase),
                "Extension" => (a, b) => string.Compare(a.Extension, b.Extension, StringComparison.OrdinalIgnoreCase),
                "Location" => (a, b) => string.Compare(a.Location, b.Location, StringComparison.OrdinalIgnoreCase),
                _ => (a, b) => SearchEngine.CompareNames(a.Name, b.Name),
            };
            return l.Descending ? (a, b) => cmp(b, a) : cmp;
        }
        var levels = sort.Select(Level).ToArray();
        bool pc = SortFields.IsThisPcKey(sort[0].Key);   // no folders first there, and names ascending
        int sign = sort[0].Descending && !pc ? -1 : 1;
        return (a, b) =>
        {
            if (foldersFirst && !pc && a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
            foreach (var level in levels)
                if (level(a, b) is var r and not 0) return r;
            return sign * SearchEngine.CompareNames(a.Name, b.Name);
        };
    }

    /// <summary>One column alone: a column header (no order given: the same column again flips it) or a picked sort.</summary>
    public void SetSort(string key, bool? descending = null)
    {
        if (descending == null && _path == ThisPcPath && !IsSearch && key == "Name") key = "Drive";   // This PC's Name header goes by letter
        SetSortLevels(SortLevel.Of(key, descending ?? (string.Equals(key, SortBy, StringComparison.OrdinalIgnoreCase) ? !SortDescending : SortFields.StartDescending(key))));
    }

    /// <summary>A column header: alone that column, with Shift one more level, with Ctrl+Shift back to Name (A to Z).</summary>
    public void HeaderClick(string key, ModifierKeys mods)
    {
        if (!mods.HasFlag(ModifierKeys.Shift)) SetSort(key);
        else if (mods.HasFlag(ModifierKeys.Control)) ResetSortToName();
        else SetSortLevels(SortLevel.ShiftClick(_sort, _path == ThisPcPath && !IsSearch && key == "Name" ? "Drive" : key));
    }

    public void ResetSortToName() => SetSort(_path == ThisPcPath && !IsSearch ? "Drive" : "Name", false);

    public void SetSortLevels(SortLevel[] sort)
    {
        bool pcSearch = _path == ThisPcPath && IsSearch;   // found files sort as files do, and that isn't kept as This PC's own sort
        _sort = sort;
        var ex = AppSettings.Current.Explorer;
        if (ex.SortAllFolders && _path != ThisPcPath && !SortFields.IsThisPcKey(SortBy)) { ex.DefaultSortBy = SortBy; ex.DefaultSortDescending = SortDescending; ex.DefaultThenBy = SortLevel.Then(sort); AppSettings.Current.Save(); }
        OnPropertyChanged(nameof(SortBy)); OnPropertyChanged(nameof(SortDescending));
        // sorted off the window's thread (81,000 items: 0.3 s the window used to freeze for); a newer sort or a reload wins
        var source = _items; var items = source.ToList();
        int version = ++_sortVersion;
        Task.Run(() => SortList(items, sort)).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully && version == _sortVersion && ReferenceEquals(_items, source)) Items = items;
        }, TaskScheduler.FromCurrentSynchronizationContext());
        if (!pcSearch) PersistView();
    }

    /// <summary>The sort a folder's saved view asks for, else the default one (This PC's own: by drive letter).</summary>
    private static SortLevel[] SortOf(FolderView? fv, bool pc)
    {
        var ex = AppSettings.Current.Explorer;
        return fv != null ? SortLevel.Of(fv.SortBy, fv.SortDescending, fv.ThenBy)
            : pc ? SortLevel.Of("Drive", false) : SortLevel.Of(ex.DefaultSortBy, ex.DefaultSortDescending, ex.DefaultThenBy);
    }

    private List<string>? _sortChoices;   // this folder's own Sort by list (null = the default list)

    /// <summary>The sorts Sort by shows here: the folder's own list, or the default list when there is none or one sort applies to all folders.</summary>
    public IReadOnlyCollection<string> SortChoices
    {
        get
        {
            var list = AppSettings.Current.Explorer.SortAllFolders || _sortChoices == null ? AppSettings.Current.Explorer.SortChoices : _sortChoices;
            return _path != ThisPcPath || IsSearch ? list : list.Where(k => !SortFields.IsThisPcKey(k)).Prepend("Drive").Append("Space").ToList();
        }
    }

    /// <summary>Sets which sorts Sort by shows, in order, for this folder or, with one sort for all folders, everywhere.</summary>
    public void SetSortChoices(List<string> list)
    {
        list.RemoveAll(SortFields.IsThisPcKey);
        if (list.Count == 0) return;
        var ex = AppSettings.Current.Explorer;
        if (ex.SortAllFolders) { ex.SortChoices = list; AppSettings.Current.Save(); }
        else { _sortChoices = list; PersistView(); }
    }

    /// <summary>This folder goes back to the default sort and the default Sort by list.</summary>
    public void ResetSort()
    {
        _sortChoices = null;
        SetSortLevels(SortOf(null, _path == ThisPcPath));
    }
}
