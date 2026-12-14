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
        QualitySlider.Value = s.ThumbQuality;
        MemMbBox.Text = s.MemCacheMB.ToString(); MemCountBox.Text = s.MemCacheCount.ToString();
        (s.MemCacheBySize ? MemBySize : MemByCount).IsChecked = true;
        Quality_Changed(null, null); Mem_Changed(null, null);
        IndexingStatus.Subscribe(OnStatus);
        Unloaded += (_, _) => IndexingStatus.Unsubscribe(OnStatus);
        RefreshPage();
        RefreshSizes();
        LoadPrefix();
    }

    // ------------------------------------------------------------------ word-start lists (FTS5 prefix indexes)

    private string? _prefixInUse;
    private long _contentBytes = -1, _contentDocs;
    private RadioButton[] PrefixRadios => new[] { PrefixOff, Prefix3, Prefix34, Prefix23, Prefix234 };
    private static string Label(RadioButton r) => ((TextBlock)((StackPanel)r.Content).Children[0]).Text;
    private string? ChosenPrefix => PrefixRadios.FirstOrDefault(r => r.IsChecked == true)?.Tag as string;

    private void LoadPrefix() => Task.Run(() =>
    {
        try
        {
            string inUse = App.Db.ContentPrefixInUse(); long bytes = App.Db.ContentIndexBytes(), docs = App.Db.Stats().contentRows;
            Dispatcher.BeginInvoke(() =>
            {
                _prefixInUse = inUse; _contentBytes = bytes; _contentDocs = docs;
                foreach (var r in PrefixRadios) r.IsChecked = (string)r.Tag == inUse;   // one hand-set in settings.json and not listed ticks none
                ShowPrefix();
            });
        }
        catch (Exception ex) { Log.Warn("Content index word starts: " + ex.Message); }
    });

    // index size against no lists, from two samples of real text (2026-12-13): Off .47, 3 .75, 3+4 1.0, 2+3 1.05, 2+3+4 1.32
    private static double PrefixSize(string p) => .47 + (p.Contains('2') ? .30 : 0) + (p.Contains('3') ? .28 : 0) + (p.Contains('4') ? .25 : 0);

    // count of matches on this PC's 5 GB content index (2026-12-13): with a list measured, except 2 letters (estimated from
    // 3); without one 2 and 5 letters measured, 3 and 4 estimated from how many words start that way (~8 µs a word)
    private static string Speed(int letters, string p) => (letters, p.Contains((char)('0' + letters))) switch
    {
        (2, true) => "~50 ms", (2, false) => "0.5-1 s",
        (3, true) => "~35 ms", (3, false) => "~120-250 ms",
        (_, true) => "~10 ms", (_, false) => "~60 ms",
    };

    private void Prefix_Changed(object sender, RoutedEventArgs e) => ShowPrefix();

    private void ShowPrefix()
    {
        if (_prefixInUse == null || PrefixNow == null) return;
        static string F(double b) => Core.Search.SizeRange.Format((long)b);
        foreach (var r in PrefixRadios)
        {
            string p = (string)r.Tag;
            double est = _contentBytes * PrefixSize(p) / PrefixSize(_prefixInUse);
            string size = _contentBytes < 0 ? "" : p == _prefixInUse ? $"{F(_contentBytes)} now · "
                : $"≈ {F(est)} ({F(Math.Abs(est - _contentBytes))} {(est < _contentBytes ? "smaller" : "bigger")}) · ";
            ((TextBlock)((StackPanel)r.Content).Children[1]).Text = size + $"2 letters {Speed(2, p)}, 3 letters {Speed(3, p)}, 4 letters {Speed(4, p)}";
        }
        var inUse = PrefixRadios.FirstOrDefault(r => (string)r.Tag == _prefixInUse);
        string chosen = ChosenPrefix ?? _prefixInUse;
        PrefixApply.IsEnabled = chosen != _prefixInUse;
        PrefixNow.Text = $"In use: {(inUse != null ? Label(inUse) : $"'{_prefixInUse}'")}" + (_contentBytes >= 0 ? $", content index {F(_contentBytes)}." : ".") +
            (chosen == _prefixInUse ? "" : $" Applying empties the content index and reads all {_contentDocs:N0} documents again in the background " +
                                            "(hours on a big index); content: searches find only what's been read again until then. Metadata is kept.");
    }

    private void PrefixApply_Click(object sender, RoutedEventArgs e)
    {
        string? chosen = ChosenPrefix;
        if (chosen == null || _prefixInUse == null || chosen == _prefixInUse) return;
        // no dialog in --test: it would open on the owner's screen (--click drives this button there)
        if (!App.TestMode && MessageBox.Show($"Make the content index again with {Label(PrefixRadios.First(r => (string)r.Tag == chosen)).ToLowerInvariant()}?\n\n" +
                $"All {_contentDocs:N0} documents are read again in the background, which can take hours. Until then content: searches " +
                "find only what has been read again. Metadata is kept.", "FileHub", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Log.Info($"Content index word starts: '{_prefixInUse}' → '{chosen}'; re-reading every document");
        AppSettings.Current.Index.ContentPrefix = chosen;
        AppSettings.Current.Save();
        PrefixApply.IsEnabled = false;
        Task.Run(() => App.Content.ClearAndRebuild(metadataToo: false)).ContinueWith(_ => { LoadPrefix(); Dispatcher.BeginInvoke(RefreshPage); });
    }

    private void OnStatus() => Dispatcher.BeginInvoke(RefreshPage);

    public void RefreshPage()
    {
        var idx = App.Index;
        StatusText.Text = $"{idx.State}: {idx.StatusText}";
        Mem_Changed(null, null);   // keeps the "Now:" line of the RAM estimate current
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
                long contentBytes = App.Db.ContentIndexBytes();   // instant: one row
                Dispatcher.BeginInvoke(() =>
                {
                    ThumbStats.Text = $"{thumbs:N0} thumbnails ({thumbSize}) · {st.contentRows:N0} documents · {st.propsRows:N0} metadata rows · database {dbSize}";
                    _contentBytes = contentBytes; _contentDocs = st.contentRows; ShowPrefix();   // grows while documents are read again
                });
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
        s.ThumbQuality = (int)QualitySlider.Value;
        s.MemCacheBySize = MemBySize.IsChecked == true;
        if (int.TryParse(MemMbBox.Text, out int memMb)) s.MemCacheMB = memMb;
        if (int.TryParse(MemCountBox.Text, out int memCount)) s.MemCacheCount = memCount;
        App.Imaging.SetMemoryLimit(s.MemCacheBySize, s.MemCacheCount, s.MemCacheMB);
        AppSettings.Current.Save();
    }

    // JPEG size against quality 85 (FileHub's quality before 0.3.132), from 200 of this PC's thumbnails re-encoded with
    // Windows' encoder on 2026-12-13; 75 is written as 74 (see ShellImaging.Encode)
    private static readonly (int q, double ratio)[] QualitySizes =
        { (30, .44), (40, .48), (50, .57), (60, .60), (70, .77), (74, .86), (80, .93), (85, 1.0), (90, 1.17), (95, 1.49), (100, 2.39) };

    private static double SizeAt(int q)
    {
        if (q == 75) q = 74;
        for (int i = 1; i < QualitySizes.Length; i++)
            if (q <= QualitySizes[i].q)
            {
                var (q0, r0) = QualitySizes[i - 1]; var (q1, r1) = QualitySizes[i];
                return r0 + (r1 - r0) * (q - q0) / (q1 - q0);
            }
        return QualitySizes[^1].ratio;
    }

    private void Quality_Changed(object? sender, RoutedPropertyChangedEventArgs<double>? e)
    {
        if (QualityNote == null) return;   // the slider fires while the page is still being built
        int q = (int)QualitySlider.Value;
        QualityText.Text = q.ToString();
        QualityNote.Text = $"About {SizeAt(q) * 100:F0}% of the space quality 85 took. Lower is smaller but softer; the difference is hardest " +
                           "to see below Extra large icons. Applies to thumbnails made from now on: Rebuild thumbnails on a drive above " +
                           "remakes its old ones. Pictures with see-through parts are kept as PNG, which quality doesn't change.";
    }

    private const long BiggestPicture = 256 * 256 * 4;   // an Extra large (256 px) thumbnail in memory

    private void Mem_Changed(object? sender, RoutedEventArgs? e)
    {
        if (MemNote == null || MemCountBox == null || MemMbBox == null) return;   // events fire while the page is still being built
        static string F(double b) => Core.Search.SizeRange.Format((long)b);
        var (n, bytes) = App.Imaging.MemoryUse;
        double avg = n > 0 ? (double)bytes / n : 0;
        string now = n > 0
            ? $"Now: {n:N0} pictures in memory, {F(bytes)} (about {F(avg)} each with the views used so far)."
            : "Nothing in memory yet: open a few folders for a real average.";
        string est;
        if (MemBySize.IsChecked == true)
            est = int.TryParse(MemMbBox.Text, out int mb) && mb > 0
                ? $"{mb:N0} MB holds " + (n > 0 ? $"about {mb * 1048576.0 / avg:N0} pictures at that average, and " : "") +
                  $"at least {mb * 1048576L / BiggestPicture:N0} Extra large thumbnails (256 KB each). The cache never grows past it."
                : "Type a size in MB.";
        else
            est = int.TryParse(MemCountBox.Text, out int count) && count > 0
                ? $"{count:N0} pictures take " + (n > 0 ? $"about {F(count * avg)} at that average, and " : "") +
                  $"up to {F(count * (double)BiggestPicture)} if they're all Extra large thumbnails."
                : "Type a number of pictures.";
        MemNote.Text = now + "\n" + est + "\nSize keeps RAM predictable; count keeps the same number of pictures in every view. " +
                       "A picture that drops out comes back from thumbs.db in a few milliseconds when it's shown again.";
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
        Task.Run(() => App.Content.ClearAndRebuild()).ContinueWith(_ => Dispatcher.BeginInvoke(RefreshPage));
    }
}
