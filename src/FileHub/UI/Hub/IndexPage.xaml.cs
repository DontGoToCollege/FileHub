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
        RebuildStartup.IsChecked = s.RebuildOnStartup; UseJournal.IsChecked = s.UseChangeJournal; IntervalBox.Text = s.RebuildIntervalHours.ToString();
        PictureTextOn.IsChecked = s.PictureText;
        ContentOn.IsChecked = s.ContentIndexing; MaxMbBox.Text = s.ContentMaxMB.ToString();
        ContentExtBox.Text = string.Join(" ", s.ContentExtensions);
        MetaOn.IsChecked = s.MetadataIndexing; MetaExtBox.Text = string.Join(" ", s.MetadataExtensions);
        ThumbsOn.IsChecked = s.ThumbnailCaching;
        QualitySlider.Value = s.ThumbQuality;
        WebpSlider.Value = s.WebpQuality;
        MemMbBox.Text = s.MemCacheMB.ToString(); MemCountBox.Text = s.MemCacheCount.ToString();
        (s.MemCacheBySize ? MemBySize : MemByCount).IsChecked = true;
        Quality_Changed(null, null); Mem_Changed(null, null); Webp_Changed(null, null);
        Loaded += (_, _) => { IndexingStatus.Unsubscribe(OnStatus); IndexingStatus.Subscribe(OnStatus); OnStatus(); };   // the page is kept and shown again
        Unloaded += (_, _) => IndexingStatus.Unsubscribe(OnStatus);
        RefreshPage();
        RefreshSizes();
        LoadPrefix();
    }

    // ------------------------------------------------------------------ word-start lists (FTS5 prefix indexes)

    private string? _prefixInUse;
    private long _contentBytes = -1, _contentDocs;

    public sealed record PrefixRow(string Prefix, string Choice, string Size, string Change, string Two, string Three, string Four, string Writes);

    private static readonly (string prefix, string label)[] PrefixChoices =
        { ("", "Off"), ("3", "3-letter starts"), ("3 4", "3- and 4-letter starts (default)"), ("2 3", "2- and 3-letter starts"), ("2 3 4", "2-, 3- and 4-letter starts") };
    private static string Label(string p) => PrefixChoices.FirstOrDefault(c => c.prefix == p).label ?? $"'{p}'";
    private string? ChosenPrefix => (PrefixGrid.SelectedItem as PrefixRow)?.Prefix;

    private void LoadPrefix() => Task.Run(() =>
    {
        try
        {
            string inUse = App.Db.ContentPrefixInUse(); long bytes = App.Db.ContentIndexBytes(), docs = App.Db.Stats().contentRows;
            Dispatcher.BeginInvoke(() => { _prefixInUse = inUse; _contentBytes = bytes; _contentDocs = docs; PrefixGrid.SelectedItem = null; ShowPrefix(); });
        }
        catch (Exception ex) { Log.Warn("Content index word starts: " + ex.Message); }
    });

    // index size against no lists, from two samples of real text (2026-12-13): Off .47, 3 .75, 3+4 1.0, 2+3 1.05, 2+3+4 1.32
    private static double PrefixSize(string p) => .47 + (p.Contains('2') ? .30 : 0) + (p.Contains('3') ? .28 : 0) + (p.Contains('4') ? .25 : 0);

    // ms to write a 60 MB text sample with each choice (2026-12-13)
    private static readonly Dictionary<string, double> PrefixWriteMs = new() { [""] = 454, ["3"] = 697, ["3 4"] = 1484, ["2 3"] = 1503, ["2 3 4"] = 2039 };

    // count of matches on this PC's 5 GB content index (2026-12-13): with a list measured, except 2 letters (estimated from
    // 3); without one 2 and 5 letters measured, 3 and 4 estimated from how many words start that way (~8 µs a word)
    private static string Speed(int letters, string p) => (letters, p.Contains((char)('0' + letters))) switch
    {
        (2, true) => "~50 ms", (2, false) => "0.5-1 s",
        (3, true) => "~35 ms", (3, false) => "~120-250 ms",
        (_, true) => "~10 ms", (_, false) => "~60 ms",
    };

    private void Prefix_Changed(object sender, SelectionChangedEventArgs e) => ShowPrefix(rebuildRows: false);

    private void ShowPrefix(bool rebuildRows = true)
    {
        if (_prefixInUse == null || PrefixNow == null) return;
        static string F(double b) => Core.Search.SizeRange.Format((long)b);
        string inUse = _prefixInUse;
        if (rebuildRows)
        {
            string keep = ChosenPrefix ?? inUse;   // the sizes refresh with every status change: keep the picked row
            var rows = PrefixChoices.Select(c =>
            {
                double est = _contentBytes * PrefixSize(c.prefix) / PrefixSize(inUse);
                bool now = c.prefix == inUse;
                string w = !PrefixWriteMs.TryGetValue(inUse, out var a) || now ? (now ? "in use" : "") : a / PrefixWriteMs[c.prefix] is var x && Math.Abs(x - 1) < .05 ? "about the same" : x > 1 ? $"{x:0.0}× faster" : $"{1 / x:0.0}× slower";
                return new PrefixRow(c.prefix, now ? c.label + " · in use" : c.label,
                    _contentBytes < 0 ? "" : now ? F(_contentBytes) : "≈ " + F(est),
                    _contentBytes < 0 || now ? "" : $"{F(Math.Abs(est - _contentBytes))} {(est < _contentBytes ? "smaller" : "bigger")}",
                    Speed(2, c.prefix), Speed(3, c.prefix), Speed(4, c.prefix), w);
            }).ToList();
            if (PrefixGrid.ItemsSource is not List<PrefixRow> shown || !shown.SequenceEqual(rows)) PrefixGrid.ItemsSource = rows;
            PrefixGrid.SelectedItem = rows.FirstOrDefault(r => r.Prefix == keep);
        }
        string chosen = ChosenPrefix ?? inUse;
        PrefixApply.IsEnabled = chosen != inUse;
        PrefixNow.Text = $"In use: {Label(inUse)}" + (_contentBytes >= 0 ? $", content index {F(_contentBytes)}." : ".") +
            (chosen == inUse ? "" : $" Applying {Label(chosen).ToLowerInvariant()} empties the content index and reads all {_contentDocs:N0} documents again " +
                                     "in the background (hours on a big index); content: searches find only what's been read again until then. Metadata is kept.");
    }

    private void PrefixApply_Click(object sender, RoutedEventArgs e)
    {
        string? chosen = ChosenPrefix;
        if (chosen == null || _prefixInUse == null || chosen == _prefixInUse) return;
        // no dialog in --test: it would open on the owner's screen (--click drives this button there)
        if (!App.TestMode && MessageBox.Show($"Make the content index again with {Label(chosen).ToLowerInvariant()}?\n\n" +
                $"All {_contentDocs:N0} documents are read again in the background, which can take hours. Until then content: searches " +
                "find only what has been read again. Metadata is kept.", "FileHub", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Log.Info($"Content index word starts: '{_prefixInUse}' → '{chosen}'; re-reading every document");
        AppSettings.Current.Index.ContentPrefix = chosen;
        AppSettings.Current.Save();
        PrefixApply.IsEnabled = false;
        Task.Run(() => App.Content.ClearAndRebuild(metadataToo: false)).ContinueWith(_ => { LoadPrefix(); Dispatcher.BeginInvoke(RefreshPage); });
    }

    // ------------------------------------------------------------------ compact thumbnails (WebP, manual)

    private bool _compacting;

    public sealed record WebpRow(string Root, string Drive, string Kind, string Thumbnails, string Now, string After, string Saves, string Time, string SavedAs);

    // WebP size against today's thumbnails (JPEG at 70-85 and PNG), from 360 of this PC's, 60 a drive (2026-12-13);
    // see-through ones are lossless at every quality
    private static readonly (int q, double ratio)[] WebpSizes =
        { (50, .50), (60, .52), (70, .54), (75, .56), (80, .61), (85, .67), (90, .76), (95, .91), (100, 1.11) };

    private static double WebpRatio(int q)
    {
        for (int i = 1; i < WebpSizes.Length; i++)
            if (q <= WebpSizes[i].q) { var (q0, r0) = WebpSizes[i - 1]; var (q1, r1) = WebpSizes[i]; return r0 + (r1 - r0) * (q - q0) / (q1 - q0); }
        return WebpSizes[^1].ratio;
    }

    // thumbnails made a second, whole drive with every lane: pictures from the thumbnail pass's WIC lanes, videos from its
    // FFmpeg runs (SSD D: 25/s, hard drive E: 14/s, 2026-12-11), PDFs and the rest a guess; plus ~5 ms each to write WebP
    private static double SecondsEach(bool hardDrive, double pictures, double videos) =>
        pictures / (hardDrive ? 30 : 150) + videos / (hardDrive ? 15 : 25) + (1 - pictures - videos) / 20 + .005;

    private static string Duration(double secs) =>
        secs < 60 ? "< 1 min" : secs < 3600 ? $"{secs / 60:F0} min" : $"{(int)(secs / 3600)} h {(int)(secs % 3600 / 60):00} min";

    private void ShowWebp(List<DriveRow> drives)
    {
        if (WebpGrid == null || !_sizesReady) return;
        var ix = AppSettings.Current.Index; int q = (int)WebpSlider.Value;
        var (atDrive, atDone, atTotal) = App.ThumbPass.Compacting;
        var mix = App.ThumbPass.DriveMix; var progress = App.ThumbPass.DriveProgress();
        static string F(double b) => Core.Search.SizeRange.Format((long)b);
        double nowAll = 0, afterAll = 0, timeAll = 0; long countAll = 0;
        var rows = new List<WebpRow>();
        foreach (var d in drives.Where(d => d.Online))
        {
            var (count, bytes) = _thumbStats.GetValueOrDefault(d.Prefix[..2].ToUpperInvariant());
            if (count == 0) continue;
            bool done = ix.WebpDrives.TryGetValue(d.Prefix, out int q0);
            double after = bytes * WebpRatio(q) / (done ? WebpRatio(q0) : 1);
            char letter = d.Prefix[0];
            int files = Math.Max(1, progress.FirstOrDefault(p => p.drive == letter).total);
            var (pics, vids) = mix.GetValueOrDefault(letter);
            double secs = count * SecondsEach(Core.Indexing.ContentIndexer.DriveOf(d.Prefix).oneAtATime, (double)pics / files, (double)vids / files);
            int queued = ix.CompactDrives.FindIndex(x => x.Equals(d.Prefix, StringComparison.OrdinalIgnoreCase));
            string savedAs = queued == 0 && atDrive == ix.CompactDrives[0] && atTotal > 0 ? $"compacting {atDone * 100 / atTotal}%"
                : queued == 0 ? "compacting" : queued > 0 ? "waiting to compact" : done ? $"WebP {q0}" : "JPEG / PNG";
            rows.Add(new WebpRow(d.Prefix, d.Drive, d.Kind, count.ToString("N0"), F(bytes), "≈ " + F(after),
                after < bytes ? F(bytes - after) : "—", "≈ " + Duration(secs), savedAs));
            nowAll += bytes; afterAll += after; timeAll += secs; countAll += count;
        }
        var keep = WebpGrid.SelectedItems.Cast<WebpRow>().Select(r => r.Root).ToHashSet();
        WebpGrid.ItemsSource = rows;
        foreach (var r in rows.Where(r => keep.Contains(r.Root))) WebpGrid.SelectedItems.Add(r);
        WebpTotal.Text = $"All drives: {countAll:N0} thumbnails, {F(nowAll)} → ≈ {F(afterAll)}, ≈ {Duration(timeAll)} in the background " +
                         "(hard drives wait while contents are indexed). Times are rough: they depend on how big the pictures and videos are.";
        StopCompactBtn.IsEnabled = ix.CompactDrives.Count > 0;
        if (_compacting && ix.CompactDrives.Count == 0) RefreshSizes();   // a job just ended: show the drives' new sizes
        _compacting = ix.CompactDrives.Count > 0;
    }

    private void Webp_Changed(object? sender, RoutedPropertyChangedEventArgs<double>? e)
    {
        if (WebpNote == null) return;   // the slider fires while the page is still being built
        int q = (int)WebpSlider.Value;
        WebpText.Text = q.ToString();
        WebpNote.Text = $"WebP {q} takes about {WebpRatio(q) * 100:F0}% of the space today's thumbnails take (sample of 360 from your drives). " +
                        "For reference, WebP 80 measured sharper than JPEG 85 at 61%; lower is smaller but softer, and past 90 it grows bigger than today. " +
                        "A WebP thumbnail takes about 2.5 ms to show the first time instead of about 0.3 ms, then comes from memory like now.";
        if (DrivesGrid.ItemsSource is List<DriveRow> rows) ShowWebp(rows);
    }

    private void Compact_Click(object sender, RoutedEventArgs e)
    {
        var picked = (sender == CompactAllBtn ? WebpGrid.Items.Cast<WebpRow>() : WebpGrid.SelectedItems.Cast<WebpRow>()).Select(r => r.Root).ToList();
        if (picked.Count == 0) { WebpTotal.Text = "Select one or more drives in the list first (Ctrl+click for several)."; return; }
        var ix = AppSettings.Current.Index;
        ix.WebpQuality = (int)WebpSlider.Value;
        // a drive already under way keeps its place (and where it got to) when it's picked again at the same quality
        bool resume = ix.CompactDrives.Count > 0 && picked.Contains(ix.CompactDrives[0], StringComparer.OrdinalIgnoreCase) && ix.CompactQuality == ix.WebpQuality;
        if (!resume) ix.CompactCursor = "";
        ix.CompactDrives = (resume ? new[] { ix.CompactDrives[0] } : []).Concat(picked).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        ix.CompactQuality = ix.WebpQuality;
        Log.Info($"Thumbnails: compacting {string.Join(", ", ix.CompactDrives)} to WebP {ix.CompactQuality}");
        AppSettings.Current.Save();
        RefreshPage();
    }

    private void StopCompact_Click(object sender, RoutedEventArgs e)
    {
        var ix = AppSettings.Current.Index;
        ix.CompactDrives = new(); ix.CompactCursor = "";   // the pass sees the empty list at its next batch
        Log.Info("Thumbnails: compacting stopped by the user");
        AppSettings.Current.Save();
        RefreshPage();
    }

    private int _refreshDue;
    // at most twice a second: a pass changes its status many times a second, and clicks got lost while the grids were remade
    private void OnStatus()
    {
        if (Interlocked.Exchange(ref _refreshDue, 1) == 0)
            Task.Delay(500).ContinueWith(_ => Dispatcher.BeginInvoke(() => { _refreshDue = 0; RefreshPage(); }));
    }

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
    private Dictionary<string, (long count, long bytes)> _thumbStats = new();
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
            Dispatcher.BeginInvoke(() => { _metaRows = rows; _thumbStats = bytes; _thumbBytes = bytes.ToDictionary(x => x.Key, x => x.Value.bytes, StringComparer.OrdinalIgnoreCase); _metaFile = metaFile; _thumbFile = thumbFile; _sizesReady = true; RefreshPage(); });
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
        ShowWebp(rows);
        if (DrivesGrid.ItemsSource is List<DriveRow> shown && shown.SequenceEqual(rows)) return;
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

    /// <summary>At once, not when the page is left like the rest: it stops or starts a pass that can take hours.</summary>
    private void PictureText_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.Index.PictureText = PictureTextOn.IsChecked == true;
        AppSettings.Current.Save();
    }

    private void PausePass_Click(object sender, RoutedEventArgs e) =>
        App.SetPassPaused(sender == PauseThumbs, ((CheckBox)sender).IsChecked == true);

    private void RebuildDrive_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { Online: true } r || sender is not Button { Tag: string what }) return;
        Log.Info($"Index & database: rebuilding {what} of {r.Drive}");
        if (what != "content" && AppSettings.Current.Index.WebpDrives.Remove(r.Prefix)) AppSettings.Current.Save();   // remade as JPEG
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
        if (r.Online && !off.Contains(key)) off.Add(key);
        AppSettings.Current.Index.WebpDrives.Remove(r.Prefix);
        AppSettings.Current.Save();
        Task.Run(async () =>
        {
            if (r.Online) await App.Index.ResyncDrivesAsync();   // sets its file list aside first, as for an unplugged drive
            await App.Index.ForgetDriveAsync(key, keepRecord: r.Online);
            if (!r.Online) { off.Remove(key); AppSettings.Current.Save(); }
            App.Db.RemovePrefix(r.Prefix); App.Thumbs.Remove(r.Prefix); App.OcrText.Remove(r.Prefix); App.Imaging.ClearMemory();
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
        })).Concat(Core.Shell.WpdService.KeptPhones().Select(p =>
            // a phone's file list (WpdService): read whenever it's plugged in and unlocked; its files' contents aren't indexed
            new DriveRow("Phone", p.Name, "Phone", Core.Shell.WpdService.IsIndexing && p.Connected ? "reading…" : $"{p.Files:N0} files in {p.Folders:N0} folders",
                "not indexed", "as you browse")
            {
                Online = false, Prefix = Core.Shell.WpdService.Make(p.Pnp, Core.Shell.PortableDevice.RootObjectId),
                Size = Core.Search.SizeRange.Format(Core.Shell.WpdService.KeptBytes),
                SizeTip = (p.Connected ? "Plugged in" : "Not plugged in: kept") + $" · last read {p.LastReadUtc.ToLocalTime():g}\nIts file list (device-folders.json). Thumbnails seen while browsing are in thumbs.db.",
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
        s.UseChangeJournal = UseJournal.IsChecked == true;
        if (int.TryParse(IntervalBox.Text, out int h)) s.RebuildIntervalHours = Math.Max(1, h);
        s.ContentIndexing = ContentOn.IsChecked == true;
        s.PictureText = PictureTextOn.IsChecked == true;
        if (int.TryParse(MaxMbBox.Text, out int mb)) s.ContentMaxMB = Math.Max(1, mb);
        s.ContentExtensions = Words(ContentExtBox.Text); s.MetadataIndexing = MetaOn.IsChecked == true; s.MetadataExtensions = Words(MetaExtBox.Text);
        s.ThumbnailCaching = ThumbsOn.IsChecked == true;
        App.Imaging.DiskCacheEnabled = s.ThumbnailCaching;
        s.ThumbQuality = (int)QualitySlider.Value;
        s.WebpQuality = (int)WebpSlider.Value;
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
    private void ClearThumbs_Click(object sender, RoutedEventArgs e) { AppSettings.Current.Index.WebpDrives.Clear(); Task.Run(() => { App.Thumbs.Clear(); App.Imaging.ClearMemory(); }).ContinueWith(_ => Dispatcher.BeginInvoke(RefreshPage)); }
    private void ClearContent_Click(object sender, RoutedEventArgs e)
    {
        if (!App.TestMode && MessageBox.Show("Delete all indexed file contents and metadata? They will be re-indexed in the background.", "FileHub", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;   // --click drives this in --test
        Task.Run(() => App.Content.ClearAndRebuild()).ContinueWith(_ => Dispatcher.BeginInvoke(RefreshPage));
    }
}
