using System.Windows.Controls;
using FileHub.Core.Keys;
using FileHub.UI.Common;

namespace FileHub.Core;

/// <summary>Self-checks for key tips: what the badges say, and what counts as clickable.</summary>
public static partial class SelfTest
{
    private static void KeyTipChecks()
    {
        var none = new HashSet<string>();
        static string Bad(int others, int items)
        {
            var (o, f) = KeyTipCodes.For(others, items, new HashSet<string> { "E", "H", "C" });
            var codes = o.Concat(f).ToArray();
            bool prefix = codes.Any(a => codes.Any(b => a != b && b.StartsWith(a, StringComparison.Ordinal)));
            return o.Length == others && f.Length == items && codes.Distinct().Count() == codes.Length && !prefix && !codes.Any(c => c is "E" or "H" or "C")
                && f.All(c => c.Length == 2 && "JKLUIOPNMY".Contains(c[0])) ? "" : $"{others}+{items} ";
        }
        Eq("keytips: every count gets that many codes, none the start of another or an action's; files two letters, right hand first",
            () => string.Concat(new[] { (0, 0), (1, 0), (20, 5), (34, 0), (40, 40), (5, 200), (80, 100) }.Select(x => Bad(x.Item1, x.Item2))), "");
        Eq("keytips: left hand first, one key while they last", () => string.Join(" ", KeyTipCodes.For(22, 0, none).Others), "A S D F G Q W E R T Z X C V B 1 2 3 4 5 J K");
        Eq("keytips: files start with H", () => string.Join(" ", KeyTipCodes.For(1, 3, none).Items), "HA HB HC");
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
