using System.Windows;
using System.Windows.Media;

namespace FileHub.UI.Taskbar;

/// <summary>The taskbar's battery icon, drawn: the font's glyph has ink half as tall as the icons beside it. A 16 x 16 box
/// with a body, a nub, a fill by level and a bolt on mains, one image per look.</summary>
internal static class BatteryImage
{
    private static readonly Dictionary<(int, bool, string), ImageSource> Made = new();

    public static ImageSource Get(int percent, bool charging, Brush brush)
    {
        int fill = percent <= 0 ? 0 : Math.Clamp((int)Math.Round(percent / 10.0), 1, 10);   // of the 10 DIP inside
        var key = (fill, charging, brush.ToString());
        if (Made.TryGetValue(key, out var made)) return made;

        Geometry Box(double x, double y, double w, double h) => new RectangleGeometry(new Rect(x, y, w, h));
        Geometry ink = new CombinedGeometry(GeometryCombineMode.Exclude, Box(0, 3, 14, 10), Box(1, 4, 12, 8));
        ink = new CombinedGeometry(GeometryCombineMode.Union, ink, Box(14, 6, 2, 4));
        ink = new CombinedGeometry(GeometryCombineMode.Union, ink, Box(2, 5, fill, 6));
        if (charging)
        {
            var bolt = Geometry.Parse("M 9,2 L 4,9 L 6.5,9 L 5,14 L 10,7 L 7.5,7 Z");
            // a gap around the bolt, so it shows on a full battery too
            var gap = new CombinedGeometry(GeometryCombineMode.Union, bolt, bolt.GetWidenedPathGeometry(new Pen(Brushes.Black, 2)));
            ink = new CombinedGeometry(GeometryCombineMode.Union, new CombinedGeometry(GeometryCombineMode.Exclude, ink, gap), bolt);
        }
        var group = new DrawingGroup();
        group.GuidelineSet = new GuidelineSet(new double[] { 0, 1, 2, 12, 13, 14, 16 }, new double[] { 3, 4, 5, 11, 12, 13 });   // edges on whole pixels at 125 % too
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, Box(0, 0, 16, 16)));
        group.Children.Add(new GeometryDrawing(brush, null, ink));
        var image = new DrawingImage(group);
        image.Freeze();
        return Made[key] = image;
    }
}
