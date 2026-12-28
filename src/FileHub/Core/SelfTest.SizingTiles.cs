using FileHub.UI.Common;

namespace FileHub.Core;

/// <summary>Self-checks for Extra large icons' tile size on lists from a 1366x768 screen to a 3440x1440 one, 100-250%.</summary>
public static partial class SelfTest
{
    private static void SizingTileChecks()
    {
        string At(double width) { var (tile, picture) = Sizing.ExtraLarge(width); return $"{(int)(width / tile)}x{tile} {picture}"; }
        // this laptop (1920x1200 at 125%), maximized, with and without the scrollbar's room: the old fixed 272 gave 4
        Eq("extra large: 6 across on a 1536-wide screen", () => At(1282) + " | " + At(1294), "6x213 197 | 6x215 199");
        Eq("extra large: full size where 6 or more fit", () => At(1632) + " | " + At(1666) + " | " + At(3186), "6x272 256 | 6x272 256 | 11x272 256");
        Eq("extra large: fewer, not tiny, when narrow", () => At(640) + " | " + At(300) + " | " + At(100), "4x160 144 | 1x272 256 | 1x100 84");
        Eq("extra large: 5 across on a 1920x1080 screen at 175%", () => At(830), "5x166 150");
        var bad = new List<string>();
        foreach (int screen in new[] { 1366, 1536, 1600, 1920, 2560, 3440 })
            foreach (double scale in new[] { 1, 1.25, 1.5, 1.75, 2, 2.25, 2.5 })
            {
                double width = Math.Floor(screen / scale) - 254;   // the window's other parts, beside the list
                var (tile, picture) = Sizing.ExtraLarge(width);
                int across = (int)(width / tile);
                int want = width >= 6 * 272 ? (int)(width / 272) : Math.Max(1, Math.Min(6, (int)(width / 160)));
                if (across != want || tile > 272 || tile < Math.Min(160, width) || picture != Math.Min(256, tile - 16)) bad.Add($"{screen}@{scale}: {across}x{tile}");
            }
        Eq("extra large: every screen and scale", () => string.Join(", ", bad), "");
        Eq("a sleeping drive's picture can be asked for sharp again", () =>
        {
            var was = Platform.DriveState.TestAsleep;
            Platform.DriveState.TestAsleep = 'Q';
            try { var item = FileItem.FromPath(@"Q:\a.jpg"); item.AskSharp().Callback(null); return item.CanSharpen; }
            finally { Platform.DriveState.TestAsleep = was; }
        }, true);
        Eq("a sleeping drive's folder icon comes at once, not blank first", () =>
        {
            var was = Platform.DriveState.TestAsleep;
            Platform.DriveState.TestAsleep = 'Q';
            using var loader = new Shell.ImageLoader(new Shell.ShellImaging(null!), 1);
            try { return loader.Request(@"Q:\a", true, 20, false, 0, _ => { }) != null; }
            finally { Platform.DriveState.TestAsleep = was; }
        }, true);
        Eq("pictures in physical pixels", () => $"{Sizing.Pixels(20, 1.25)} {Sizing.Pixels(128, 1.5)} {Sizing.Pixels(256, 1)}", "25 192 256");
    }
}
