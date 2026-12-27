using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Core.Search;
using FileHub.Core.Shell;
using FileHub.UI.Common;

namespace FileHub.UI.Tools;

/// <summary>
/// Browse an iPhone/iPad (or any MTP device) and import its photos and videos — through Windows' built-in portable
/// devices, no Apple software needed. Lists the whole camera roll in well under a second, copies at the cable's full
/// speed with originals kept (no HEIC conversion), and skips anything already in the destination.
/// </summary>
public sealed class ImportDeviceWindow : Window
{
    private readonly string? _deviceId;
    private readonly TextBlock _status = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ListView _list = new() { SelectionMode = SelectionMode.Extended };
    private readonly TextBox _dest = new() { Name = "DestBox", VerticalContentAlignment = VerticalAlignment.Center, MinWidth = 320 };
    private readonly Button _import = new() { Name = "ImportBtn", Content = "Import", MinWidth = 110, IsEnabled = false, Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _selectNew = new() { Content = "Select new", MinWidth = 90, Margin = new Thickness(0, 0, 6, 0), IsEnabled = false };
    private readonly Button _selectAll = new() { Content = "Select all", MinWidth = 80, Margin = new Thickness(0, 0, 6, 0), IsEnabled = false };
    private readonly ProgressBar _progress = new() { Height = 6, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };

    private readonly List<Row> _rows = new();
    private PortableDevice? _device;
    private Dispatcher? _wpd;   // WPD's async bulk-property callback is only delivered when the device's COM apartment is STA, so all device calls run on one dedicated STA thread
    private CancellationTokenSource? _cancel;
    private bool _importing;

    private Dispatcher WpdThread()
    {
        if (_wpd != null) return _wpd;
        var ready = new TaskCompletionSource<Dispatcher>();
        var t = new Thread(() => { ready.SetResult(Dispatcher.CurrentDispatcher); Dispatcher.Run(); }) { IsBackground = true, Name = "FileHub.PortableDevice" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return _wpd = ready.Task.Result;
    }
    private Task<T> OnWpd<T>(Func<T> f) => WpdThread().InvokeAsync(f).Task;
    private Task OnWpd(Action a) => WpdThread().InvokeAsync(a).Task;

    public ImportDeviceWindow(string? deviceId = null)
    {
        _deviceId = deviceId;
        Title = "Import from iPhone"; Width = 900; Height = 680; MinWidth = 560; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        FontFamily = (FontFamily)FindResource("UIFont"); FontSize = 13; UseLayoutRounding = true;

        _dest.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "iPhone");
        var grid = new GridView();
        void Col(string header, string path, double w) => grid.Columns.Add(new GridViewColumn { Header = header, DisplayMemberBinding = new Binding(path), Width = w });
        Col("Name", nameof(Row.Name), 230); Col("Taken", nameof(Row.Taken), 140); Col("Size", nameof(Row.SizeText), 90);
        Col("Folder", nameof(Row.Folder), 110); Col("", nameof(Row.Status), 150);
        _list.View = grid;

        var browse = new Button { Content = "Browse…", MinWidth = 80, Margin = new Thickness(6, 0, 0, 0) };
        browse.Click += (_, _) => { var d = new Microsoft.Win32.OpenFolderDialog { Title = "Import photos and videos into…" }; if (d.ShowDialog() == true) { _dest.Text = d.FolderName; MarkExisting(); } };
        _selectAll.Click += (_, _) => { _list.SelectAll(); _list.Focus(); };
        _selectNew.Click += (_, _) => { _list.SelectedItems.Clear(); foreach (var r in _rows.Where(r => !r.Exists)) _list.SelectedItems.Add(r); };
        _import.Click += (_, _) => { if (_importing) _cancel?.Cancel(); else _ = RunImport(); };
        _list.SelectionChanged += (_, _) => UpdateImportButton();

        var destBar = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(_import, Dock.Right); destBar.Children.Add(_import);
        DockPanel.SetDock(browse, Dock.Right); destBar.Children.Add(browse);
        destBar.Children.Add(new TextBlock { Text = "To:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        destBar.Children.Add(_dest);

        var selBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        selBar.Children.Add(_selectAll); selBar.Children.Add(_selectNew);

        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(_status, Dock.Top); root.Children.Add(_status);
        DockPanel.SetDock(selBar, Dock.Top); root.Children.Add(selBar);
        DockPanel.SetDock(destBar, Dock.Bottom); root.Children.Add(destBar);
        DockPanel.SetDock(_progress, Dock.Bottom); root.Children.Add(_progress);
        root.Children.Add(new Border { Margin = new Thickness(0, 10, 0, 0), Child = _list });
        Content = root;

        Loaded += (_, _) => { ThemeManager.ApplyToWindow(this); _ = Load(); };
        ScreenFit.Attach(this);
        Closed += (_, _) => { _cancel?.Cancel(); var d = _wpd; if (d != null) d.InvokeAsync(() => { _device?.Dispose(); d.InvokeShutdown(); }); else _device?.Dispose(); };
    }

    private async Task Load()
    {
        _status.Text = "Looking for a device…";
        try
        {
            var (dev, media) = await OnWpd(() =>
            {
                var target = _deviceId != null
                    ? PortableDevices.List().FirstOrDefault(d => d.Id == _deviceId)
                    : PortableDevices.List().FirstOrDefault(d => d.Name.Contains("iPhone", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("iPad", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("Apple", StringComparison.OrdinalIgnoreCase));
                if (target.Id == null) target = PortableDevices.Phones().FirstOrDefault();
                if (target.Id == null) return (null, new List<PortableDevice.MediaFile>());
                var d = new PortableDevice(target.Id, target.Name);
                return ((PortableDevice?)d, d.AllMedia());
            });
            if (dev == null) { _status.Text = "No iPhone or portable device is connected. Plug one in and unlock it."; return; }
            _device = dev; Title = $"Import from {dev.FriendlyName}";
            foreach (var m in media.OrderBy(m => m.RelFolder).ThenBy(m => m.Name)) _rows.Add(new Row(m));
            _list.ItemsSource = _rows;
            MarkExisting();
            _selectAll.IsEnabled = _selectNew.IsEnabled = _rows.Count > 0;
            if (_rows.Count > 0) { _list.SelectedItems.Clear(); foreach (var r in _rows.Where(r => !r.Exists)) _list.SelectedItems.Add(r); }
        }
        catch (Exception e) { _status.Text = "Couldn't read the device: " + e.Message; }
    }

    /// <summary>Marks which files are already in the destination (same name and size), so "new" means not-yet-copied.</summary>
    private void MarkExisting()
    {
        foreach (var r in _rows)
        {
            var path = Path.Combine(_dest.Text, r.File.RelFolder, r.File.Name);
            bool exists = File.Exists(path) && new FileInfo(path).Length == r.File.Size;
            r.Exists = exists;
            if (r.Status is "" or "Already imported") r.Status = exists ? "Already imported" : "";
        }
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        long total = _rows.Sum(r => r.File.Size);
        int have = _rows.Count(r => r.Exists);
        _status.Text = $"{_rows.Count:N0} photos & videos · {SizeRange.Format(total)}" + (have > 0 ? $" · {have:N0} already imported" : "");
    }

    private void UpdateImportButton()
    {
        if (_importing) return;
        int n = _list.SelectedItems.Count;
        _import.IsEnabled = n > 0;
        _import.Content = n > 0 ? $"Import {n:N0}" : "Import";
    }

    private async Task RunImport()
    {
        if (_device == null) return;
        var chosen = _list.SelectedItems.Cast<Row>().ToList();
        if (chosen.Count == 0) return;
        string destRoot = _dest.Text;
        try { Directory.CreateDirectory(destRoot); } catch (Exception e) { _status.Text = "Can't use that folder: " + e.Message; return; }

        _importing = true; _import.Content = "Cancel"; _selectAll.IsEnabled = _selectNew.IsEnabled = _dest.IsEnabled = false;
        _progress.Visibility = Visibility.Visible; _progress.Maximum = chosen.Sum(r => r.File.Size); _progress.Value = 0;
        _cancel = new CancellationTokenSource();
        var ct = _cancel.Token;
        long doneBytes = 0; int doneCount = 0, failed = 0, skipped = 0;
        var started = DateTime.UtcNow;

        await OnWpd(() =>
        {
            foreach (var r in chosen)
            {
                if (ct.IsCancellationRequested) break;
                var destPath = Path.Combine(destRoot, r.File.RelFolder, r.File.Name);
                try
                {
                    if (File.Exists(destPath) && new FileInfo(destPath).Length == r.File.Size)
                    { skipped++; Set(r, "Already there"); doneBytes += r.File.Size; Report(doneBytes, ++doneCount, chosen.Count, started); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                    Set(r, "Copying…");
                    var tmp = destPath + ".fhpart";
                    using (var fs = File.Create(tmp))
                        _device.CopyTo(r.File.Id, fs, n => { doneBytes += n; if ((doneBytes & 0x3FFFFF) < n) Report(doneBytes, doneCount, chosen.Count, started); });
                    File.Move(tmp, destPath, true);
                    File.SetLastWriteTimeUtc(destPath, r.File.ModifiedUtc == default ? DateTime.UtcNow : r.File.ModifiedUtc);
                    r.Exists = true; Set(r, "Imported"); doneCount++;
                }
                catch (Exception e) when (!ct.IsCancellationRequested) { failed++; Set(r, "Failed"); Platform.Log.Warn($"Import {r.File.Name}: {e.Message}"); }
                Report(doneBytes, doneCount, chosen.Count, started);
            }
        });

        _progress.Visibility = Visibility.Collapsed;
        _importing = false; _import.Content = "Import"; _selectAll.IsEnabled = _selectNew.IsEnabled = _dest.IsEnabled = true;
        double secs = Math.Max(0.001, (DateTime.UtcNow - started).TotalSeconds);
        _status.Text = (ct.IsCancellationRequested ? "Stopped. " : "Done. ")
            + $"Imported {doneCount - skipped:N0}" + (skipped > 0 ? $", skipped {skipped:N0} already there" : "")
            + (failed > 0 ? $", {failed:N0} failed" : "") + $" · {SizeRange.Format(doneBytes)} in {secs:0}s ({SizeRange.Format((long)(doneBytes / secs))}/s)";
        UpdateImportButton();
    }

    private void Set(Row r, string status) => Dispatcher.BeginInvoke(() => r.Status = status, DispatcherPriority.Background);
    private DateTime _lastReport;
    private void Report(long bytes, int count, int total, DateTime started)
        => Dispatcher.BeginInvoke(() =>
        {
            _progress.Value = Math.Min(bytes, _progress.Maximum);
            if ((DateTime.UtcNow - _lastReport).TotalMilliseconds < 200) return;
            _lastReport = DateTime.UtcNow;
            double secs = Math.Max(0.001, (DateTime.UtcNow - started).TotalSeconds);
            _status.Text = $"Importing {count:N0}/{total:N0} · {SizeRange.Format(bytes)} · {SizeRange.Format((long)(bytes / secs))}/s";
        }, DispatcherPriority.Background);

    private sealed class Row : INotifyPropertyChanged
    {
        public readonly PortableDevice.MediaFile File;
        public Row(PortableDevice.MediaFile f) => File = f;
        public bool Exists;
        public string Name => File.Name;
        public string Taken => File.ModifiedUtc == default ? "" : File.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        public string SizeText => SizeRange.Format(File.Size);
        public string Folder => File.RelFolder;
        private string _status = "";
        public string Status { get => _status; set { _status = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status))); } }
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
