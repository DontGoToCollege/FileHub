using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace FileHub.UI.Common;

/// <summary>The badges, drawn over the window's content in the theme's accent colour.</summary>
public static partial class KeyTips
{
    private sealed class Badges : Adorner
    {
        private readonly List<Target> _targets;
        private readonly string[] _codes;
        private readonly bool[] _own;
        public string Typed { get; private set; } = "";

        public Badges(FrameworkElement root, List<Target> targets, string[] codes, bool[] own) : base(root)
        {
            IsHitTestVisible = false;
            _targets = targets; _codes = codes; _own = own;
        }

        public void Type(string typed) { Typed = typed; InvalidateVisual(); }

        protected override void OnRender(DrawingContext dc)
        {
            var fill = TryFindResource("AccentBrush") as Brush ?? Brushes.Gold;
            var ink = TryFindResource("AccentTextBrush") as Brush ?? Brushes.Black;
            var edge = new Pen(ink, 1);
            var dim = ink.Clone(); dim.Opacity = 0.45;
            var face = new Typeface(TryFindResource("UIFont") as FontFamily ?? new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip, width = AdornedElement.RenderSize.Width, height = AdornedElement.RenderSize.Height;
            var placed = new List<Rect>();
            for (int i = 0; i < _codes.Length; i++)
            {
                if (_codes[i].Length == 0 || _targets[i].Area.IsEmpty || Typed.Length > 0 && (_own[i] || !_codes[i].StartsWith(Typed, StringComparison.Ordinal))) continue;
                var text = new FormattedText(_own[i] ? FileHub.Core.Keys.AreaKeys.Pretty(_codes[i]) : _codes[i], CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 11, ink, dpi);
                if (Typed.Length > 0) text.SetForegroundBrush(dim, 0, Typed.Length);
                double w = Math.Max(16, text.Width + 8), h = text.Height + 1;
                var area = _targets[i].Area;
                // under a small button's middle, at the start of a wide one, hanging a little below so its text stays
                // readable; inside the window, beside a badge already there
                double x = area.Width <= 48 ? area.X + (area.Width - w) / 2 : area.X + 2, y = area.Bottom - h + 4;
                var badge = new Rect(Math.Clamp(x, 0, Math.Max(0, width - w)), Math.Clamp(y, 0, Math.Max(0, height - h)), w, h);
                foreach (var other in placed)
                    if (badge.IntersectsWith(other) && other.Right + 1 + w <= width) badge.X = other.Right + 1;
                placed.Add(badge);
                dc.DrawRoundedRectangle(fill, edge, badge, 3, 3);
                dc.DrawText(text, new Point(badge.X + (w - text.Width) / 2, badge.Y));
            }
        }
    }
}
