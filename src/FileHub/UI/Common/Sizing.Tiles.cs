using System.Windows.Media;

namespace FileHub.UI.Common;

/// <summary>Sizes of the icon views' tiles and pictures, and the physical pixels a picture is asked for.</summary>
public static partial class Sizing
{
    public const double ExtraLargeTile = 272, ExtraLargeTileMin = 160, ExtraLargePicture = 256;

    /// <summary>
    /// Extra large icons in a list <paramref name="width"/> DIPs wide (scrollbar excluded): full size where 6 or more fit
    /// across, else smaller so 6 still do, but never under 160 (a narrow split view shows fewer).
    /// </summary>
    public static (double Tile, double Picture) ExtraLarge(double width)
    {
        int n = (int)(width / ExtraLargeTile);
        if (n < 6) n = Math.Max(1, Math.Min(6, (int)(width / ExtraLargeTileMin)));
        double tile = Math.Max(1, Math.Min(ExtraLargeTile, Math.Floor(width / n)));
        return (tile, Math.Max(1, Math.Min(ExtraLargePicture, tile - 16)));
    }

    /// <summary>Physical pixels for <paramref name="dip"/> at a window's scale.</summary>
    public static int Pixels(double dip, double scale) => (int)Math.Round(dip * scale);

    // a test copy can stand in for another scale (the 512 px pictures only show above 100-125%)
    private static readonly double? TestScale =
        double.TryParse(Environment.GetEnvironmentVariable("FILEHUB_TEST_SCALE"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s) && s > 0 ? s : null;

    /// <summary>The scale of the window showing <paramref name="v"/> (1.25 = 125%).</summary>
    public static double ScaleOf(Visual v) => App.TestMode && TestScale is { } t ? t : VisualTreeHelper.GetDpi(v).DpiScaleX;
}
