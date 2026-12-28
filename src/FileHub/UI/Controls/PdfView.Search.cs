using FileHub.UI.Common;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Core.Pdf;

namespace FileHub.UI.Controls;

/// <summary>Find in the PDF viewer: the bar, the hits streaming in from the current page on, stepping through them and
/// their marks on the pages.</summary>
public sealed partial class PdfView
{
    private readonly TextBox _findBox = new() { Name = "PdfFindBox", Width = 180, MaxLength = PdfText.MaxQuery, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _findCount = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 6, 0), MinWidth = 76 };
    private readonly Border _findBar = new() { Visibility = Visibility.Collapsed };
    private DispatcherTimer? _findPause;
    private readonly SortedDictionary<int, PdfMatch[]> _hits = new();
    private int _findId, _hitCount, _searched;
    private bool _findDone;
    private string _findText = "";
    private (int Page, int Index)? _hit;          // the current hit
    private int _hitsBefore;                      // hits on pages before the current one's
    private readonly Stopwatch _findClock = new();
    private long _firstHitMs = -1, _findMs = -1;

    private static readonly Brush HitBrush = Frozen(0x70, 0xFF, 0xD5, 0x00), CurrentHitBrush = Frozen(0x8C, 0xFF, 0x78, 0x00);

    private void BuildFindBar()
    {
        var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(4, 0, 4, 4) };
        Button Tool(string name, string glyph, string tip, string says, Action click)
        {
            var b = new Button { Name = name, Content = glyph, ToolTip = tip, Focusable = false };
            b.SetResourceReference(StyleProperty, "IconButton");
            AutomationProperties.SetName(b, says);
            Common.KeyDispatcher.SetTipKey(b, name == "PdfFindPrev" ? "=Shift+F3" : name == "PdfFindNext" ? "=F3" : "=Esc");
            b.Click += (_, _) => click();
            row.Children.Add(b);
            return b;
        }
        AutomationProperties.SetName(_findBox, "Find in this PDF");
        row.Children.Add(_findBox);
        row.Children.Add(_findCount);
        Tool("PdfFindPrev", "\uE70E", "Previous (Shift+Enter)", "Previous result", () => Step(-1));
        Tool("PdfFindNext", "\uE70D", "Next (Enter)", "Next result", () => Step(1));
        Tool("PdfFindClose", "\uE8BB", "Close (Esc)", "Close find", CloseFind);
        _findBar.Child = row;
        _findBar.SetResourceReference(Border.BackgroundProperty, "CardBackgroundBrush");
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(_findBar, true);
        _findBox.TextChanged += (_, _) =>
        {
            if (_findPause == null)
            {
                _findPause = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };   // a fast typist starts one search, not five
                _findPause.Tick += (_, _) => StartFind();
            }
            _findPause.Stop(); _findPause.Start();
        };
        _findBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (_findPause is { IsEnabled: true } || _findBox.Text != _findText) StartFind();
                else Step(KeyInput.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
            }
            else if (e.Key == Key.Escape) { e.Handled = true; CloseFind(); }
            else if (e.Key == Key.F3) { e.Handled = true; Step(KeyInput.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1); }
        };
    }

    /// <summary>There are pages to search (not while opening, locked or broken: Ctrl+F then keeps its usual meaning).</summary>
    public bool CanFind => _layout != null;

    public void OpenFind()
    {
        if (_layout == null) return;
        bool was = _findBar.Visibility == Visibility.Visible;
        _findBar.Visibility = Visibility.Visible;
        if (!App.TestMode) { _findBox.Focus(); _findBox.SelectAll(); }   // focusing could pull a test window forward
        if (!was && _findBox.Text.Length > 0) StartFind();
    }

    private bool IsFinding => _findBar.Visibility == Visibility.Visible;

    private void CloseFind()
    {
        if (!IsFinding) return;
        _findBar.Visibility = Visibility.Collapsed;
        _client?.StopFind();
        ForgetHits();
        _surface.InvalidateVisual();
        KeysBack?.Invoke();
    }

    private void ForgetHits()
    {
        _findPause?.Stop();
        _findId++;
        _hits.Clear();
        _hit = null; _hitCount = _searched = _hitsBefore = 0; _findDone = false; _findText = "";
        _findCount.Text = "";
    }

    /// <summary>A new search (the one under way is dropped), from the page in view on.</summary>
    private void StartFind()
    {
        ForgetHits();
        _surface.InvalidateVisual();
        if (_client == null || _layout == null) return;
        _findText = _findBox.Text;
        _findClock.Restart(); _firstHitMs = _findMs = -1;
        if (string.IsNullOrWhiteSpace(_findText)) { _client.StopFind(); return; }
        _client.Find(_findId, _findText, _layout.Current(_y, ViewH));
        ShowCount();
    }

    private void HitsFound(int id, int page, PdfMatch[] matches, int searched, bool end)
    {
        if (id != _findId || _layout == null || page >= _layout.Count) return;
        _searched = searched; _findDone = end;
        if (end) _findMs = _findClock.ElapsedMilliseconds;
        if (matches.Length > 0)
        {
            _hits[page] = matches;
            _hitCount += matches.Length;
            if (_hit is not { } current)
            {
                _firstHitMs = _findClock.ElapsedMilliseconds;
                _hit = (page, 0);
                _hitsBefore = 0;
                ShowHit();
            }
            else if (page < current.Page) _hitsBefore += matches.Length;
            _surface.InvalidateVisual();
        }
        ShowCount();
    }

    private void Step(int dir)
    {
        if (_hit is not { } h || _hits.Count == 0) return;
        int page = h.Page, index = h.Index + dir;
        if (index < 0 || index >= _hits[page].Length)
        {
            var pages = _hits.Keys.ToList();
            page = pages[(pages.IndexOf(page) + dir + pages.Count) % pages.Count];
            index = dir > 0 ? 0 : _hits[page].Length - 1;
        }
        _hit = (page, index);
        _hitsBefore = _hits.TakeWhile(p => p.Key < page).Sum(p => p.Value.Length);
        ShowHit();
        ShowCount();
        _surface.InvalidateVisual();
    }

    /// <summary>Scrolls the current hit into view, if it isn't there.</summary>
    private void ShowHit()
    {
        if (_hit is not { } h || _layout == null) return;
        var areas = _hits[h.Page][h.Index].Areas;
        if (areas.Length == 0) { GoToPage(h.Page); return; }
        var at = _layout.Place(h.Page, areas[0], _sizes![h.Page], _rotate);
        double x = _x, y = _y;
        if (at.Top < _y || at.Bottom > _y + ViewH) y = at.Top - ViewH / 3;
        if (at.Left < _x || at.Right > _x + ViewW) x = at.Left - ViewW / 4;
        ScrollTo(x, y);
    }

    private void ShowCount()
    {
        string total = _hitCount >= PdfText.MaxMatches ? $"{_hitCount:N0}+" : $"{_hitCount:N0}";
        _findCount.Text = _hit is { } h ? $"{_hitsBefore + h.Index + 1:N0} of {total}{(_findDone ? "" : "…")}" : _findDone ? "No results" : "Searching…";
        _findCount.ToolTip = _findDone || _sizes == null ? null : $"Searched {_searched:N0} of {_sizes.Length:N0} pages";
    }

    private void PaintHits(int page, Action<Brush, IEnumerable<Rect>> fill)
    {
        if (!_hits.TryGetValue(page, out var matches)) return;
        int current = _hit is { } h && h.Page == page ? h.Index : -1;
        fill(HitBrush, matches.Where((_, i) => i != current).SelectMany(m => m.Areas));
        if (current >= 0) fill(CurrentHitBrush, matches[current].Areas);
    }
}
