/// <summary>Self-checks for the strip under Windows' Open and Save windows: the list of programs left alone, the breadcrumb, the strip's place and its folders (plain logic, no window or disk).</summary>
using FileHub.Core.Shell;

namespace FileHub.Core;

public static partial class SelfTest
{
    private static void OpenSaveChecks()
    {
        var skip = new[] { "photoshop.exe", "  \"C:\\Program Files\\x\\WINWORD.EXE\" ", "", "paint.net" };
        Eq("opensave left alone", () => string.Join(",", new[] { "Photoshop", "winword", "paint.net", "notepad", "" }.Select(p => OpenSaveText.LeftAlone(p, skip))), "True,True,True,False,False");
        Eq("opensave crumb", () => OpenSaveText.Crumb(@"Address: C:\a\b") + "|" + OpenSaveText.Crumb("Adresse: Documents") + "|" + OpenSaveText.Crumb(@"C:\a"), @"C:\a\b|Documents|C:\a");
        Eq("opensave crumb shows", () => OpenSaveText.Shows(@"Address: C:\a\b", new[] { @"C:\A\B\" }) && OpenSaveText.Shows(@"Address: C:\", new[] { @"C:\" }) && OpenSaveText.Shows("Address: Documents", new[] { @"C:\u\Documents", "Documents" }), true);
        Eq("opensave crumb other folder", () => OpenSaveText.Shows(@"Address: C:\a\bc", new[] { @"C:\a\b" }) || OpenSaveText.Shows(@"Address: Libraries\Documents", new[] { "Documents" }) || OpenSaveText.Shows("", new[] { "" }), false);
        Eq("opensave offerable", () => string.Join(",", new[] { @"C:\a", @"\\nas\share", "::Home", @"C:\a.zip", @"C:\a.ZIP\b", "Documents" }.Select(OpenSaveText.Offerable)), "True,True,False,False,False,False");
        Eq("opensave labels", () => string.Join(",", new[] { @"C:\a\bee", @"C:\", @"\\nas\share" }.Select(OpenSaveText.Label)), @"bee,C:\,share");
        Eq("opensave recent", () => { var r = new List<string> { @"C:\a", @"C:\b" }; OpenSaveText.Remember(r, @"C:\B", 2); OpenSaveText.Remember(r, "::Home"); OpenSaveText.Remember(r, @"C:\c", 2); return string.Join(",", r); }, @"C:\c,C:\B");
        Eq("opensave folders once", () => string.Join(",", OpenSaveText.Folders(new[] { @"C:\a", "::Home" }, new[] { @"C:\A\", @"C:\b" }, new[] { @"C:\b", @"C:\c" }).Select(f => f.Path + " " + f.Group[0])), @"C:\a O,C:\b F,C:\c R");

        var work = new ScreenBox(0, 0, 1000, 700);
        string At(ScreenBox w, int list = 0) { var (b, over) = OpenSaveText.Place(w, work, 40, list, 150); return $"{b.Left},{b.Top} {b.Width}x{b.Height}{(over ? " over" : "")}"; }
        // windows 1, 2, 3 bottom to top; then a z-order that loops
        Eq("opensave above", () => OpenSaveText.Above(1, 9, w => w < 3 ? w + 1 : 0, new[] { (IntPtr)3 }) && !OpenSaveText.Above(1, 2, w => w < 3 ? w + 1 : 0, new[] { (IntPtr)3 }), true);
        Eq("opensave above, looping", () => { int n = 0; return !OpenSaveText.Above(1, 9, w => ++n > 100_000 ? 0 : 3 - w, new[] { (IntPtr)7 }) && n < 10_000; }, true);
        Eq("opensave place below", () => At(new ScreenBox(100, 100, 600, 400)), "100,500 600x40");
        Eq("opensave place above", () => At(new ScreenBox(100, 290, 600, 400)), "100,250 600x40");
        Eq("opensave place title bar", () => At(new ScreenBox(0, 0, 1000, 700)), "0,0 850x40 over");
        Eq("opensave place off the side", () => At(new ScreenBox(700, 100, 600, 400)), "400,500 600x40");
        Eq("opensave list below", () => At(new ScreenBox(100, 100, 600, 300), 240), "100,400 600x280");
        Eq("opensave list near the bottom", () => At(new ScreenBox(100, 100, 600, 400), 240), "100,420 600x280 over");
        Eq("opensave list above", () => At(new ScreenBox(100, 290, 600, 400), 240), "100,10 600x280");
    }
}
