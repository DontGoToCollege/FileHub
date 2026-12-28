using System.Windows;
using FileHub.UI.Common;

namespace FileHub.UI.Controls;

/// <summary>A PDF's links and form fields are drawn, not controls: this is how key tips find them.</summary>
public sealed partial class PdfView : IKeyTipSource
{
    IEnumerable<KeyTipSpot> IKeyTipSource.KeyTipSpots()
    {
        if (_layout == null || _tool != NoTool) yield break;   // a mark tool takes the clicks
        foreach (var (page, text) in _text.OrderBy(t => t.Key).ToArray())
            foreach (var link in text.Links)
            {
                var r = _layout.Place(page, link.Area, _sizes![page], _rotate);
                r.Offset(-_x, -_y);
                yield return new(_surface, r, "link " + (link.Uri ?? $"to page {link.Page + 1}"), () => Follow(link.Page, link.Down, link.Uri));
            }
        if (!CanFill) yield break;
        foreach (var field in _widgets.OrderBy(w => w.Key).SelectMany(w => w.Value).ToArray())
            if (!field.Hidden && field.Fillable) yield return new(_surface, ViewRect(field), "field " + field.Name, () => Activate(field, true));
    }
}
