using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using FileHub.Platform;
using FileHub.UI.Common;

namespace FileHub.UI.Controls;

/// <summary>The quick preview (Space): a large card over an Explorer pane showing the selected file, or two side by side.
/// The pane decides what it shows (ExplorerPane.QuickPreview); a click beside the card closes it.</summary>
public sealed class QuickPreview : Grid
{
    private readonly Grid _slots = new();
    private readonly List<QuickPreviewCard> _cards = new();
    private long _openMs = -1;

    public bool IsOpen { get; private set; }
    /// <summary>A click beside the card, or its ✕.</summary>
    public event Action? CloseRequested;
    /// <summary>A viewer's own button or menu: next, prev, full, fullscreen, showinfolder, openwith, properties, back.</summary>
    public event Action<string, FileItem>? Command;
    /// <summary>The next (+1) or previous (-1) file, for the edge arrows and reading ahead.</summary>
    public Func<int, FileItem?>? Neighbor;

    public QuickPreview()
    {
        Visibility = Visibility.Collapsed;
        SetResourceReference(BackgroundProperty, "ShadowBrush");
        foreach (var share in new[] { 1.0, 12, 1 })
        {
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(share, GridUnitType.Star) });
        }
        var close = new Button { Name = "QuickPreviewClose", Content = "\uE711", ToolTip = "Close (Esc)", Focusable = false, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8) };
        Common.KeyDispatcher.SetTipKey(close, Common.KeyDispatcher.None);
        close.SetResourceReference(StyleProperty, "IconButton");
        AutomationProperties.SetName(close, "Close the preview");
        close.Click += (_, _) => CloseRequested?.Invoke();
        var card = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = new Grid { Children = { _slots, close } } };
        card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        AutomationProperties.SetName(this, "Quick preview");
        SetColumn(card, 1); SetRow(card, 1);
        Children.Add(card);
        MouseDown += (_, e) => { e.Handled = true; if (e.OriginalSource == this) CloseRequested?.Invoke(); };
    }

    /// <summary>Shows one file, or two side by side; opens the card if it isn't open yet.</summary>
    public void Show(IReadOnlyList<FileItem> items)
    {
        var clock = Stopwatch.StartNew();
        bool opening = !IsOpen;
        IsOpen = true;
        Visibility = Visibility.Visible;
        while (_cards.Count < items.Count) AddCard();
        for (int i = 0; i < _cards.Count; i++)
        {
            bool used = i < items.Count;
            _cards[i].Visibility = used ? Visibility.Visible : Visibility.Collapsed;
            _slots.ColumnDefinitions[i].Width = new GridLength(used ? 1 : 0, GridUnitType.Star);
            if (used) _cards[i].Show(items[i]); else if (_cards[i].Item != null) _cards[i].Clear();
        }
        if (!opening) return;
        Dispatcher.BeginInvoke(() =>   // once it's drawn
        {
            _openMs = clock.ElapsedMilliseconds;
            if (_openMs > 100) Log.Info($"Slow quick preview: {_openMs} ms for {items[0].Name}");
        }, DispatcherPriority.Loaded);
    }

    private void AddCard()
    {
        var c = new QuickPreviewCard(second: _cards.Count > 0) { Margin = new Thickness(_cards.Count > 0 ? 8 : 0, 0, 0, 0) };
        void Do(string cmd) { if (c.Item is { } item) Command?.Invoke(cmd, item); }
        c.Media.VideoMessage += a => { if (a.Length > 0) Do(a[0]); };
        c.Media.ExpandRequested += () => Do("full");
        c.Media.ShowInFolderRequested += _ => Do("showinfolder");
        c.Media.Neighbor = dir => Neighbor?.Invoke(dir);
        _slots.ColumnDefinitions.Add(new ColumnDefinition());
        SetColumn(c, _cards.Count);
        _cards.Add(c);
        _slots.Children.Add(c);
    }

    /// <summary>The viewers of the cards in use.</summary>
    internal IEnumerable<MediaPane> Viewers => _cards.Where(c => c.Item != null).Select(c => c.Media);

    /// <summary>Nothing is selected any more: is that because the file has gone?</summary>
    public void CheckGone() { foreach (var c in _cards) c.CheckGone(300); }

    /// <summary>A key that scrolls a PDF (PdfView.RunKey's ids), while the card has the keys.</summary>
    public bool Scroll(string id) => IsKeyboardFocusWithin && _cards.Any(c => c.Media.IsKeyboardFocusWithin && c.Media.PdfKey(id));

    public void Close()
    {
        IsOpen = false;
        Visibility = Visibility.Collapsed;
        foreach (var c in _cards) if (c.Item != null) c.Clear();
    }

    /// <summary>For --viewer-state.</summary>
    public Dictionary<string, object?> Info() => new() { ["open"] = IsOpen, ["openMs"] = _openMs, ["cards"] = _cards.Where(c => c.Item != null).Select(c => c.Info()).ToList() };
}
