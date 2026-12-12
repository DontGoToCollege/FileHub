using System.IO;
using System.Windows;
using System.Windows.Controls;
using FileHub.UI.Common;
using FileHub.Core.Settings;
using FileHub.Platform;

namespace FileHub.UI.Hub;

public partial class IndexPage : UserControl, ISavablePage, IRefreshablePage
{
    public IndexPage()
    {
        InitializeComponent();
        var s = AppSettings.Current.Index;
        AllFixed.IsChecked = s.IndexAllFixedDrives; Removable.IsChecked = s.IndexRemovableDrives;
        RootsBox.Text = string.Join(Environment.NewLine, s.Roots);
        ExcludesBox.Text = string.Join(Environment.NewLine, s.Excludes);
        RebuildStartup.IsChecked = s.RebuildOnStartup; IntervalBox.Text = s.RebuildIntervalHours.ToString();
        ContentOn.IsChecked = s.ContentIndexing; MaxMbBox.Text = s.ContentMaxMB.ToString();
        ContentExtBox.Text = string.Join(" ", s.ContentExtensions);
        MetaOn.IsChecked = s.MetadataIndexing; MetaExtBox.Text = string.Join(" ", s.MetadataExtensions);
        ThumbsOn.IsChecked = s.ThumbnailCaching;
        IndexingStatus.Subscribe(OnStatus);
        Unloaded += (_, _) => IndexingStatus.Unsubscribe(OnStatus);
        RefreshPage();
        RefreshSizes();
    }

    private void OnStatus() => Dispatcher.BeginInvoke(RefreshPage);

    public void RefreshPage()
    {
        var idx = App.Index;
        StatusText.Text = $"{idx.State}: {idx.StatusText}";
        try
        {
            var fi = new FileInfo(Paths.IndexFile);
            string snap = fi.Exists ? $"snapshot {Core.Search.SizeRange.Format(fi.Length)}, saved {fi.LastWriteTime:g}" : "no snapshot yet";
            StatsText.Text = $"{idx.Index.LiveCount:N0} files and folders in memory · built {idx.Index.BuiltUtc.ToLocalTime():g} · {snap} · roots: {string.Join(", ", idx.GetRoots())}";
        }
        catch { }
        ContentStatusText.Text = IndexingStatus.PassLines;
        PauseContent.IsChecked = App.ContentPaused; PauseThumbs.IsChecked = App.ThumbsPaused;
        Task.Run(() =>
        {
            try { var rows = DriveRows(); Dispatcher.BeginInvoke(() => ShowRows(rows)); } catch { }
            try
            {
                var st = App.Db.Stats(); long thumbs = App.Thumbs.Count(); string thumbSize = Core.Search.SizeRange.Format(App.Thumbs.FileSize);
                var dbSize = new FileInfo(Paths.MetaDbFile) is { Exists: true } f ? Core.Search.SizeRange.Format(f.Length) : "0";
                Dispatcher.BeginInvoke(() => ThumbStats.Text = $"{thumbs:N0} thumbnails ({thumbSize}) · {st.contentRows:N0} documents · {st.propsRows:N0} metadata rows · database {dbSize}");
            }
            catch { }
        });
    }

    public sealed record DriveRow(string Drive, string Name, string Kind, string Names, string Contents, string Thumbnails)
    {
        public string? Key { get; init; }          // FileHub's record of the drive; null when Windows couldn't identify it
        public bool Include { get; init; } = true;
        public bool Online { get; init; }
        public string Prefix { get; init; } = "";  // where its meta.db / thumbs.db rows are stored: "F:\" or a parked "::key\"
        public bool CanToggle => Key != null;
        public string Size { get; init; } = "…";
        public string? SizeTip { get; init; }
    }

    // ------------------------------------------------------------------ per-drive sizes, include, rebuild, delete

    private Dictionary<string, long> _metaRows = new(), _thumbBytes = new();
    private long _metaFile, _thumbFile;
    private bool _sizesReady;
    private string? _selectedKey;

    /// <summary>Reads how much each drive takes in meta.db and thumbs.db (a second or two), then refreshes the grid.</summary>
    private void RefreshSizes() => Task.Run(() =>
    {
        try
        {
            var rows = App.Db.RowsByDrive();
            var bytes = App.Thumbs.BytesByDrive();   // null while its size index is first being built (once, after updating)
            for (int i = 0; bytes == null && i < 60; i++) { Thread.Sleep(2000); bytes = App.Thumbs.BytesByDrive(); }
            if (bytes == null) return;
            long metaFile = new FileInfo(Paths.MetaDbFile) is { Exists: true } m ? m.Length : 0, thumbFile = App.Thumbs.FileSize;
            Dispatcher.BeginInvoke(() => { _metaRows = rows; _thumbBytes = bytes; _metaFile = metaFile; _thumbFile = thumbFile; _sizesReady = true; RefreshPage(); });
        }
        catch (Exception ex) { Log.Warn("Index sizes: " + ex.Message); }
    });

    /// <summary>A drive's share of each database file: thumbnails by their stored bytes, contents &amp; metadata by its share
    /// of rows (the full-text index can't be split by drive). Free pages and indexes are spread the same way.</summary>
    private (string size, string? tip) SizeOf(string prefix)
    {
        if (!_sizesReady) return ("…", null);
        string k = prefix.StartsWith("::") ? prefix : prefix[..2].ToUpperInvariant();
        long rowsAll = _metaRows.Values.Sum(), bytesAll = _thumbBytes.Values.Sum();
        long meta = rowsAll == 0 ? 0 : (long)((double)_metaRows.GetValueOrDefault(k) / rowsAll * _metaFile);
        long thumbs = bytesAll == 0 ? 0 : (long)((double)_thumbBytes.GetValueOrDefault(k) / bytesAll * _thumbFile);
        long total = meta + thumbs;
        if (total == 0) return ("0", "Nothing stored for this drive");
        string F(long b) => Core.Search.SizeRange.Format(b);
        return (F(total), $"Contents & metadata ≈ {F(meta)} ({meta * 100.0 / total:F0}%)\nThumbnails {F(thumbs)} ({thumbs * 100.0 / total:F0}%)\n" +
                          "(contents & metadata estimated from this drive's share of the database's rows)");
    }

    private void ShowRows(List<DriveRow> rows)
    {
        string? keep = _selectedKey;
        DrivesGrid.ItemsSource = rows;
        DrivesGrid.SelectedItem = rows.FirstOrDefault(r => r.Key != null && r.Key == keep);   // the grid refreshes with every status change
        _selectedKey = keep;
        UpdateDriveButtons();
    }

    private void Drives_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DrivesGrid.SelectedItem is DriveRow r) _selectedKey = r.Key;
        else if (e.RemovedItems.Count > 0 && e.AddedItems.Count == 0 && DrivesGrid.ItemsSource is List<DriveRow> l && l.Any(x => x.Key == _selectedKey)) _selectedKey = null;
        UpdateDriveButtons();
    }

    private DriveRow? Selected => DrivesGrid.SelectedItem as DriveRow;

    private void UpdateDriveButtons()
    {
        var r = Selected;
        bool rebuild = r is { Online: true, Include: true };
        RebuildContentBtn.IsEnabled = RebuildThumbsBtn.IsEnabled = RebuildBothBtn.IsEnabled = rebuild;
        DeleteDriveBtn.IsEnabled = r?.Key != null;
        SelectedText.Text = r == null ? "Selected drive: none" : $"Selected drive: {r.Drive} {r.Name}";
    }

    private void Include_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: DriveRow { Key: { } key } } cb) return;
        var off = AppSettings.Current.Index.ExcludedDrives;
        off.Remove(key);
        if (cb.IsChecked != true) off.Add(key);
        AppSettings.Current.Save();
        Log.Info($"Index & database: drive {key} {(cb.IsChecked == true ? "included" : "excluded")}");
        _ = App.Index.ResyncDrivesAsync().ContinueWith(_ => Dispatcher.BeginInvoke(RefreshPage));
    }

    private void PausePass_Click(object sender, RoutedEventArgs e) =>
        App.SetPassPaused(sender == PauseThumbs, ((CheckBox)sender).IsChecked == true);

    private void RebuildDrive_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { Online: true } r || sender is not Button { Tag: string what }) return;
        Log.Info($"Index & database: rebuilding {what} of {r.Drive}");
        Task.Run(() =>
        {
            // clearing a drive can take half a minute: say so on every screen until the pass takes over the status
            if (what is "content" or "both") { App.Content.Status($"Content indexing: clearing {r.Drive}…"); App.Db.RemovePrefix(r.Prefix); App.Content.RequestFullPass(); }
            if (what is "thumbs" or "both") { App.ThumbPass.Status($"Thumbnails: clearing {r.Drive}…"); App.Thumbs.Remove(r.Prefix); App.Imaging.ClearMemory(); App.ThumbPass.RequestFullPass(); }
        }).ContinueWith(_ => Dispatcher.BeginInvoke(RefreshSizes));
    }

    private void DeleteDrive_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { Key: { } key } r) return;
        string what = r.Online
            ? $"Delete everything FileHub keeps for {r.Drive} {r.Name} (its file list, contents & metadata and thumbnails) and stop indexing it?\n\nTick Include again later to index it from scratch."
            : $"Delete everything FileHub keeps for {r.Drive} {r.Name} (its set-aside file list, contents & metadata and thumbnails)?\n\nIf it's plugged in again it's indexed as a new drive.";
        if (MessageBox.Show(what, "FileHub", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        Log.Info($"Index & database: deleting {r.Drive} ({key})");
        var off = AppSettings.Current.Index.ExcludedDrives;
        if (r.Online && !off.Contains(key)) { off.Add(key); AppSettings.Current.Save(); }
        Task.Run(async () =>
        {
            if (r.Online) await App.Index.ResyncDrivesAsync();   // sets its file list aside first, as for an unplugged drive
            await App.Index.ForgetDriveAsync(key, keepRecord: r.Online);
            if (!r.Online) { off.Remove(key); AppSettings.Current.Save(); }
            App.Db.RemovePrefix(r.Prefix); App.Thumbs.Remove(r.Prefix); App.Imaging.ClearMemory();
        }).ContinueWith(_ => Dispatcher.BeginInvoke(() => { RefreshSizes(); RefreshPage(); }));
    }

    // volume labels are read once per page (a sleeping hard drive can take seconds to answer), off the UI thread
    private readonly System.Collections.Concurrent.ConcurrentDictionary<char, string> _labels = new();

    /// <summary>One row per indexed drive: its name, kind, and how far each pass has got on it.</summary>
    private List<DriveRow> DriveRows()
    {
        var content = App.Content.DriveProgress(); var thumbs = App.ThumbPass.DriveProgress();
        var records = App.Index.Drives.Drives.ToArray(); var off = AppSettings.Current.Index.ExcludedDrives.ToHashSet();
        var letters = App.Index.GetRoots().Where(r => r.Length >= 2 && r[1] == ':').Select(r => char.ToUpperInvariant(r[0]))
            .Concat(content.Select(p => p.drive)).Concat(thumbs.Select(p => p.drive)).Where(char.IsLetter).Distinct().OrderBy(c => c)
            .Where(c => Environment.GetLogicalDrives().Contains(c + ":\\"))
            .Where(c => !records.Any(x => !x.Online && off.Contains(x.Key) && x.Letter == c.ToString()));   // unplugged or switched off: its own row below
        // the pass works on the first drive in its order that still has files left
        char contentAt = content.Where(p => p.left > 0).Select(p => p.drive).FirstOrDefault(d => true, '\0');
        char thumbsAt = thumbs.Where(p => p.left > 0).Select(p => p.drive).FirstOrDefault(d => true, '\0');
        string contentWord = App.Content.Paused ? "paused" : App.Content.IsRunning ? "working" : "";
        string thumbWord = App.ThumbPass.Paused ? "paused" : App.ThumbPass.WaitingForContent ? "waiting for contents" : App.ThumbPass.IsRunning ? "working" : "";
        string names = App.Index.State == Core.Indexing.IndexState.Ready ? "100%" : App.Index.State.ToString();
        return letters.Select(d =>
        {
            string root = d + ":\\";
            string label = _labels.GetOrAdd(d, _ =>
            {
                try { var di = new DriveInfo(root); return di.IsReady ? di.VolumeLabel : "(not ready)"; } catch { return ""; }
            });
            var (size, tip) = SizeOf(root);
            return new DriveRow(d + ":", label, Core.Indexing.ContentIndexer.KindName(root), names,
                Cell(content, d, d == contentAt ? contentWord : ""), Cell(thumbs, d, d == thumbsAt ? thumbWord : ""))
                { Key = records.FirstOrDefault(x => x.Online && x.Letter == d.ToString())?.Key, Online = true, Prefix = root, Size = size, SizeTip = tip };
        }).Concat(records.Where(x => !x.Online).OrderBy(x => x.Letter).Select(x =>
        {
            string prefix = x.RowsAt is { } at ? at + ":\\" : Core.Indexing.DriveRegistry.Parked(x);
            var (size, tip) = SizeOf(prefix);
            bool excluded = off.Contains(x.Key);
            return new DriveRow(x.Letter + ":", x.Label, x.Kind, excluded ? "not included" : "offline",
                $"kept · last seen as {x.Letter}: {x.LastSeenUtc.ToLocalTime():g}", "kept")
                { Key = x.Key, Include = !excluded, Online = false, Prefix = prefix, Size = size, SizeTip = tip };
        })).ToList();
    }

    /// <summary>"37% (12,345 / 33,000) · working"; "—" before the pass has run; never rounds up to 100% while files are left.</summary>
    private static string Cell(IReadOnlyList<(char drive, int total, int left)> progress, char d, string word)
    {
        if (progress.Count == 0) return "—";
        var p = progress.FirstOrDefault(x => x.drive == d);
        if (p.total == 0) return "nothing to do";
        int done = p.total - p.left;
        return $"{done * 100L / p.total}%  ({done:N0} / {p.total:N0})" + (p.left > 0 && word.Length > 0 ? " · " + word : "");
    }

    public void SavePage()
    {
        var s = AppSettings.Current.Index;
        s.IndexAllFixedDrives = AllFixed.IsChecked == true; s.IndexRemovableDrives = Removable.IsChecked == true;
        s.Roots = Lines(RootsBox.Text); s.Excludes = Lines(ExcludesBox.Text);
        s.RebuildOnStartup = RebuildStartup.IsChecked == true;
        if (int.TryParse(IntervalBox.Text, out int h)) s.RebuildIntervalHours = Math.Max(1, h);
        s.ContentIndexing = ContentOn.IsChecked == true;
        if (int.TryParse(MaxMbBox.Text, out int mb)) s.ContentMaxMB = Math.Max(1, mb);
        s.ContentExtensions = Words(ContentExtBox.Text); s.MetadataIndexing = MetaOn.IsChecked == true; s.MetadataExtensions = Words(MetaExtBox.Text);
        s.ThumbnailCaching = ThumbsOn.IsChecked == true;
        App.Imaging.DiskCacheEnabled = s.ThumbnailCaching;
        AppSettings.Current.Save();
    }

    private static List<string> Lines(string t) => t.Split('\n').Select(x => x.Trim().TrimEnd('\r')).Where(x => x.Length > 0).ToList();
    private static List<string> Words(string t) => t.Split(new[] { ' ', ',', ';', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim().TrimStart('.').ToLowerInvariant()).Distinct().ToList();

    private void Rebuild_Click(object sender, RoutedEventArgs e) { SavePage(); _ = App.Index.RebuildAsync(); }
    private void Save_Click(object sender, RoutedEventArgs e) => _ = App.Index.SaveAsync().ContinueWith(_ => Dispatcher.BeginInvoke(RefreshPage));
    private void Rescan_Click(object sender, RoutedEventArgs e) { SavePage(); App.Content.RequestFullPass(); }
    private void OpenData_Click(object sender, RoutedEventArgs e) => Core.Shell.ShellUtil.Open(Paths.DataDir);
    private void ClearThumbs_Click(object sender, RoutedEventArgs e) { Task.Run(() => { App.Thumbs.Clear(); App.Imaging.ClearMemory(); }).ContinueWith(_ => Dispatcher.BeginInvoke(RefreshPage)); }
    private void ClearContent_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("Delete all indexed file contents and metadata? They will be re-indexed in the background.", "FileHub", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Task.Run(App.Content.ClearAndRebuild).ContinueWith(_ => Dispatcher.BeginInvoke(RefreshPage));
    }
}
