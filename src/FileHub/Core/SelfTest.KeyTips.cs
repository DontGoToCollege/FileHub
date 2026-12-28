using System.Windows.Controls;
using FileHub.Core.Keys;
using FileHub.UI.Common;

namespace FileHub.Core;

/// <summary>Self-checks for key tips: what the badges say, and what counts as clickable.</summary>
public static partial class SelfTest
{
    private static void KeyTipChecks()
    {
        static string Bad(int n)
        {
            var codes = KeyTipCodes.For(n);
            bool prefix = codes.Any(a => codes.Any(b => a != b && b.StartsWith(a, StringComparison.Ordinal)));
            return codes.Length == Math.Min(n, 1296) && codes.Distinct().Count() == codes.Length && !prefix ? "" : n + " ";
        }
        Eq("keytips: every count gets that many codes, none the start of another", () => string.Concat(new[] { 0, 1, 20, 36, 37, 71, 72, 200, 1296, 1300 }.Select(Bad)), "");
        Eq("keytips: left hand first, one key while they last", () => string.Join(" ", KeyTipCodes.For(22)), "A S D F G Q W E R T Z X C V B 1 2 3 4 5 J K");
        Eq("keytips: then pairs from the far right, their second key from the left", () => string.Join(" ", KeyTipCodes.For(38).Skip(34)), "9 0A 0S 0D");
        Eq("keytips: reflection still finds a click handler, and leaves a drag handle out", () =>
        {
            var plain = new Border(); var clicked = new Border(); var dragged = new Border();
            clicked.MouseLeftButtonDown += (_, _) => { };
            dragged.MouseLeftButtonDown += (_, _) => { }; dragged.LostMouseCapture += (_, _) => { };
            return $"{KeyTips.Clickable(plain)} {KeyTips.Clickable(clicked)} {KeyTips.Clickable(dragged)}";
        }, "False True False");
        Eq("keytips: a key seen after Alt went down spoils the tap", () => string.Join(" ", new[] { (100, 0), (100, 90), (100, 100), (int.MaxValue - 5, int.MinValue + 5) }.Select(x => KeyTips.Spoiled(x.Item1, x.Item2))), "False False True True");
    }
}
