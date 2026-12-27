using System.IO;
using FileHub.UI.Common;
using FileHub.UI.Controls;

namespace FileHub.Core;

/// <summary>Self-checks for the quick preview: what each kind of file is shown as, and which tile Up and Down go to.</summary>
public static partial class SelfTest
{
    private static void QuickPreviewChecks()
    {
        string As(params string[] names) => string.Join(" ", names.Select(n => QuickPreviewCard.ShownAs(FileItem.FromPath(@"Q:\none\" + n))));
        Eq("quick preview: what a file is shown as", () => As("a.jpg", "a.mp4", "a.mp3", "a.cs", "a.csproj", "a.log", "a.zip", "a.docx", "a.exe"), "Media Media Media Text Text Text Archive Details Details");
        Eq("quick preview: inside a zip only the details", () => QuickPreviewCard.ShownAs(FileItem.FromZip(new("a.cs", @"Q:\a.zip\a.cs", false, 5, default))).ToString(), "Details");
        Eq("quick preview: why not", () => QuickPreviewCard.WhyNot(new UnauthorizedAccessException(), false) + " " + QuickPreviewCard.WhyNot(new IOException("", unchecked((int)0x80070020)), true), "Windows doesn't let you read this file. Another program is using this file.");
        // a header, two rows of three and one, a header, one row of two
        double[] top = [0, 32, 32, 32, 132, 232, 264, 264], left = [-1, 0, 100, 200, 0, -1, 0, 100];
        int Row(int i, int dir) => VirtualizingWrapPanel.RowStep(top, left, i, dir);
        Eq("tiles: down and up a row", () => $"{Row(1, 1)} {Row(3, 1)} {Row(4, -1)} {Row(4, 1)} {Row(7, -1)}", "4 4 1 6 4");
        Eq("tiles: no row above the first or below the last", () => $"{Row(2, -1)} {Row(6, 1)}", "-1 -1");
        SizingTileChecks();
    }
}
