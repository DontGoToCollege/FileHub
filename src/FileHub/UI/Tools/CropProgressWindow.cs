using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Core.Shell;
using FileHub.UI.Common;

namespace FileHub.UI.Tools;

/// <summary>The videos being cropped: a small window of its own (the rest of FileHub stays usable) with each one's
/// progress and Cancel. It closes when the last one ends; closing it leaves the work running.</summary>
public sealed class CropProgressWindow : Window
{
    private static CropProgressWindow? _window;
    private static readonly List<(VideoCropJob job, StackPanel row, TextBlock text, ProgressBar bar)> Rows = new();
    private readonly StackPanel _list = new() { Margin = new Thickness(16, 12, 16, 12), Width = 340 };
    private readonly DispatcherTimer _tick;

    private CropProgressWindow()
    {
        Title = "Cropping videos";
        Content = _list;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowActivated = false;   // never takes what's being typed
        FontFamily = (FontFamily)Application.Current.FindResource("UIFont");
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        Loaded += (_, _) => ThemeManager.ApplyToWindow(this);
        ScreenFit.Attach(this);
        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => Update(), Dispatcher);
        Closed += (_, _) => { _tick.Stop(); _window = null; };
    }

    public static void Add(VideoCropJob job)
    {
        _window ??= new CropProgressWindow();
        var text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        var bar = new ProgressBar { Height = 6, Maximum = 100, Margin = new Thickness(0, 6, 0, 0) };
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(12, 3, 12, 3), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        cancel.Click += (_, _) => job.Cancel();
        var row = new StackPanel { Margin = new Thickness(0, 4, 0, 8), Children = { text, bar, cancel } };
        Rows.Add((job, row, text, bar));
        _window._list.Children.Add(row);
        _window.Update();
        _window.Show();
    }

    public static void Remove(VideoCropJob job)
    {
        int i = Rows.FindIndex(r => r.job == job);
        if (i < 0) return;
        _window?._list.Children.Remove(Rows[i].row);
        Rows.RemoveAt(i);
        if (Rows.Count == 0) _window?.Close();
    }

    internal static void CancelFirst() { if (Rows.Count > 0) Rows[0].job.Cancel(); }

    /// <summary>For --viewer-state.</summary>
    internal static object Info() => Rows.Select(r => $"{Path.GetFileName(r.job.Path)} {r.job.Percent:0}% {r.job.Status}").ToList();

    private void Update()
    {
        foreach (var (job, _, text, bar) in Rows)
        {
            text.Text = $"{Path.GetFileName(job.Path)} · {(job.Status == "Cropping…" ? $"{job.Percent:0}%" : job.Status)}";
            text.ToolTip = job.Path;
            bar.Value = job.Percent;
        }
    }
}
