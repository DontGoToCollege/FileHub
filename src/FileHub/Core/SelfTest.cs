using System.IO;
using System.Text;
using FileHub.Core.Indexing;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.Core.Shell;

namespace FileHub.Core;

/// <summary>
/// --selftest [report]: checks on plain logic (calculator, search syntax, sizes, dates, name sort, file types, shortcuts),
/// run before every release by publish.ps1. Touches no disk (but the report and the PDF checks' temp files), registry, network, WPF, COM or the real
/// index: queries run against a small index made in memory. Each check pins today's behaviour.
/// </summary>
public static partial class SelfTest
{
    /// <summary>Milliseconds after which something a check waits for counts as never coming. Only a failure takes this long,
    /// so it's far more than a PC busy with builds and other self-tests needs.</summary>
    internal const int Stuck = 60_000;

    private static readonly List<string> Lines = new();
    private static int _failed;

    public static int Run(string? reportPath)
    {
        Lines.Clear(); _failed = 0;

        // calculator
        // a subtitle's file name comes from whoever uploaded it: it never leads out of the download folder
        Eq("subtitle names stay in their folder", () => string.Join(" | ", new[] { @"..\..\evil.srt", "../a/b.vtt", @"C:\x\y.ass", "..", @"..\run.bat", "a.srt:x.exe", "ok.srt. " }
            .Select(n => Mpv.SubtitlePath(n) is { } p ? System.IO.Path.GetRelativePath(Mpv.SubtitleDir, p) : "no")), "evil.srt | b.vtt | y.ass | no | no | no | ok.srt");

        Eq("calc precedence", () => C("2+3*4"), 14.0);
        Eq("calc brackets", () => C("(1+2)*3"), 9.0);
        Eq("calc power before minus", () => C("-2^2"), -4.0);
        Eq("calc power right to left", () => C("2^3^2"), 512.0);
        Eq("calc negative power", () => C("2^-1"), 0.5);
        Eq("calc division", () => C("7/2"), 3.5);
        Eq("calc remainder", () => C("10 % 4"), 2.0);
        Eq("calc × ÷", () => C("6×7÷2"), 21.0);
        Eq("calc leading dots", () => C(".5+.5"), 1.0);
        Eq("calc nested", () => C("((2+3)*(4-1))"), 15.0);
        Eq("calc date is no sum", () => C("2026-12-10"), double.NaN);
        Eq("calc year-month is no sum", () => C("2026-12"), double.NaN);
        Eq("calc short minus is a sum", () => C("10-3"), 7.0);
        Eq("calc lone negative", () => C("-5"), double.NaN);
        Eq("calc words", () => C("report"), double.NaN);
        Eq("calc open bracket", () => C("(1+2"), double.NaN);
        Eq("calc divide by zero", () => C("1/0"), double.NaN);
        Eq("calc dangling operator", () => C("1+"), double.NaN);
        Eq("calc two dots", () => C("1..2+1"), double.NaN);
        Eq("calc empty", () => C(""), double.NaN);
        Eq("calc comma", () => C("1,5+1"), double.NaN);
        Eq("calc format whole", () => Calc.Format(42), "42");

        // sizes
        Eq("size exact 1mb", () => S("1mb"), "1048576..2097151");
        Eq("size exact bytes", () => S("10"), "10..10");
        Eq("size >1mb", () => S(">1mb"), "1048577..max");
        Eq("size <1kb", () => S("<1kb"), "0..1023");
        Eq("size >=1kb", () => S(">=1kb"), "1024..max");
        Eq("size range", () => S("1kb..2kb"), "1024..2048");
        Eq("size open range", () => S("..5mb"), "0..5242880");
        Eq("size decimal + space", () => S("1.5 mb"), "1572864..2621439");
        Eq("size word empty", () => S("empty"), "0..0");
        Eq("size word gigantic", () => S("Gigantic"), "134217728..max");
        Eq("size bad unit", () => S("1xb"), "false");
        Eq("size negative", () => S("-5"), "false");
        Eq("size empty text", () => S(""), "false");
        Eq("size kib tb", () => SizeRange.TryBytes("1kib", out var k) && SizeRange.TryBytes("2tb", out var t) ? $"{k} {t}" : "false", "1024 2199023255552");
        Eq("size format bytes", () => SizeRange.Format(500), "500 B");
        Eq("size format kb", () => SizeRange.Format(1536), 1.5.ToString("0.#") + " KB");
        Eq("size format mb", () => SizeRange.Format(1024 * 1024), "1 MB");

        // dates (local days, UTC ticks)
        Eq("date year", () => D("2024"), R(L(2024, 1, 1), L(2025, 1, 1)));
        Eq("date month", () => D("2024-05"), R(L(2024, 5, 1), L(2024, 6, 1)));
        Eq("date day", () => D("2024-05-13"), R(L(2024, 5, 13), L(2024, 5, 14)));
        Eq("date after day", () => D(">2024-01-01"), R(L(2024, 1, 2), DateTime.MaxValue));
        Eq("date before day", () => D("<2024-01-01"), R(DateTime.MinValue, L(2024, 1, 1)));
        Eq("date range years", () => D("2024..2025"), R(L(2024, 1, 1), L(2026, 1, 1)));
        Eq("date today holds now", () => DateRange.TryParse("today", out var a, out var b) && a <= DateTime.UtcNow.Ticks && DateTime.UtcNow.Ticks <= b, true);
        Eq("date last3days", () => DateRange.TryParse("last3days", out var a, out var b) && Math.Abs(a - DateTime.UtcNow.AddDays(-3).Ticks) < TimeSpan.TicksPerMinute && b == long.MaxValue, true);
        Eq("date garbage", () => DateRange.TryParse("garbage", out _, out _), false);

        // search syntax, against the in-memory index (hits in index order, drive root left out)
        Eq("q word", () => Q("holiday"), "Holiday 2024.JPG");
        Eq("q ignores case", () => Q("HOLIDAY"), "Holiday 2024.JPG");
        Eq("q case:", () => Q("case:HOLIDAY"), "");
        Eq("q words AND", () => Q("report final"), "Report final.docx");
        Eq("q quoted phrase", () => Q("\"report final\""), "Report final.docx");
        Eq("q quoted phrase order", () => Q("\"final report\""), "");
        Eq("q OR", () => Q("notes|report"), "notes.txt,Report final.docx");
        Eq("q trailing OR is not match-all", () => Q("notes|"), "notes.txt");
        Eq("q leading and double OR", () => Q("|notes||report"), "notes.txt,Report final.docx");
        Eq("q NOT", () => Q("file !file10"), "file9.txt");
        Eq("q group", () => Q("(notes|file9) txt"), "notes.txt,file9.txt");
        Eq("q NOT wildcard", () => Q("!*.txt"), "Photos,Holiday 2024.JPG,Report final.docx,Résumé.pdf");
        Eq("q wildcard *", () => Q("*.txt"), "notes.txt,file9.txt,file10.txt,한국.txt");
        Eq("q wildcard ?", () => Q("file?.txt"), "file9.txt");
        Eq("q ext: list", () => Q("ext:txt;pdf"), "notes.txt,file9.txt,file10.txt,Résumé.pdf,한국.txt");
        Eq("q ext: dot and case", () => Q("ext:.JPG"), "Holiday 2024.JPG");
        Eq("q type: alias", () => Q("type:photos"), "Holiday 2024.JPG");
        Eq("q type:folder", () => Q("type:folder"), "Photos");
        Eq("q folder:", () => Q("folder:"), "Photos");
        Eq("q file:", () => Q("file:notes"), "notes.txt");
        Eq("q size:>1mb", () => Q("size:>1mb"), "Holiday 2024.JPG");
        Eq("q size:1kb", () => Q("size:1kb"), "file9.txt,file10.txt");
        Eq("q size:empty", () => Q("size:empty"), "notes.txt");
        Eq("q empty:", () => Q("empty:"), "notes.txt");
        Eq("q dm:year", () => Q("dm:2024"), "Holiday 2024.JPG");
        Eq("q dm:after", () => Q("dm:>2024-12-31"), "notes.txt");
        Eq("q dc:day", () => Q("dc:2024-05-13"), "Holiday 2024.JPG");
        Eq("q attrib:h", () => Q("attrib:h"), "Report final.docx");
        Eq("q path:", () => Q("path:photos"), "Photos,Holiday 2024.JPG,Résumé.pdf");
        Eq("q backslash means path", () => Q(@"photos\hol"), "Holiday 2024.JPG");
        Eq("q infolder:", () => Q(@"infolder:C:\Photos"), "Holiday 2024.JPG,Résumé.pdf");
        Eq("q parent: drive", () => Q(@"parent:c:\"), "Photos,notes.txt,Report final.docx,file9.txt,file10.txt,한국.txt");
        Eq("q accents ignore case", () => Q("RÉSUMÉ"), "Résumé.pdf");
        Eq("q 2-byte name", () => Q("한국"), "한국.txt");
        Eq("q sw:", () => Q("sw:file"), "file9.txt,file10.txt");
        Eq("q ew:", () => Q("ew:.docx"), "Report final.docx");
        Eq("q regex:", () => Q(@"regex:^file\d+\.txt$"), "file9.txt,file10.txt");
        Eq("q ww:", () => Q("ww:final"), "Report final.docx");
        Eq("q ww: part word", () => Q("ww:fin"), "");
        Eq("q len:", () => Q("len:9"), "notes.txt,file9.txt");
        Eq("q unclosed bracket", () => Q("(notes"), "notes.txt");
        Eq("q unclosed quote", () => Q("\"notes"), "notes.txt");
        Eq("q unknown key is text", () => Q("zz:notes"), "");
        Eq("q empty matches all", () => QueryParser.Parse("  ", new SearchOptions(), Fx.Ix).Root.IsMatchAll, true);
        Eq("q bad size is an error", () => QueryParser.Parse("size:abc", new SearchOptions(), Fx.Ix).Error != null, true);
        Eq("q bad date is an error", () => QueryParser.Parse("dm:garbage", new SearchOptions(), Fx.Ix).Error != null, true);
        Eq("date impossible month is no date", () => DateRange.TryParse("2024-13", out _, out _), false);
        Eq("date impossible day is no date", () => DateRange.TryParse("2024-02-30", out _, out _), false);
        Eq("q impossible date is a Bad date error", () => QueryParser.Parse("dm:2024-13", new SearchOptions(), Fx.Ix).Error?.Contains("Bad date") == true, true);
        Eq("q content: flagged", () => QueryParser.Parse("content:foo", new SearchOptions(), Fx.Ix).HasContentTerm, true);
        Eq("q type filter chip", () => Q("", new SearchOptions { TypeFilter = "pictures" }), "Holiday 2024.JPG");
        Eq("q scope folder", () => Q("", new SearchOptions { ScopePath = @"C:\Photos\" }), "Holiday 2024.JPG,Résumé.pdf");
        Eq("q match case option", () => Q("holiday", new SearchOptions { MatchCase = true }), "");
        // names first, then contents: the final result is the single pass's, and the names stage is its head
        using var named = new ManualResetEventSlim();   // the contents aren't found before the names have been handed over
        var engine = new SearchEngine(() => Fx.Ix, (_, _, _) => { named.Wait(Stuck); return new() { @"C:\Photos\Résumé.pdf", @"C:\file9.txt" }; });
        var both = new SearchOptions { IncludeContent = true };
        SearchResult? names = null, staged = null, single = null;
        string Ids(SearchResult? r) => r == null ? "none" : string.Join(",", r.Ids.Select(Fx.Ix.NameOf)) + $" from {r.ContentFrom} of {r.TotalMatches}";
        Eq("stages end as one pass", () => { staged = engine.Search("notes", both, default, r => { names = r; named.Set(); }); single = engine.Search("notes", both, default); return Ids(staged); }, "notes.txt,Résumé.pdf,file9.txt from 1 of 3");
        Eq("one pass", () => Ids(single), "notes.txt,Résumé.pdf,file9.txt from 1 of 3");
        Eq("names stage is the head", () => Ids(names), "notes.txt from 1 of 1");
        // the Start menus' merge: contents get their third, and the names stage is where the final list starts
        var quick = engine.Search("file", both, default);
        string Quick(int take, bool namesOnly, Func<int, bool>? keep = null) => string.Join(",", SearchEngine.QuickList(quick, "file", take, namesOnly, keep).Select(Fx.Ix.NameOf));
        Eq("quick list keeps room for contents", () => Quick(3, false), "file9.txt,file10.txt,Résumé.pdf");
        Eq("quick list names stage", () => Quick(3, true), "file9.txt,file10.txt");
        Eq("quick list content takes a third from names", () => SearchEngine.QuickList(single!, "notes", 1, false).Count, 1);
        Eq("quick list left-out file", () => Quick(3, false, id => Fx.Ix.NameOf(id) != "file9.txt"), "file10.txt,Résumé.pdf");

        // name pool and paths
        Eq("index path", () => Fx.Ix.PathOf(Fx.Holiday), @"C:\Photos\Holiday 2024.JPG");
        Eq("index find path ignores case", () => Fx.Ix.FindByPath(@"c:\PHOTOS\résumé.pdf") == Fx.Resume, true);
        Eq("name pool search misses nothing", () => PoolFilterMisses(), "");
        var ex = new[] { "$Recycle.Bin", @" C:\Skip\ " };
        Eq("excluded folders' contents stay out, the folders don't", () => string.Join(",",
            new[] { @"C:\$Recycle.Bin", @"C:\$recycle.bin\x\a.txt", @"C:\Skip", @"C:\skip\a.txt", @"C:\a\Skip\b.txt", @"D:\a.txt" }
                .Select(p => IndexBuilder.InExcluded(p, ex, Array.Empty<string>()) ? "out" : "in")), "in,out,in,out,in,in");
        Eq("a root added inside an excluded folder still updates", () => IndexBuilder.InExcluded(@"C:\Skip\proj\a.txt", ex, new[] { @"C:\skip\proj\" }), false);
        Eq("folder sizes follow changes", () => FolderSizesFollow(), "");
        Eq("a drive listed again leaves no dead entries", () => ListedAgainStaysSmall(), "");
        Eq("only drives without a usable journal are listed again", () => string.Join(",", IndexService.SplitCatchUp(new[] { "C:", "F:", "G:" }, r => r != "F:")!), "F:");
        Eq("a folder root inside an indexed drive needs no listing of its own", () => string.Join(",", IndexService.Outermost(new[] { @"C:\", @"C:\x\", @"D:\y\" })), @"C:\,D:\y\");
        Eq("no journal rights: the timed rebuild", () => IndexService.SplitCatchUp(new[] { "C:" }, _ => throw new UnauthorizedAccessException()) == null, true);
        Eq("an overflow is listed once the burst ends or the half hour is up", () =>
        {
            var now = new DateTime(2026, 1, 1, 12, 0, 0);
            return $"{IndexService.RelistWait(now, default).TotalSeconds} {IndexService.RelistWait(now, now.AddMinutes(-10)).TotalMinutes} {IndexService.RelistWait(now, now.AddHours(-1)).TotalSeconds}";
        }, "5 20 5");
        Eq("disk images are left out, Storage Spaces and the Windows drive aren't", () =>
            string.Join(" ", new[] { IndexService.IsImageBus(14, false), IndexService.IsImageBus(15, false), IndexService.IsImageBus(16, false), IndexService.IsImageBus(15, true), IndexService.IsImageBus(null, false) }),
            "True True False False False");

        // sorting
        Eq("sort numbers by value", () => Math.Sign(SearchEngine.CompareNames("file9", "file10")), -1);
        Eq("sort ignores case", () => SearchEngine.CompareNames("File1", "file1"), 0);
        Eq("sort leading zeros", () => SearchEngine.CompareNames("file01", "file1"), 0);
        Eq("sort prefix first", () => Math.Sign(SearchEngine.CompareNames("abc", "abcd")), -1);
        Eq("sort number mid-name", () => Math.Sign(SearchEngine.CompareNames("x2y", "x10y")), -1);
        Eq("sort empty first", () => Math.Sign(SearchEngine.CompareNames("", "a")), -1);
        Eq("sort name keys agree", () => NameKeysAgree(), "");
        // This PC: by drive letter (a phone last), by free share (an unknown size last), red under 20% free
        static string Pc(params string[] p) => string.Join(" ", p);
        static string Letters(bool desc) { var l = new List<string> { "::WPD:x", @"E:\", @"C:\" }; l.Sort((a, b) => UI.Common.DriveSpace.CompareLetters(a, b, desc)); return Pc(l.ToArray()); }
        Eq("sort drive letters", () => Letters(false) + " | " + Letters(true), @"C:\ E:\ ::WPD:x | E:\ C:\ ::WPD:x");
        Eq("sort drive free share", () => Math.Sign(UI.Common.DriveSpace.CompareFree(new(1, 10), new(5, 10), false)) + " " + Math.Sign(UI.Common.DriveSpace.CompareFree(null, new(5, 10), true)), "-1 1");
        Eq("drive low under 20% free", () => $"{new UI.Common.DriveSpace(19, 100).IsLow} {new UI.Common.DriveSpace(20, 100).IsLow} {new UI.Common.DriveSpace(0, 0).IsLow}", "True False False");
        Eq("sort by name", () => Sorted(SortKey.Name, false), "file9.txt,file10.txt,Holiday 2024.JPG,notes.txt,Photos,Report final.docx,Résumé.pdf,한국.txt");
        Eq("sort by size desc", () => Sorted(SortKey.Size, true).Split(',')[0], "Holiday 2024.JPG");
        Eq("sort by type: folders first", () => Sorted(SortKey.Type, false).Split(',')[0], "Photos");
        Eq("sort then by", () => Sorted(SortKey.Extension, false, (SortKey.Size, true)), "Photos,Report final.docx,Holiday 2024.JPG,Résumé.pdf,file9.txt,file10.txt,한국.txt,notes.txt");
        Eq("sort smallest k", () => string.Join(",", SearchEngine.SmallestSorted(new[] { 5, 3, 9, 1, 7 }, Comparer<int>.Default, 3)), "1,3,5");
        Eq("sort levels in Explorer", () =>
        {
            var items = new[] { ("b.txt", 1, 1), ("a.txt", 2, 1), ("c.doc", 1, 1), ("d.txt", 9, 2) }
                .Select(f => UI.Common.FileItem.FromZip(new Shell.ZipFolder.Item(f.Item1, f.Item1, false, f.Item2, new DateTime(2020, 1, f.Item3)))).ToList();
            SortLevel[] sort = [new("Modified", true), new("Extension", false), new("Size", true)];
            items.Sort(UI.Explorer.ExplorerTab.Comparer(sort, true, i => i.ModifiedUtc, (_, _) => ""));
            return string.Join(",", items.Select(i => i.Name));
        }, "d.txt,c.doc,a.txt,b.txt");
        Eq("sort levels: Shift+click adds, then flips", () => string.Join(" ",
            SortLevel.ShiftClick(SortLevel.ShiftClick(SortLevel.ShiftClick(SortLevel.Of("Name", false), "Modified"), "Type"), "Name").Select(l => $"{l.Key}:{(l.Descending ? "desc" : "asc")}")),
            "Name:desc Modified:desc Type:asc");
        Eq("sort fields dates", () => $"{SortFields.IsDate("Modified")} {SortFields.IsDate("Name")} {SortFields.IsDate("prop:DateTaken")}", "True False True");
        Eq("sort fields start order", () => $"{SortFields.StartDescending("Date")} {SortFields.StartDescending("Size")}", "True False");
        Eq("sort fields labels", () => $"{SortFields.Label("Modified")}|{SortFields.Label("prop:DateTaken")}|{SortFields.Label("nope")}", "Date modified|Date taken|nope");
        Eq("sort fields known", () => SortFields.IsKnown("size") && !SortFields.IsKnown("weight"), true);

        // file types
        Eq("ext of", () => string.Join("|", new[] { "a.JPG", "noext", "trailing.", ".gitignore", "a.tar.gz" }.Select(FileTypes.ExtensionOf)), "JPG|||gitignore|gz");
        Eq("ext span same", () => FileTypes.ExtensionSpan("a.tar.gz").ToString(), "gz");
        Eq("type groups", () => $"{FileTypes.IsIn("picture", "JPG")} {FileTypes.IsIn("nope", "jpg")} {FileTypes.HasThumbnail("pdf")} {FileTypes.HasThumbnail("txt")}", "True False True False");
        Eq("type aliases", () => $"{FileTypes.Canonical("Photos")} {FileTypes.Canonical("movies")} {FileTypes.Canonical("dir")} {FileTypes.Canonical("xyz") ?? "null"}", "picture video folder null");
        Eq("every alias known", () => string.Join(",", FileTypes.Aliases.Where(a => FileTypes.Canonical(a) == null)), "");
        Eq("audio times", () => string.Join(" ", new[] { 0, 5.9, 65, 599.99, 3725, -1, double.NaN }.Select(AudioFile.FormatTime)), "0:00 0:05 1:05 9:59 1:02:05 0:00 0:00");

        // shortcuts and paths
        Eq("shortcut ids unique", () => string.Join(",", Shortcuts.All.GroupBy(d => d.Id).Where(g => g.Count() > 1).Select(g => g.Key)), "");
        Eq("sort hotkeys free", () => string.Join(",", SortFields.DefaultHotkeys().Values.Where(k => Shortcuts.All.Any(d => d.Default.Equals(k, StringComparison.OrdinalIgnoreCase)))), "");
        Eq("shell names", () => $"{ShellPaths.IsShellName("shell:Downloads")} {ShellPaths.IsShellName("::{ABC}")} {ShellPaths.IsShellName(@"C:\")}", "True True False");
        Eq("this pc", () => ShellPaths.IsThisPc(" \"shell:MyComputerFolder\" ") && ShellPaths.IsThisPc("::{20d04fe0-3aea-1069-a2d8-08002b30309d}") && !ShellPaths.IsThisPc(@"C:\"), true);
        Eq("phone path parse", () => WpdService.Parse("::WPD:dev1>o12") + " " + WpdService.Parse("::WPD:dev1").Obj, "(dev1, o12) DEVICE");
        Eq("phone path make", () => WpdService.Make("dev1", "DEVICE") + " " + WpdService.Make("dev1", "o12"), "::WPD:dev1 ::WPD:dev1>o12");
        Eq("phone path test", () => $"{WpdService.IsWpd("::WPD:x")} {WpdService.IsWpd(null)} {WpdService.IsWpd("::{x}")}", "True False False");

        // a video's stand-in frame: where FFmpeg seeks, and never enlarged
        Eq("video still args", () => { var a = VideoStill.Args("v.mp4", 0, 800, 600); var r = VideoStill.Args("v.mp4", 12.5, 800, 600); return $"{a.Contains("-ss")} {r[Array.IndexOf(r, "-ss") + 1]} {a.Any(x => x.Contains("min(iw,800)") && x.Contains("min(ih,600)"))}"; }, "False 12.5 True");

        Eq("video still HDR", () => string.Join(" ", new[] { "  Stream #0:0: Video: hevc, yuv420p10le(tv, bt2020nc/bt2020/smpte2084), 3840x2160", "  Stream #0:0: Video: hevc, yuv420p10le(tv, bt2020nc/bt2020/arib-std-b67), 1920x1080", "  Stream #0:0: Video: h264, yuv420p(tv, bt709), 1280x720", "    title           : smpte2084 test" }.Select(VideoStill.IsHdr)), "True True False False");

        // a video's sound: FileHub's own mutes win, then the user's last choice, then the autoplay setting
        Eq("video starts muted", () => string.Join(" ", new (bool a, bool s, bool? c, VideoAutoplay p)[] { (false, false, null, VideoAutoplay.ClickToPlay), (false, false, null, VideoAutoplay.WithSound), (false, false, false, VideoAutoplay.Muted), (false, false, true, VideoAutoplay.WithSound), (false, true, false, VideoAutoplay.WithSound), (true, false, false, VideoAutoplay.WithSound) }.Select(t => UI.Controls.MediaPane.StartsMuted(t.a, t.s, t.c, t.p))), "True False False True True True");

        // Copy/Send's favourite folders: which folder is added, and long paths shortened without looking alike
        static string Fav(string? folder, params (string, bool, bool)[] items) => string.Join(",", UI.Common.Favourites.Targets(items, folder));
        Eq("favourite: the right-clicked folder", () => Fav(@"C:\a", (@"C:\a\b", true, true)), @"C:\a\b");
        Eq("favourite: each of several folders", () => Fav(@"C:\a", (@"C:\a\b", true, true), (@"C:\a\c", true, true)), @"C:\a\b,C:\a\c");
        Eq("favourite: a file or empty space", () => Fav(@"C:\a", (@"C:\a\f.txt", false, true)) + ";" + Fav(@"C:\a"), @"C:\a;C:\a");
        Eq("favourite: never a virtual place or zip inside", () => Fav("::ThisPC") + Fav(@"C:\a", (@"C:\a\x.zip\d", true, false)), "");
        Eq("favourite path shortened", () => UI.Common.Favourites.Shorten(@"C:\Users\someone\Pictures\2024\Trips\1", 24), @"C:\…\2024\Trips\1");
        Eq("favourite paths never alike", () => UI.Common.Favourites.Labels(new[] { @"C:\aaaaaaaaaa\x\1", @"C:\bbbbbbbbbb\x\1" }, 12).Values.Distinct().Count(), 2);
        Eq("favourite underscores", () => UI.Common.Favourites.Header(@"C:\my_files"), @"C:\my__files");

        // the media viewer's edge zones and swipes
        static UI.Controls.EdgeSwipe E(double w, double h, double s = 1, double rr = 0, double rb = 0) => new UI.Controls.EdgeSwipe().Layout(w, h, s, rr, rb);
        Eq("edge zone widths", () => $"{E(1000, 600).LeftEnd} {E(200, 600).LeftEnd} {E(3000, 600).LeftEnd} {E(1920, 600).LeftEnd} {E(150, 600).LeftEnd}", "250 64 750 480 50");
        Eq("edge arrow band", () => { var e = E(1920, 600); return $"{e.ArrowLeftEnd} {e.ArrowRightStart} {e.ArrowX(-1)} {e.ArrowX(1)} {E(3000, 600, 1.5).ArrowLeftEnd} {E(300, 600).ArrowLeftEnd}"; }, "200 1720 100 1820 300 64");
        Eq("edge click only on the band", () => { var e = E(1000, 600); return $"{e.Zone(200, 300)} {e.OnArrow(-1, 200, 300)} {e.OnArrow(-1, 149, 300)} {e.Zone(800, 300)} {e.OnArrow(1, 800, 300)} {e.OnArrow(1, 851, 300)}"; }, "-1 False True 1 False True");
        Eq("edge zones", () => { var e = E(1000, 600); return $"{e.Zone(100, 300)} {e.Zone(500, 300)} {e.Zone(900, 300)} {e.Zone(999, 0)}"; }, "-1 0 1 1");
        Eq("edge reserves", () => { var e = E(1000, 600, 1, 60, 120); return $"{e.RightStart} {e.RightEnd} {e.Zone(950, 300)} {e.Zone(100, 500)} {e.ArrowY}"; }, "750 940 0 0 300");
        Eq("edge arrow above the bottom strip", () => E(1000, 200, 1, 0, 110).ArrowY, 60.0);
        Eq("edge right zone keeps room", () => E(400, 600, 1, 90).ArrowRightStart, 250.0);
        Eq("edge arrow hit", () => { var e = E(1000, 600); return $"{e.OnArrow(1, 900, 300)} {e.OnArrow(1, 900, 100)} {e.OnArrow(-1, 900, 300)}"; }, "True False False");
        Eq("edge swipe decide", () => string.Join(" ", new[] { (-250.0, 0.0), (250, 0), (-100, 0), (-60, -1500), (-60, 1500), (-10, -3000) }.Select(t => UI.Controls.EdgeSwipe.Decide(t.Item1, 1000, t.Item2, 1))), "1 -1 0 1 0 0");
        static CropBox B(int x, int y, int w, int h) => new(x, y, w, h);
        Eq("crop move stays inside", () => $"{CropMath.Move(B(10, 10, 50, 40), -30, 500, 100, 100)}", "0,60,50x40");
        Eq("crop handles", () => string.Join(" ", new[] { CropEdge.Left, CropEdge.Top, CropEdge.Right, CropEdge.Bottom, CropEdge.Left | CropEdge.Top, CropEdge.Right | CropEdge.Bottom }.Select(e => CropMath.Drag(B(20, 20, 40, 40), e, 5, -5, 100, 100))), "25,20,35x40 20,15,40x45 20,20,45x40 20,20,40x35 25,15,35x45 20,20,45x35");
        Eq("crop limits and minimum", () => $"{CropMath.Drag(B(20, 20, 40, 40), CropEdge.Left, 500, 0, 100, 100)} {CropMath.Drag(B(20, 20, 40, 40), CropEdge.Right | CropEdge.Bottom, 500, -500, 100, 100)}", "52,20,8x40 20,20,80x8");
        Eq("crop keeps proportions", () => $"{CropMath.Drag(B(0, 0, 200, 100), CropEdge.Right | CropEdge.Bottom, -100, -10, 200, 100, true)} {CropMath.Drag(B(0, 0, 200, 100), CropEdge.Left | CropEdge.Top, 20, 50, 200, 100, true)}", "0,0,180x90 20,10,180x90");
        Eq("crop even for video", () => $"{CropMath.Even(B(3, 5, 101, 55), 200, 100)} {CropMath.Even(B(0, 0, 853, 479), 853, 479)} {CropMath.Even(B(852, 0, 1, 100), 853, 100)}", "2,4,100x54 0,0,852x478 850,0,2x100");
        Eq("crop turned to source", () => string.Join(" ", new[] { 0, 90, 180, 270 }.Select(r => CropMath.ToSource(B(10, 20, 30, 40), 200, 100, r, false, false))), "10,20,30x40 20,60,40x30 160,40,30x40 140,10,40x30");
        Eq("crop box turned with the picture, all four ways and back", () => string.Join(" ", new[] { 90, 180, 270, -90 }.Select(d => { var t = CropMath.Turned(B(10, 20, 30, 40), 200, 100, d); var (w, h) = d % 180 == 0 ? (200, 100) : (100, 200); return $"{t}>{CropMath.Turned(t, w, h, -d)}"; })),
            "40,10,40x30>10,20,30x40 160,40,30x40>10,20,30x40 20,160,40x30>10,20,30x40 20,160,40x30>10,20,30x40");
        Eq("crop flipped to source", () => $"{CropMath.ToSource(B(10, 20, 30, 40), 200, 100, 0, true, false)} {CropMath.ToSource(B(10, 20, 30, 40), 200, 100, 90, false, true)}", "160,20,30x40 20,10,40x30");
        Eq("crop handle hit", () => string.Join(" ", new[] { (100.0, 100.0), (200.0, 100.0), (300.0, 300.0), (200.0, 200.0), (50.0, 50.0) }.Select(p => CropMath.Hit(p.Item1, p.Item2, 100, 100, 300, 300, 12)?.ToString() ?? "-")), "Left, Top Top Right, Bottom None -");
        Eq("crop copy name", () => { var taken = new HashSet<string> { @"C:\p\a (cropped).jpg", @"C:\p\a (cropped 2).jpg" }; return $"{CropMath.CopyName(@"C:\p\b.png", ".png", taken.Contains)} {CropMath.CopyName(@"C:\p\a.jpg", ".jpg", taken.Contains)}"; }, @"C:\p\b (cropped).png C:\p\a (cropped 3).jpg");
        Eq("crop exif upright", () =>
        {
            // little-endian TIFF: orientation 6 and a thumbnail directory
            var t = new byte[] { (byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 99, 0, 0, 0 };
            CropMetadata.PatchExif(t, 10, 10);
            return $"{t[18]} {t[22]}";
        }, "1 0");
        Eq("crop png crc", () => CropMetadata.Crc("IEND"u8).ToString("X8"), "AE426082");
        var vj = VideoCropPlan.Parse("""{"streams":[{"index":0,"codec_type":"video","codec_name":"hevc","width":1920,"height":1080,"pix_fmt":"yuv420p10le","color_transfer":"arib-std-b67","bit_rate":"8000000","side_data_list":[{"rotation":-90}]},{"index":1,"codec_type":"audio","bit_rate":"128000"},{"index":2,"codec_type":"video","disposition":{"attached_pic":1}}],"format":{"duration":"10.5","bit_rate":"8200000"}}""")!;
        var va = vj with { Turn = 0, Sar = 2, Width = 720, Height = 576, Codec = "h264", PixelFormat = "yuv420p", Transfer = "", BitRate = 1_000_000, Covers = Array.Empty<int>() };
        Eq("video crop probe", () => $"{vj.Index} {vj.Turn} {vj.Deep} {vj.Stored} {vj.Duration} {vj.BitRate} {string.Join(",", vj.Covers)}", "0 270 True (1080, 1920) 10.5 8000000 2");
        Eq("video crop stored box", () => $"{VideoCropPlan.StoredBox(B(101, 51, 401, 301), va)} {VideoCropPlan.StoredBox(B(0, 0, 1080, 1920), vj)}", "50,50,200x300 0,0,1080x1920");
        Eq("video crop encoders", () => $"{string.Join(",", VideoCropPlan.Encoders(vj))} | {VideoCropPlan.Encoders(va)[^1]} {VideoCropPlan.Encoders(va with { Codec = "hevc" }).Length}", "hevc_nvenc,hevc_qsv,hevc_amf | libopenh264 9");
        Eq("video crop bits", () => $"{VideoCropPlan.Bits(va, B(0, 0, 360, 576), "h264_nvenc")} {VideoCropPlan.Bits(va with { Codec = "hevc" }, B(0, 0, 360, 576), "h264_mf")} {VideoCropPlan.Bits(va, B(0, 0, 2, 2), "libopenh264")}", "575000 920000 150000");
        Eq("video crop containers", () => $"{VideoCropPlan.OutExt("a.MOV")} {VideoCropPlan.OutExt("a.avi")} {VideoCropPlan.CopyOnly("a.mkv") == null}", ".MOV .mkv True");
        Eq("video crop args", () => { var a = VideoCropPlan.Args("i.mp4", "o.mp4", va, B(2, 4, 100, 50), "h264_nvenc"); return $"{a[Array.IndexOf(a, "-filter:v:0") + 1]} {a[Array.IndexOf(a, "-c") + 1]} {a.Contains("-color_trc:v:0")} {a[^1]}"; }, "crop=100:50:2:4:exact=1,format=yuv420p copy False o.mp4");
        Eq("video crop turned", () => string.Join(" ", new[] { 0, 90, 180, 270 }.Select(t => { var a = VideoCropPlan.Args("i.mp4", "o.mp4", va, B(2, 4, 100, 50), "h264_nvenc", t); var m = VideoCropPlan.Made(B(2, 4, 100, 50), t); return $"{a[Array.IndexOf(a, "-filter:v:0") + 1]} {m.W}x{m.H}"; })),
            "crop=100:50:2:4:exact=1,format=yuv420p 100x50 crop=100:50:2:4:exact=1,transpose=clock,format=yuv420p 50x100 crop=100:50:2:4:exact=1,hflip,vflip,format=yuv420p 100x50 crop=100:50:2:4:exact=1,transpose=cclock,format=yuv420p 50x100");
        Eq("edge swipe gesture", () =>
        {
            var e = E(1000, 600); var r = new List<string>();
            e.Down(1, 900, 300, 0); r.Add(e.Move(896, 302, 10).ToString()); r.Add(e.Move(690, 310, 400).ToString()); r.Add(e.Up(690, 310, 420, out bool c1) + " " + c1);
            e.Down(-1, 50, 300, 0); e.Move(150, 300, 300); r.Add(e.Up(150, 300, 600, out _).ToString());   // 100 of 1000, slow: snaps back
            e.Down(-1, 50, 300, 0); e.Move(55, 380, 50); r.Add($"{e.Vertical} {e.Up(55, 380, 60, out bool c2)} {c2}");
            e.Down(-1, 50, 300, 0); r.Add(e.Up(52, 301, 90, out bool c3) + " " + c3);
            return string.Join(", ", r);
        }, "False, True, 1 False, 0, True 0 False, 0 True");

        Eq("double-click close section", () =>
        {
            static string A(double w, double h, double s, double x, double y) => UI.Controls.EdgeSwipe.InCloseSection(x, y, w, h, s) ? "y" : "n";
            // big: 25% x 20%; small: at least 96 DIP; tiny: never over a third; 150% scaling counts in DIP
            return A(2000, 1000, 1, 499, 199) + A(2000, 1000, 1, 500, 10) + A(2000, 1000, 1, 10, 200) + A(2000, 1000, 1, -1, 10)
                 + A(320, 400, 1, 95, 95) + A(320, 400, 1, 96, 10) + A(240, 160, 1, 79, 52) + A(240, 160, 1, 80, 10) + A(240, 160, 1, 10, 54)
                 + A(500, 600, 1.5, 143, 143) + A(500, 600, 1.5, 167, 10);
        }, "ynnnynynnyn");
        Eq("next file in the viewer", () =>
        {
            // five places, the third a folder or other non-media: from the ends, over the gap, and alone
            string N(int i, int dir, bool loop, Func<int, bool>? ok = null) => UI.Explorer.ExplorerPane.NextFile(5, i, dir, loop, ok ?? (j => j != 2)).ToString();
            return string.Join(" ", N(4, 1, true), N(0, -1, true), N(4, 1, false), N(0, -1, false), N(1, 1, false), N(3, -1, true),
                N(2, 1, true, j => j == 2), N(-1, 1, true), N(-1, -1, true), UI.Explorer.ExplorerPane.NextFile(1, 0, 1, true, _ => true).ToString());
        }, "0 4 -1 -1 3 1 -1 0 -1 -1");
        // tiles: the split tree (any scale, both gaps), the smallest size, where a drag lands
        Eq("tile shape", () =>
        {
            var l = new UI.Controls.TileLayout();
            var names = new List<string> { "a" };
            string Places() => string.Join(" ", l.Arrange(new(1000, 600), 0, 1).Select((r, i) => $"{names[i]}:{r.X:0},{r.Y:0} {r.Width:0}x{r.Height:0}"));
            names.Insert(l.Split(0, UI.Controls.TileSide.Right), "b");
            names.Insert(l.Split(1, UI.Controls.TileSide.Bottom), "c");
            names.Insert(l.Split(0, UI.Controls.TileSide.Right), "d");   // same direction as the root: joins it
            var first = Places();
            names.RemoveAt(3); names.Insert(l.MoveTile(3, 0, UI.Controls.TileSide.Top), "c");   // c onto a's top
            var moved = Places();
            names.RemoveAt(2); l.Remove(2);
            return $"{first} | {moved} | {Places()}";
        }, "a:0,0 250x600 d:250,0 250x600 b:500,0 500x300 c:500,300 500x300 | c:0,0 250x300 a:0,300 250x300 d:250,0 250x600 b:500,0 500x600 | c:0,0 333x300 a:0,300 333x300 b:333,0 667x600");
        Eq("tile places", () => TileProblems(), "");
        Eq("tile dual pane", () =>
        {
            var l = new UI.Controls.TileLayout(); l.Reset(2);
            var s = new System.Windows.Size(1000, 600);
            string W() => string.Join(" ", l.Arrange(s, 5, 1).Select(r => r.Width));
            var even = W();
            l.Move(l.Dividers(s, 5, 1)[0], -1e6, s, 5, 1, default);   // no smallest size: it closes one up
            return $"{even} | {W()}";
        }, "498 497 | 0 995");
        Eq("tile panel laid out mid-close", () =>
        {
            var p = new UI.Controls.TilePanel();
            p.Show(new System.Windows.UIElement[] { new System.Windows.Controls.Border(), new System.Windows.Controls.Border() });
            p.Layout.Remove(1);   // as CloseTile does, before the next Show
            p.Measure(new(800, 600)); p.Arrange(new(0, 0, 800, 600));
            return "ok";
        }, "ok");
        Eq("tile room", () =>
        {
            string R(UI.Controls.TileLayout l, int at, double w, double h) => l.RoomFor(at, null, new(w, h), 5, 1) is { } s ? $"{s.At}{s.Side}" : "full";
            var one = new UI.Controls.TileLayout();
            var three = new UI.Controls.TileLayout(); three.Split(0, UI.Controls.TileSide.Right); three.Split(1, UI.Controls.TileSide.Bottom);
            // too narrow and too low; else the tile's longer side; b is too small both ways, so the largest
            return $"{R(one, 0, 485, 320)} {R(one, 0, 480, 320)} {R(one, 0, 400, 325)} {R(three, 1, 750, 405)}";
        }, "0Right full 0Bottom 0Bottom");
        Eq("tile drop", () =>
        {
            static string At(System.Windows.Rect[] r, int from, params (double X, double Y)[] p) => string.Join(" ", p.Select(q =>
            {
                var d = UI.Controls.TileLayout.DropAt(r, from, new(q.X, q.Y));
                return $"{(d.Drop == UI.Controls.TileDrop.Edge ? d.Side.ToString() : d.Drop.ToString())}{d.Target}";
            }));
            var two = new[] { new System.Windows.Rect(0, 0, 500, 600), new System.Windows.Rect(500, 0, 500, 600) };
            var one = new[] { new System.Windows.Rect(0, 0, 1000, 600) };
            return At(two, 0, (100, 300), (250, 300), (400, 300), (250, 100), (250, 500), (60, 60), (60, 90), (550, 300), (750, 300), (750, 50), (1200, 300))
                   + " | " + At(one, 0, (290, 300), (310, 300), (500, 10));
        }, "Left0 None-1 Right0 Top0 Bottom0 Top0 Left0 Left1 Swap1 Top1 None-1 | Left0 None-1 Top0");
        Eq("drag onto its own folder", () =>
        {
            static bool A(string target, params string[] f) => Core.Shell.FileOperations.AlreadyThere(f, target);
            return $"{A(@"C:\a", @"C:\a\x", @"c:\A\y")} {A(@"C:\a\", @"C:\a\x")} {A(@"C:\", @"C:\x")} {A(@"C:\b", @"C:\a\x")} {A(@"C:\a", @"C:\a\x", @"C:\b\y")}";
        }, "True True True False False");
        Eq("tile drop top strip", () =>
        {
            var two = new[] { new System.Windows.Rect(0, 0, 450, 600), new System.Windows.Rect(450, 0, 450, 600) };
            string At(int from, double x, double y) { var d = UI.Controls.TileLayout.DropAt(two, from, new(x, y)); return $"{(d.Drop == UI.Controls.TileDrop.Edge ? d.Side.ToString() : d.Drop.ToString())}{d.Target}"; }
            // in the strip, over either tile; just below and just beside it
            return $"{At(0, 450, 31)} {At(1, 400, 10)} {At(0, 500, 32)} {At(0, 299, 10)}";
        }, "Only0 Only1 Top1 Top0");
        Eq("tile player", () =>
        {
            (bool, bool, long) Mine = (true, true, 9), Free = (false, false, 8), Old = (false, true, 1), New = (false, true, 5);
            int P(int limit, params (bool, bool, long)[] p) => UI.Controls.TileLayout.PickPlayer(p, limit);
            return $"{P(9, Free, Mine)} {P(9, New, Free)} {P(9, New, Old)} {P(2, New, Old)} {P(1)} {P(1, New)} {P(1, Mine)}";
        }, "1 1 -1 1 -1 0 0");
        Eq("tile after close", () => string.Join(" ", new[] { (0, 3), (1, 3), (3, 3), (2, 2), (0, 1) }.Select(x => UI.Controls.TileLayout.AfterClose(x.Item1, x.Item2))), "0 1 2 1 0");
        Eq("window title", () => string.Join(" | ", new[] { "v.mp4", "i.PNG", "a.mp3", "d.pdf", "t.txt" }
            .Select(n => UI.Common.WindowTitles.For("Downloads", UI.Common.FileItem.FromPath(@"C:\no such folder\" + n))).Append(UI.Common.WindowTitles.For("Downloads", null))),
            "FileHub Video Player - v.mp4 | FileHub Image Viewer - i.PNG | FileHub Audio Player - a.mp3 | FileHub PDF Viewer - d.pdf | Downloads | Downloads");
        Eq("snap drag press", () =>
        {
            static bool A(int clicks = 1, bool middle = true, bool menu = false, bool zoomed = false, bool alt = false) => UI.Controls.SnapDrag.CanArm(clicks, middle, menu, zoomed, alt);
            return $"{A()} {A(clicks: 2)} {A(middle: false)} {A(menu: true)} {A(zoomed: true)} {A(zoomed: true, alt: true)}";
        }, "True False False False False True");
        Eq("snap drag start", () =>
        {
            string Run(double dx, double dy, double scale = 1)
            {
                var d = new UI.Controls.SnapDrag(); d.Arm(new(100, 100));
                d.Move(new(100 + dx, 100 + dy), scale);
                return d.State.ToString();
            }
            return $"{Run(23, 0)} {Run(-24, 0)} {Run(0, 24)} {Run(0, -24)} {Run(10, 10)} {Run(17, 17)} {Run(30, 0, 1.5)} {Run(0, 36, 1.5)}";
        }, "Armed Dragging Dragging Dragging Armed Dragging Armed Dragging");
        Eq("snap drag cancel", () =>
        {
            var d = new UI.Controls.SnapDrag(); d.Arm(default); d.Cancel();
            var early = $"{d.State} {d.Move(new(99, 0), 1)} {d.Up()}";
            d.Arm(default); d.Move(new(99, 0), 1); d.Cancel();
            return $"{early} {d.State} {d.Move(new(200, 0), 1)} {d.Up()} {d.State}";
        }, "Idle False False Cancelled True True Idle");
        Eq("snap drag zones", () =>
        {
            var r = new[] { new System.Windows.Rect(0, 0, 450, 600), new System.Windows.Rect(450, 0, 450, 600) };
            var strip = UI.Controls.TileLayout.OnlyZone(r);
            string Run(System.Windows.Point press, params System.Windows.Point[] moves)
            {
                var d = new UI.Controls.SnapDrag(); d.Arm(press, strip, r[0]);
                foreach (var p in moves) d.Move(p, 1);
                d.Up();   // the answer must outlive the release: the drop asks then
                var t = UI.Controls.TileLayout.DropAt(r, 0, moves[^1], d.TopCounts, d.SideCounts);
                return $"{(t.Drop == UI.Controls.TileDrop.Edge ? t.Side.ToString() : t.Drop.ToString())}{t.Target}";
            }
            static System.Windows.Point P(double x, double y) => new(x, y);
            // the strip: never left (own tile, then the other's top), left and back, started outside
            var top = $"{Run(P(350, 20), P(390, 20))} {Run(P(440, 20), P(500, 20))} {Run(P(350, 20), P(350, 300), P(390, 20))} {Run(P(200, 300), P(390, 20))}";
            // own sides: from the middle; pressed at one and still there; out and back; on to another; from the top side
            var own = $"{Run(P(225, 300), P(40, 300))} {Run(P(225, 300), P(225, 100))} {Run(P(80, 300), P(30, 300))} {Run(P(80, 300), P(225, 300), P(40, 300))} {Run(P(80, 300), P(410, 300))} {Run(P(225, 60), P(225, 40))} {Run(P(225, 60), P(40, 300))}";
            // pushed further toward the side it was pressed at, it counts; too little, along it or away, it doesn't; in the strip too
            var push = $"{Run(P(80, 300), P(56, 300))} {Run(P(80, 300), P(60, 300))} {Run(P(80, 300), P(80, 360))} {Run(P(80, 300), P(120, 300))} {Run(P(350, 26), P(350, 2))}";
            return $"{top} | {own} | {push}";
        }, "None-1 Top1 Only0 Only0 | Left0 Top0 Left0 Left0 Right0 None-1 Left0 | Left0 None-1 None-1 None-1 Top0");
        Eq("snap keys", () => string.Join(" ", new[] { "snapleft", "snapright" }.Select(id => FileHub.Core.Settings.Shortcuts.Find(id).Default)
            .Select(g => $"{g}:{FileHub.Core.Settings.Shortcuts.All.Count(d => d.Default == g)}")), "Ctrl+Shift+Left:1 Ctrl+Shift+Right:1");
        Eq("settings are kept", SettingsKept, "");
        Eq("settings are written in the background", BackgroundSaves, "");
        Eq("saved paths follow a drive's letter", DriveMoves, "");
        Eq("data folder changes", DataFolderDecisions, "");
        Eq("files at once per kind of drive", FilesAtOnce, "");
        Eq("fast copy and move", FastCopyChecks, "");
        Eq("undo and redo order", HistoryChecks, "");
        Eq("fast delete and Recycle Bin", FastDeleteChecks, "");
        FolderChecks();
        Eq("unzipping", UnzipChecks, "");
        Eq("making archives", ZipMakeChecks, "");
        Eq("archives with passwords", ZipPasswordChecks, "");
        Eq("changing a zip from inside", ZipEditChecks, "");
        Eq("what can be converted to what", ConvertPlans, "");
        Eq("converting", ConvertChecks, "");
        AddressChecks();
        CompareChecks();
        SizingPaneChecks();
        QuickPreviewChecks();
        KeyChecks();
        MenuChecks();
        RawChecks();
        TurnChecks();
        Eq("pasting text or a picture as a file", PasteChecks, "");
        Eq("open log: drive kinds", () => $"{Shell.FileOpenLog.Kind(17, false)}, {Shell.FileOpenLog.Kind(11, true)}, {Shell.FileOpenLog.Kind(7, null)}, {Shell.FileOpenLog.Kind(null, null)}, {Shell.FileOpenLog.Drive(@"\\nas\share\a.txt")}", "NVMe SSD, SATA HDD, USB, unknown, network");
        Eq("open log: a program that ended isn't measured", () => Shell.FileOpenLog.Ready(0, true, 5) + " / " + Shell.FileOpenLog.Ready(0, false, 5), "window not measured (the program ended, likely handed to a running copy) after 5 ms / window ready 5 ms");
        Eq("a phone file dragged out: the window goes on while it's copied", PhoneDragChecks, "");
        Eq("what a paste takes first", () => $"{Core.Shell.PasteAsFile.Choose(true, true, true)}{Core.Shell.PasteAsFile.Choose(false, true, true)}{Core.Shell.PasteAsFile.Choose(false, false, true)}{Core.Shell.PasteAsFile.Choose(false, false, false)}", "ftp-");

        Eq("taskbar system icons each open their own page", () =>
        {
            const string net = UI.Taskbar.TaskbarManager.NetworkIcon, vol = UI.Taskbar.TaskbarManager.VolumeIcon, bat = UI.Taskbar.TaskbarManager.BatteryIcon;
            return string.Join(" ", new[] { net, vol, bat }.SelectMany(k => new[] { false, true }.Select(r => UI.Taskbar.TaskbarManager.SystemTarget(k, r))));
        }, "ms-availablenetworks: ms-settings:network-status ms-settings:sound ms-settings:apps-volume ms-settings:powersleep ms-settings:powersleep");
        Eq("tile sound", () =>
        {
            static int K(params (bool, long)[] t) => UI.Controls.TileRules.KeepSound(t);
            return $"{K()} {K((false, 5), (false, 0))} {K((true, 0), (false, 9))} {K((true, 1), (true, 3), (true, 2))} {K((true, 0), (true, 0))}";
        }, "-1 -1 0 1 0");
        Eq("tile drop guard", () =>
        {
            var g = new UI.Controls.DropGuard();
            long a = 0, b = 0; var r = new List<string>();
            // two playing (a used longest ago): each tick adds these drops
            string T(long da, long db, double secs = 1, bool aPlays = true) => g.Tick(new (object, long, bool, long)[] { ("a", a += da, aPlays, 1), ("b", b += db, true, 2) }, secs)?.ToString() ?? "-";
            r.Add(T(500, 0));                                   // the first look only takes the counts
            r.Add(T(20, 20) + T(20, 20) + T(20, 20));           // 40 a second together for 3 s: the older one
            r.Add(T(20, 20) + T(10, 10) + T(20, 20) + T(20, 20));   // a second under it starts the 3 s again
            r.Add(T(0, 0) + T(50, 0) + T(50, 0, 5) + T(50, 0) + T(50, 0) + T(50, 0));   // so does a stall of FileHub's own
            a = 0; r.Add(T(10, 40) + T(10, 40) + T(10, 40));    // a counter that starts again (next file) isn't a drop
            r.Add(T(0, 90, aPlays: false) + T(0, 90, aPlays: false) + T(0, 90, aPlays: false));   // the last one playing is never paused
            return string.Join(" ", r);
        }, "- --a ---- -----a --a ---");

        Eq("drive file table records", MftRecords, "");

        Eq("windows can open (STA entry point)", () => typeof(Program).GetMethod("Main")!.IsDefined(typeof(STAThreadAttribute), false), true);
        Eq("build copies are test copies", () => string.Join(",", new[] { @"C:\P\FileHub\src\FileHub\bin\Debug\net10.0-windows\win-x64\", @"C:\P\FileHub\.claude\worktrees\a\dist\", @"C:\P\FileHub\", @"D:\Tools\bin\" }.Select(Program.IsBuildCopy)), "True,True,False,False");
        DetailChecks();
        ContentChecks();
        OpenSaveChecks();
        UpdateChecks();
        ScreenSizingChecks();
        SpaceMapChecks();
        Pdf.PdfSelfTest.Run();
        Ocr();
        Merging();

        Lines.Add($"{Lines.Count - _failed} passed, {_failed} failed, {Lines.Count} checks");
        if (!string.IsNullOrEmpty(reportPath)) File.WriteAllLines(reportPath, Lines, new UTF8Encoding(true));
        return _failed == 0 ? 0 : 1;
    }

    /// <summary>A drive listed again and again leaves no dead entries, and the other drive's entries stay as they were.</summary>
    private static string ListedAgainStaysSmall()
    {
        static FileIndex Drive(string root, int files)
        {
            var ix = new FileIndex(16);
            int sub = ix.Add("sub", ix.AddRoot(root), 0, 0, 0, FileAttributes.Directory);
            for (int i = 0; i < files; i++) ix.Add($"file {i}.txt", sub, 1, 0, 0, FileAttributes.Normal);
            return ix;
        }
        var ix = Drive("C:\\", 1000); ix.Merge(Drive("D:\\", 50));
        ix.Remove(ix.FindByPath("D:\\sub\\file 7.txt"));
        for (int n = 1; n <= 5; n++) { ix = ix.Compacted(leaveOut: ix.FindDirectory("C:\\")); ix.Merge(Drive("C:\\", 1000 + n)); }
        string got = $"{ix.Count} {ix.LiveCount} {ix.Roots.Count} {ix.FolderSize(ix.FindDirectory("C:\\"))} {ix.FolderSize(ix.FindDirectory("D:\\"))} "
            + $"{ix.FindByPath("D:\\sub\\file 7.txt")} {ix.PathOf(ix.FindByPath("D:\\sub\\file 8.txt"))} {ix.Children(ix.FindDirectory("C:\\sub")).Length} {ix.MostlyDead}";
        return got == "1058 1058 2 1005 49 -1 D:\\sub\\file 8.txt 1005 False" ? "" : got;
    }

    /// <summary>Folder totals made once must stay right through adds, size changes, removes and renames.</summary>
    private static string FolderSizesFollow()
    {
        var ix = new FileIndex(16);
        int root = ix.AddRoot("C:\\"), a = ix.Add("a", root, 0, 0, 0, FileAttributes.Directory), b = ix.Add("b", a, 0, 0, 0, FileAttributes.Directory);
        int one = ix.Add("one", a, 5, 0, 0, FileAttributes.Normal), two = ix.Add("two", b, 7, 0, 0, FileAttributes.Normal);
        string Now() => $"{ix.FolderSize(root)},{ix.FolderSize(a)},{ix.FolderSize(b)}";
        var got = new List<string> { Now() };
        for (int i = 0; i < 40; i++) ix.Add("more" + i, b, 1, 0, 0, FileAttributes.Normal);   // past the array's size
        got.Add(Now());
        ix.Update(two, 100, 0, FileAttributes.Normal); ix.Rename(one, "uno"); got.Add(Now());
        ix.Remove(one); got.Add(Now());
        ix.Remove(b); got.Add(Now());
        var s = string.Join(" ", got);
        return s == "12,12,7 52,52,47 145,145,140 140,140,140 0,0,0" ? "" : s;
    }

    /// <summary>The file-table parser on hand-made records: a name and its DOS twin, a second hard link and the size in an
    /// overflow record, the fixups, a half-written record.</summary>
    private static string MftRecords()
    {
        static byte[] Resident(int type, byte[] value)
        {
            var a = new byte[24 + (value.Length + 7) / 8 * 8];
            BitConverter.TryWriteBytes(a.AsSpan(0), type); BitConverter.TryWriteBytes(a.AsSpan(4), a.Length);
            BitConverter.TryWriteBytes(a.AsSpan(16), value.Length); a[20] = 24;
            value.CopyTo(a, 24);
            return a;
        }
        static byte[] Name(string name, byte space)   // in the root folder (record 5, sequence 5)
        {
            var v = new byte[66 + name.Length * 2];
            BitConverter.TryWriteBytes(v.AsSpan(0), 5L | 5L << 48); v[64] = (byte)name.Length; v[65] = space;
            Encoding.Unicode.GetBytes(name, v.AsSpan(66));
            return Resident(0x30, v);
        }
        static byte[] Record(int number, int sequence, int flags, int baseRecord, params byte[][] attributes)
        {
            var r = new byte[1024];
            "FILE"u8.CopyTo(r); r[4] = 48; r[6] = 3; r[16] = (byte)sequence; r[20] = 56; r[22] = (byte)flags; r[32] = (byte)baseRecord;
            BitConverter.TryWriteBytes(r.AsSpan(44), number);
            int at = 56;
            foreach (var a in attributes) { a.CopyTo(r, at); at += a.Length; }
            BitConverter.TryWriteBytes(r.AsSpan(at), -1);
            r[48] = 9;   // the update sequence: each stride's last two bytes are kept aside and replaced by it
            for (int i = 1; i <= 2; i++) { r.AsSpan(i * 512 - 2, 2).CopyTo(r.AsSpan(48 + i * 2)); r[i * 512 - 2] = 9; r[i * 512 - 1] = 0; }
            return r;
        }
        long when = new DateTime(2024, 5, 13, 12, 0, 0, DateTimeKind.Utc).Ticks;
        var info = new byte[48];
        BitConverter.TryWriteBytes(info.AsSpan(0), new DateTime(when, DateTimeKind.Utc).ToFileTimeUtc()); info.AsSpan(0, 8).CopyTo(info.AsSpan(8));
        info[32] = 0x20;   // archive
        var data = new byte[64];
        data[0] = 0x80; data[4] = 64; data[8] = 1; data[32] = 64;
        BitConverter.TryWriteBytes(data.AsSpan(48), 123456L);

        var table = new MftReader.Table(32);
        var bad = new List<string>();
        var torn = Record(20, 1, 1, 0, Resident(0x10, info));
        torn[1022] = 1;
        if (table.Add(20, torn)) bad.Add("a torn record passed");
        if (!table.Add(5, Record(5, 5, 3, 0, Resident(0x10, info)))
            || !table.Add(16, Record(16, 1, 1, 0, Resident(0x10, info), Name("Long name.txt", 1), Name("LONGNA~1.TXT", 2)))
            || !table.Add(17, Record(17, 1, 1, 16, Name("a link.txt", 0), data))) bad.Add("a good record refused");
        var ix = table.ToIndex("X:\\", Array.Empty<string>(), default, null);
        var got = string.Join(",", Enumerable.Range(1, ix.Count - 1).Select(i => $"{ix.PathOf(i)} {ix[i].Size} {ix[i].Attributes} {ix[i].Modified == when && ix[i].Created == when}"));
        if (got != "X:\\a link.txt 123456 Archive True,X:\\Long name.txt 123456 Archive True") bad.Add(got);
        return string.Join("; ", bad);
    }

    /// <summary>The pool search must pass every entry a plain comparison matches: ends of names, renames, 2-byte names, chunk ends.</summary>
    private static string PoolFilterMisses()
    {
        var ix = new FileIndex(16);
        int root = ix.AddRoot("C:\\");
        for (int i = 0; i < 60_000; i++) ix.Add("Report " + i + (i % 500 == 0 ? " 한국" : i % 7 == 0 ? " É.TXT" : ".txt"), root, 0, 0, 0, FileAttributes.Normal);
        ix.Rename(7, "moved to the end.zip");
        var texts = new[] { "re", "REPORT", "txt", "t 59999.t", "end.zip", "한국", "59999", "qq", ".zip" };
        var bad = new List<string>();
        foreach (var text in texts)
            foreach (bool matchCase in new[] { false, true })
            {
                var filter = ix.PoolFilter(text, matchCase);
                if (filter == null) continue;   // non-ASCII text or no AVX2: the search reads every name
                var cmp = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                int missed = 0, passed = 0;
                for (int i = 1; i < ix.Count; i++)
                {
                    bool may = filter(in ix[i]);
                    if (may) passed++;
                    if (!may && ix.NameOf(i).Contains(text, cmp)) missed++;
                }
                if (missed > 0) bad.Add($"{text}: missed {missed}");
                if (text == "qq" && passed > 200) bad.Add($"qq passed {passed} (not filtering)");
            }
        return string.Join(", ", bad);
    }

    internal static void Eq<T>(string name, Func<T> actual, T expected)
    {
        string got;
        bool ok;
        try { var v = actual(); ok = EqualityComparer<T>.Default.Equals(v, expected); got = Show(v); }
        catch (Exception e) { ok = false; got = e.GetType().Name + ": " + e.Message; }
        if (!ok) _failed++;
        Lines.Add(ok ? $"PASS {name}: {got}" : $"FAIL {name}: got {got}, expected {Show(expected)}");
    }

    private static string Show<T>(T v) => v is string s ? "\"" + s + "\"" : v?.ToString() ?? "null";

    // whole pixels, everything inside, nothing overlapping and no pixel left over, through a run of splits, moves and
    // removes; a split moves nothing else; dividers pushed to both ends keep the smallest tile
    private static string TileProblems()
    {
        var size = new System.Windows.Size(1537.6, 1537.6 * 9 / 16);
        var min = UI.Controls.TileLayout.MinTile;
        foreach (double scale in new[] { 1, 1.25, 1.5 })
            foreach (double gap in new[] { 0.0, 5 })
            {
                var l = new UI.Controls.TileLayout();
                int most = 1;
                for (int step = 0; step < 60; step++)
                {
                    string at = $"step {step}, {l.Count} tiles, scale={scale} gap={gap}: ";
                    var side = (UI.Controls.TileSide)(step * 3 / 2 % 4);
                    int i = step % l.Count;
                    if (step % 7 == 6 && l.Count > 1) l.Remove(i);
                    else if (step % 5 == 4 && l.Count > 2) { int to = (i + 2) % l.Count; if (to != i && l.Trial(i, to, side, size, gap, scale) != null) l.MoveTile(i, to, side); }
                    else if (l.RoomFor(i, side, size, gap, scale) is { } room)
                    {
                        var before = l.Arrange(size, gap, scale).Where((_, n) => n != room.At).ToList();
                        int added = l.Split(room.At, room.Side);
                        int kept = room.Side is UI.Controls.TileSide.Left or UI.Controls.TileSide.Top ? added + 1 : added - 1;
                        var after = l.Arrange(size, gap, scale).Where((_, n) => n != added && n != kept).ToList();
                        if (before.Zip(after).Any(p => (p.First.TopLeft - p.Second.TopLeft).Length > 1.5 || (p.First.BottomRight - p.Second.BottomRight).Length > 1.5)) return at + "a split moved another tile";
                    }
                    most = Math.Max(most, l.Count);
                    var copy = l.Copy();
                    for (int pass = 0; pass < 3; pass++)
                    {
                        if (pass > 0)
                            for (int d = 0; d < copy.Dividers(size, gap, scale).Count; d++)
                                copy.Move(copy.Dividers(size, gap, scale)[d], pass == 1 ? -1e6 : 1e6, size, gap, scale, min);
                        var tiles = copy.Arrange(size, gap, scale);
                        var all = tiles.Concat(copy.Dividers(size, gap, scale).Select(d => d.Bounds)).Select(r =>
                            new[] { r.Left, r.Top, r.Right, r.Bottom }.Select(v => Math.Abs(v * scale - Math.Round(v * scale)) < 1e-6 ? (long)Math.Round(v * scale) : -1).ToArray()).ToList();
                        long w = (long)Math.Round(size.Width * scale), h = (long)Math.Round(size.Height * scale);
                        if (tiles.Length != l.Count) return at + "count";
                        if (all.Any(r => r[0] < 0 || r[1] < 0 || r[2] > w || r[3] > h)) return at + "not whole pixels inside";
                        if (all.Where((r, n) => all.Skip(n + 1).Any(q => r[0] < q[2] && q[0] < r[2] && r[1] < q[3] && q[1] < r[3])).Any()) return at + "overlap";
                        if (all.Sum(r => (r[2] - r[0]) * (r[3] - r[1])) != w * h) return at + "gap";
                        if (tiles.Any(r => r.Width < min.Width - 2 || r.Height < min.Height - 2)) return at + $"too small (pass {pass})";
                    }
                }
                if (most < 8) return $"only {most} tiles reached";
            }
        return "";
    }

    private static double C(string t) => Calc.TryEval(t, out var v) ? v : double.NaN;
    private static string S(string t) => SizeRange.TryParse(t, out var a, out var b) ? $"{a}..{(b == long.MaxValue ? "max" : b)}" : "false";
    private static string D(string t) => DateRange.TryParse(t, out var a, out var b) ? $"{a}..{b}" : "false";
    private static DateTime L(int y, int m, int d) => new(y, m, d, 0, 0, 0, DateTimeKind.Local);
    // the inclusive tick range DateRange gives for [a, b)
    private static string R(DateTime a, DateTime b) => $"{(a == DateTime.MinValue ? 0 : a.ToUniversalTime().Ticks)}..{(b == DateTime.MaxValue ? long.MaxValue : b.ToUniversalTime().Ticks - 1)}";

    private static string Q(string query, SearchOptions? o = null)
    {
        var root = QueryParser.Parse(query, o ?? new SearchOptions(), Fx.Ix).Root;
        var hits = new List<string>();
        var buf = new char[256];
        for (int i = 0; i < Fx.Ix.Count; i++)
        {
            ref var e = ref Fx.Ix[i];
            string? path = null;
            if (e.Parent >= 0 && root.Match(Fx.Ix, i, ref e, Fx.Ix.Name(in e, buf), ref path)) hits.Add(Fx.Ix.NameOf(i));
        }
        return string.Join(",", hits);
    }

    private static string Sorted(SortKey key, bool desc, (SortKey, bool)? then = null)
    {
        var ids = Enumerable.Range(1, Fx.Ix.Count - 1).ToArray();
        Array.Sort(ids, SearchEngine.MakeComparer(Fx.Ix, key, desc, then is { } t ? new[] { t } : null));
        return string.Join(",", ids.Select(Fx.Ix.NameOf));
    }

    // the packed 8-letter keys never order two names differently from the full comparison (0 = "can't tell")
    private static string NameKeysAgree()
    {
        string[] names = { "abc", "ABD", "file9", "file10", "a", "", "Zeta", "é", "z", "ı", "x_1", "X-1", "photo 2024", "Photo2024", "한국" };
        return string.Join(",", from a in names from b in names
                                let k = SearchEngine.CompareNameKeys(SearchEngine.NameKey(a), SearchEngine.NameKey(b))
                                where k != 0 && Math.Sign(k) != Math.Sign(SearchEngine.CompareNames(a, b))
                                select a + "/" + b);
    }

    /// <summary>The in-memory index the queries run on (made on first use, so a failure shows as failed checks).</summary>
    private static class Fx
    {
        public static readonly FileIndex Ix = new(64);
        public static readonly int Holiday, Resume;

        static Fx()
        {
            long T(int y, int m, int d) => L(y, m, d).AddHours(12).ToUniversalTime().Ticks;
            long old = T(2020, 1, 1);
            int root = Ix.AddRoot(@"C:\");
            int photos = Ix.Add("Photos", root, 0, old, old, FileAttributes.Directory);
            Holiday = Ix.Add("Holiday 2024.JPG", photos, 2L << 20, T(2024, 5, 13), T(2024, 5, 13), FileAttributes.Archive);
            Ix.Add("notes.txt", root, 0, T(2025, 1, 1), old, FileAttributes.Archive);
            Ix.Add("Report final.docx", root, 50 << 10, old, old, FileAttributes.Archive | FileAttributes.Hidden);
            Ix.Add("file9.txt", root, 1024, old, old, FileAttributes.Archive);
            Ix.Add("file10.txt", root, 1024, old, old, FileAttributes.Archive);
            Resume = Ix.Add("Résumé.pdf", photos, 100 << 10, old, old, FileAttributes.Archive);
            Ix.Add("한국.txt", root, 10, old, old, FileAttributes.Archive);
        }
    }
}
