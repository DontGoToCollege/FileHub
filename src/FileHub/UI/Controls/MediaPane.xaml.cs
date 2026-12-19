using FileHub.Platform;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FileHub.Core.Search;
using FileHub.Core.Shell;
using FileHub.UI.Common;

namespace FileHub.UI.Controls;

/// <summary>Where an Explorer pane's media pane is: hidden, beside the list, filling the pane, or the whole screen.</summary>
public enum ViewerState { Closed, Split, Full, Fullscreen }

public partial class MediaPane : UserControl
{
    private FileItem? _current;
    private int _version;

    public event Action? BackRequested, ExpandRequested;

    public MediaPane()
    {
        InitializeComponent();
        // a click anywhere on it gives it the keys (handled clicks too: buttons handle theirs)
        AddHandler(MouseDownEvent, new MouseButtonEventHandler((_, _) => { if (!IsKeyboardFocusWithin) Focus(); }), true);
    }

    /// <summary>Shows the header button that fits the state: Back in Full window, Expand in Split.</summary>
    public void SetState(ViewerState s)
    {
        BackToFiles.Visibility = s == ViewerState.Full ? Visibility.Visible : Visibility.Collapsed;
        ExpandBtn.Visibility = s == ViewerState.Split ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BackToFiles_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke();
    private void ExpandBtn_Click(object sender, RoutedEventArgs e) => ExpandRequested?.Invoke();

    public void Show(FileItem? item)
    {
        _current = item;
        int v = ++_version;
        if (item == null || item.IsVirtual)
        {
            Placeholder.Visibility = Visibility.Visible; Body.Visibility = Visibility.Collapsed;
            return;
        }
        Placeholder.Visibility = Visibility.Collapsed; Body.Visibility = Visibility.Visible;
        NameText.Text = item.Name;
        TypeText.Text = item.IsDirectory ? "File folder" : $"{item.TypeName} · {item.SizeText}";
        TextPreview.Visibility = Visibility.Collapsed;
        Thumb.Source = null;

        var props = new List<KeyValuePair<string, string>>
        {
            new("Location", item.Location),
            new("Modified", item.ModifiedText),
            new("Created", item.CreatedText),
        };
        if (!item.IsDirectory) props.Add(new("Size", $"{item.SizeText} ({item.Size:N0} bytes)"));
        if (item.AttributesText.Length > 0) props.Add(new("Attributes", item.AttributesText));
        Props.ItemsSource = props;

        string path = item.FullPath; bool dir = item.IsDirectory; long mod = item.ModifiedUtc.Ticks; string ext = item.Extension;
        Task.Run(() =>
        {
            var img = App.Imaging.GetImage(path, dir, 256, true, mod);
            Dictionary<string, string>? extra = null;
            string? text = null;
            bool asleep = DriveState.IsAsleep(path);   // a sleeping drive: what the index knows, nothing read from the disk
            if (!dir)
            {
                try
                {
                    var json = App.Db.GetPropsJson(path);
                    extra = json != null ? JsonSerializer.Deserialize<Dictionary<string, string>>(json) : asleep ? null : PropertyReader.Read(path);
                }
                catch { }
                if (!asleep && FileTypes.IsIn("code", ext) || FileTypes.IsIn("document", ext) && ext is "txt" or "md" or "csv" or "log")
                {
                    try
                    {
                        if (new FileInfo(path).Length < 512 * 1024)
                        {
                            var raw = File.ReadAllText(path);
                            text = raw.Length > 4000 ? raw[..4000] + "…" : raw;
                            if (text.Contains('\0')) text = null;
                        }
                    }
                    catch { }
                }
            }
            Dispatcher.BeginInvoke(() =>
            {
                if (v != _version) return;
                Thumb.Source = img;
                if (extra != null && extra.Count > 0)
                {
                    var merged = props.ToList();
                    foreach (var kv in extra) if (kv.Key is not ("Width" or "Height" or "FrameWidth" or "FrameHeight")) merged.Add(new(kv.Key, kv.Value));
                    Props.ItemsSource = merged;
                }
                if (text != null) { TextPreview.Text = text; TextPreview.Visibility = Visibility.Visible; }
            });
        });
    }
}
