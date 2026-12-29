using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.UI.Common;
using FileHub.Platform;

namespace FileHub.UI.Explorer;

/// <summary>A tab's sort: how the list is ordered, picking a sort, and which sorts Sort by offers.</summary>
public sealed partial class ExplorerTab
{
    // ------------------------------------------------------------------ sorting / view

    private void SortItems(List<FileItem> items) => SortList(items, _sortBy, _sortDesc, hurry: true);   // on the window's thread

    /// <summary>Sorts the list. Some sorts need file details from the database: <paramref name="hurry"/> waits 150 ms for them at
    /// most (indexing can keep the disk busy for seconds) and then sorts without; false when that happened.</summary>
    private static bool SortList(List<FileItem> items, string sortBy, bool sortDesc, bool hurry = false)
    {
        bool inTime = true;
        Dictionary<string, TValue>? Details<TValue>(Func<List<string>, Dictionary<string, TValue>> read)
        {
            var files = items.Where(i => !i.IsDirectory && !i.IsVirtual).Select(i => i.FullPath).ToList();
            if (files.Count == 0) return null;
            if (!hurry) return read(files);
            var reading = Task.Run(() => read(files));
            return (inTime = reading.Wait(150)) ? reading.Result : null;
        }
        bool foldersFirst = AppSettings.Current.Explorer.FoldersFirst;
        int sign = sortDesc ? -1 : 1;
        // "Date" like Explorer's: when a photo was taken, otherwise when the item was last modified
        var taken = sortBy == "Date" ? Details(p => App.Db.GetDatesTaken(p)) : null;
        DateTime DateOf(FileItem i) => taken != null && taken.TryGetValue(i.FullPath, out var d) ? d : i.ModifiedUtc;
        // file details ("prop:Artist"…) come from the metadata index; files without one sort as empty
        var props = sortBy.StartsWith("prop:") ? Details(p => App.Db.GetPropValues(p, sortBy[5..])) : null;
        string PropOf(FileItem i) => props != null && props.TryGetValue(i.FullPath, out var v) ? v.Trim('‪', '‬', ' ') : "";
        Comparison<FileItem> cmp = sortBy switch
        {
            _ when props != null => (a, b) => SearchEngine.CompareNames(PropOf(a), PropOf(b)),
            "Date" => (a, b) => DateOf(a).CompareTo(DateOf(b)),
            "Modified" => (a, b) => a.ModifiedUtc.CompareTo(b.ModifiedUtc),
            "Created" => (a, b) => a.CreatedUtc.CompareTo(b.CreatedUtc),
            "Size" => (a, b) => a.Size.CompareTo(b.Size),
            "Type" => (a, b) => string.Compare(a.TypeName, b.TypeName, StringComparison.OrdinalIgnoreCase),
            "Extension" => (a, b) => string.Compare(a.Extension, b.Extension, StringComparison.OrdinalIgnoreCase),
            "Location" => (a, b) => string.Compare(a.Location, b.Location, StringComparison.OrdinalIgnoreCase),
            _ => (a, b) => SearchEngine.CompareNames(a.Name, b.Name),
        };
        items.Sort((a, b) =>
        {
            // This PC's sorts keep what they can't place (a phone, an unknown size) last in either order
            if (sortBy is "Drive" or "Space")
            {
                int c = sortBy == "Drive" ? DriveSpace.CompareLetters(a.FullPath, b.FullPath, sortDesc) : DriveSpace.CompareFree(a.Space, b.Space, sortDesc);
                return c != 0 ? c : SearchEngine.CompareNames(a.Name, b.Name);
            }
            if (foldersFirst && a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
            int r = cmp(a, b);
            if (r == 0) r = SearchEngine.CompareNames(a.Name, b.Name);
            return sign * r;
        });
        return inTime;
    }

    public void SetSort(string key, bool? descending = null)
    {
        bool pcSearch = _path == ThisPcPath && IsSearch;   // found files sort as files do, and that isn't kept as This PC's own sort
        if (descending == null && _path == ThisPcPath && !pcSearch && key == "Name") key = "Drive";   // This PC's Name header goes by letter
        if (descending == null) _sortDesc = string.Equals(key, _sortBy, StringComparison.OrdinalIgnoreCase) ? !_sortDesc : SortFields.StartDescending(key);   // a column header
        else _sortDesc = descending.Value;
        _sortBy = key;
        var ex = AppSettings.Current.Explorer;
        if (ex.SortAllFolders && _path != ThisPcPath && !SortFields.IsThisPcKey(key)) { ex.DefaultSortBy = key; ex.DefaultSortDescending = _sortDesc; AppSettings.Current.Save(); }
        OnPropertyChanged(nameof(SortBy)); OnPropertyChanged(nameof(SortDescending));
        // sorted off the window's thread (81,000 items: 0.3 s the window used to freeze for); a newer sort or a reload wins
        var source = _items; var items = source.ToList();
        string sortBy = _sortBy; bool desc = _sortDesc; int version = ++_sortVersion;
        Task.Run(() => SortList(items, sortBy, desc)).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully && version == _sortVersion && ReferenceEquals(_items, source)) Items = items;
        }, TaskScheduler.FromCurrentSynchronizationContext());
        if (!pcSearch) PersistView();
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
        var ex = AppSettings.Current.Explorer;
        _sortChoices = null;
        if (_path == ThisPcPath) SetSort("Drive", false); else SetSort(ex.DefaultSortBy, ex.DefaultSortDescending);
    }
}
