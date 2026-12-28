using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FileHub.UI.Common;

namespace FileHub.UI.Tools;

/// <summary>MD5, SHA-1 and SHA-256 of one or more files (one read each), a box to check them against a pasted checksum,
/// and, for two files, whether their contents are the same.</summary>
public sealed class ChecksumWindow : Window
{
    private static readonly string[] Algorithms = { "MD5", "SHA-1", "SHA-256" };
    private readonly List<string> _paths;
    private readonly List<TextBox[]> _boxes = new();
    private readonly List<TextBlock> _progress = new();
    private readonly string?[][] _hashes;
    private readonly TextBox _check = new();
    private readonly TextBlock _verdict = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly CancellationTokenSource _cts = new();

    public ChecksumWindow(IReadOnlyList<string> paths)
    {
        _paths = paths.Where(File.Exists).Take(20).ToList();
        _hashes = _paths.Select(_ => new string?[3]).ToArray();
        Title = _paths.Count == 2 ? "Checksums and compare" : "Checksums"; Width = 720; SizeToContent = SizeToContent.Height; MaxHeight = 900;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        FontFamily = (FontFamily)FindResource("UIFont"); FontSize = 13; UseLayoutRounding = true;

        var list = new StackPanel();
        foreach (var p in _paths)
        {
            var block = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
            var head = new DockPanel();
            var prog = new TextBlock { Opacity = 0.65, Margin = new Thickness(12, 0, 0, 0) };
            DockPanel.SetDock(prog, Dock.Right); head.Children.Add(prog);
            head.Children.Add(new TextBlock { Text = Path.GetFileName(p), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = p });
            block.Children.Add(head);
            var boxes = new TextBox[3];
            for (int a = 0; a < 3; a++)
            {
                var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
                var label = new TextBlock { Text = Algorithms[a], Width = 70, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.75 };
                DockPanel.SetDock(label, Dock.Left); row.Children.Add(label);
                var box = boxes[a] = new TextBox { IsReadOnly = true, FontFamily = new FontFamily("Consolas"), Text = "…" };
                var copy = new Button { Content = "Copy", Margin = new Thickness(6, 0, 0, 0), MinWidth = 60 };
                copy.Click += (_, _) => { if (box.Text.Length > 1) Core.Shell.FileOperations.CopyText(box.Text); };
                DockPanel.SetDock(copy, Dock.Right); row.Children.Add(copy);
                row.Children.Add(box);
                block.Children.Add(row);
            }
            _boxes.Add(boxes); _progress.Add(prog);
            list.Children.Add(block);
        }
        if (_paths.Count == 0) list.Children.Add(new TextBlock { Text = "No files to check (folders have no checksum)." });

        var checkPanel = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        checkPanel.Children.Add(new TextBlock { Text = "Check against a checksum (paste it here)", Margin = new Thickness(0, 0, 0, 4) });
        _check.FontFamily = new FontFamily("Consolas");
        checkPanel.Children.Add(_check);
        checkPanel.Children.Add(_verdict);
        _check.TextChanged += (_, _) => UpdateVerdict();

        var close = new Button { Content = "Close", IsCancel = true, MinWidth = 90, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        close.Click += (_, _) => Close();   // IsCancel closes only a modal window by itself
        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 620 });
        root.Children.Add(checkPanel);
        root.Children.Add(close);
        Content = root;

        Loaded += (_, _) => { ThemeManager.ApplyToWindow(this); _ = RunAsync(); };
        ScreenFit.Attach(this);
        Closed += (_, _) => _cts.Cancel();
    }

    private async Task RunAsync()
    {
        for (int i = 0; i < _paths.Count; i++)
        {
            int k = i;
            var progress = new Progress<double>(f => _progress[k].Text = $"{f:P0}");
            try
            {
                var h = await Task.Run(() => Hash(_paths[k], progress, _cts.Token));
                for (int a = 0; a < 3; a++) { _hashes[k][a] = h[a]; _boxes[k][a].Text = h[a]; }
                _progress[k].Text = Core.Search.SizeRange.Format(new FileInfo(_paths[k]).Length);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { _progress[k].Text = "Can't read: " + e.Message; foreach (var b in _boxes[k]) b.Text = ""; }
            UpdateVerdict();
        }
    }

    /// <summary>The three checksums, lowercase hex, from one pass over the file.</summary>
    public static string[] Hash(string path, IProgress<double>? progress, CancellationToken ct)
    {
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
        var buf = new byte[1 << 20];
        long done = 0, total = Math.Max(1, fs.Length);
        int n, step = 0;
        while ((n = fs.Read(buf, 0, buf.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            var span = buf.AsSpan(0, n);
            md5.AppendData(span); sha1.AppendData(span); sha256.AppendData(span);
            done += n;
            if ((++step & 15) == 0) progress?.Report((double)done / total);
        }
        return new[] { md5, sha1, sha256 }.Select(h => Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant()).ToArray();
    }

    private void UpdateVerdict()
    {
        string want = new string(_check.Text.Where(Uri.IsHexDigit).ToArray()).ToLowerInvariant();
        foreach (var row in _boxes) foreach (var b in row) b.ClearValue(BackgroundProperty);
        var lines = new List<string>();
        if (want.Length > 0)
        {
            bool found = false;
            for (int i = 0; i < _paths.Count; i++)
                for (int a = 0; a < 3; a++)
                    if (_hashes[i][a] == want)
                    {
                        found = true;
                        _boxes[i][a].Background = new SolidColorBrush(Color.FromArgb(70, 48, 164, 108));
                        lines.Add($"✔ Matches the {Algorithms[a]} of {Path.GetFileName(_paths[i])}.");
                    }
            if (!found) lines.Add(_hashes.All(h => h[2] != null) ? "✘ No file here has that checksum." : "Still working…");
        }
        if (_paths.Count == 2 && _hashes[0][2] != null && _hashes[1][2] != null)
            lines.Add(_hashes[0][2] == _hashes[1][2] ? "The two files have the same contents." : "The two files' contents are different.");
        _verdict.Text = string.Join("\n", lines);
    }
}
