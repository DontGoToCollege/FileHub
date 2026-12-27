using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Core.Search;
using FileHub.Core.Shell;
using FileHub.UI.Common;

namespace FileHub.UI.Tools;

/// <summary>The file work going on (copy, move, delete, unzip): one window for all of it, with each job's progress, speed, time
/// left, Pause and Cancel. FileJob.Run shows it for a job that takes over half a second; closing it leaves the work running.</summary>
public sealed class FileJobWindow : Window
{
    private sealed record Row(FileJob Job, StackPanel Panel, TextBlock Head, TextBlock Name, ProgressBar Bar, TextBlock Info, Button Pause)
    {
        public readonly Queue<(long At, long Bytes, int Items)> Past = new();   // the last few seconds, for the speed
    }

    private static FileJobWindow? _window;
    private static readonly List<Row> Rows = new();
    private readonly StackPanel _list = new() { Margin = new Thickness(16, 12, 16, 12), Width = 400 };
    private readonly DispatcherTimer _tick;

    private FileJobWindow()
    {
        Title = "File work";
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
        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Normal, (_, _) => Update(), Dispatcher);
        Closed += (_, _) => { _tick.Stop(); _list.Children.Clear(); _window = null; };
    }

    public static void Add(FileJob job)
    {
        var head = new TextBlock { Text = job.Title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = job.Title };
        var name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) };
        var bar = new ProgressBar { Height = 6, Maximum = 100, Margin = new Thickness(0, 6, 0, 0) };
        var info = new TextBlock { Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center };
        var pause = new Button { Name = "JobPause", Content = "Pause", Padding = new Thickness(12, 3, 12, 3), MinWidth = 76 };
        var cancel = new Button { Name = "JobCancel", Content = "Cancel", Padding = new Thickness(12, 3, 12, 3), MinWidth = 76, Margin = new Thickness(8, 0, 0, 0) };
        pause.Click += (_, _) => { job.Pause(!job.Paused); _window?.Update(); };
        cancel.Click += (_, _) => { job.Cancel(); cancel.IsEnabled = pause.IsEnabled = false; };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { pause, cancel } };
        DockPanel.SetDock(buttons, Dock.Right);
        var foot = new DockPanel { Margin = new Thickness(0, 8, 0, 0), Children = { buttons, info } };
        Rows.Add(new(job, new StackPanel { Margin = new Thickness(0, 4, 0, 10), Children = { head, name, bar, foot } }, head, name, bar, info, pause));
        bool fresh = _window == null;
        _window ??= new FileJobWindow();
        foreach (var r in Rows) if (r.Panel.Parent == null) _window._list.Children.Add(r.Panel);   // also those whose window was closed
        _window.Update();
        if (!fresh) return;
        if (App.TestMode) App.Present(_window); else _window.Show();
    }

    public static void Remove(FileJob job)
    {
        int i = Rows.FindIndex(r => r.Job == job);
        if (i < 0) return;
        _window?._list.Children.Remove(Rows[i].Panel);
        Rows.RemoveAt(i);
        if (Rows.Count == 0) _window?.Close();
    }

    private void Update()
    {
        foreach (var r in Rows)
        {
            var j = r.Job;
            // finished, but its caller still waits under a newer job
            r.Panel.Visibility = j.Finished ? Visibility.Collapsed : Visibility.Visible;
            long now = Stopwatch.GetTimestamp(), done = j.DoneBytes;
            int items = j.DoneItems;
            if (j.Paused) r.Past.Clear();
            r.Past.Enqueue((now, done, items));
            while (r.Past.Count > 20) r.Past.Dequeue();
            var first = r.Past.Peek();
            double secs = Stopwatch.GetElapsedTime(first.At, now).TotalSeconds;
            double part = j.TotalBytes > 0 ? (double)done / j.TotalBytes : j.TotalItems > 0 ? (double)items / j.TotalItems : 0;
            r.Bar.IsIndeterminate = j.TotalBytes == 0 && j.TotalItems == 0;
            r.Bar.Value = Math.Clamp(part, 0, 1) * 100;
            r.Name.Text = j.Current is { } c ? Path.GetFileName(c) : "Looking at what there is to do…";
            r.Name.ToolTip = j.Current;
            r.Pause.Content = j.Paused ? "Resume" : "Pause";
            var says = new List<string>();
            if (j.TotalItems > 0) says.Add($"{Math.Min(items, j.TotalItems):N0} of {j.TotalItems:N0}");
            if (j.Token.IsCancellationRequested) says.Add("stopping…");
            else if (j.Paused) says.Add("paused");
            else if (secs >= 1)
            {
                double bytes = (done - first.Bytes) / secs, count = (items - first.Items) / secs;
                if (bytes > 0) says.Add(SizeRange.Format((long)bytes) + "/s");
                double left = bytes > 0 && j.TotalBytes > 0 ? (j.TotalBytes - done) / bytes : count > 0 && j.TotalItems > 0 ? (j.TotalItems - items) / count : -1;
                if (left >= 0) says.Add(TimeLeft(left));
            }
            r.Info.Text = string.Join(" · ", says);
        }
    }

    internal static string TimeLeft(double seconds) => seconds < 1.5 ? "almost done" : seconds < 90 ? $"{Math.Ceiling(seconds):0} s left" : seconds < 5400 ? $"{Math.Ceiling(seconds / 60):0} min left" : $"{seconds / 3600:0.0} h left";
}
