using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace FileHub.Core.Pdf;

/// <summary>--selftest's checks of the page manager: moving and splitting as plain logic, then new files made by the real
/// helper from a page tree that hands its size, turn and fonts down, and a change applied, undone and saved in the viewer.</summary>
internal static partial class PdfSelfTest
{
    private static void PagesLogic()
    {
        static string Move(int at, params int[] picked) => string.Concat(PdfPages.Move("abcdef".ToList(), picked, at));
        SelfTest.Eq("pdf moving several pages keeps their order", () => $"{Move(0, 4, 2)} {Move(6, 0, 2)} {Move(3, 0, 5)} {Move(3, 2, 3)} {Move(2, 1)}", "ceabdf bdefac bcafde abcdef abcdef");
        static string Split(string text, int count) => PdfPages.Split(text, count) is { } parts ? string.Join("|", parts.Select(p => string.Join(",", p.Select(i => i + 1)))) : "no";
        SelfTest.Eq("pdf split reads a number or ranges", () => $"{Split("2", 5)} {Split("1-3, 5", 5)} {Split("5", 5)} {Split("0", 5)} {Split("1-9", 5)} {Split("x", 5)}", "1,2|3,4|5 1,2,3|5 no no no no");
    }

    /// <summary>Four pages in two branches: the first branch hands down size, turn and font. A field with a parent on page 2
    /// and a note there; a plain field on page 1; an outline entry to page 2.</summary>
    private static byte[] Tree()
    {
        static string Page(int parent, int content, string more = "") => $"<< /Type /Page /Parent {parent} 0 R /Contents {content} 0 R {more} >>";
        static string Says(string text) => Stream("", $"BT /F1 12 Tf 20 20 Td ({text}) Tj ET");
        const string font = "/Resources << /Font << /F1 9 0 R >> >>";
        return Build(new[]
        {
            /* 1 */ "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [14 0 R 16 0 R] >> /Outlines 18 0 R >>",
            /* 2 */ "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 4 >>",
            /* 3 */ $"<< /Type /Pages /Parent 2 0 R /Kids [5 0 R 6 0 R] /Count 2 /MediaBox [0 0 300 400] /Rotate 90 {font} >>",
            /* 4 */ "<< /Type /Pages /Parent 2 0 R /Kids [7 0 R 8 0 R] /Count 2 >>",
            /* 5 */ Page(3, 10, "/Annots [16 0 R]"),
            /* 6 */ Page(3, 11, "/Annots [15 0 R 17 0 R]"),
            /* 7 */ Page(4, 12, $"/MediaBox [0 0 612 792] {font}"),
            /* 8 */ Page(4, 13, $"/MediaBox [0 0 500 500] {font}"),
            /* 9 */ "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            /* 10 */ Says("one"), /* 11 */ Says("second"), /* 12 */ Says("third page"), /* 13 */ Says("the fourth page"),
            /* 14 */ "<< /FT /Tx /T (grp) /V (HIDEMEVALUE) /Kids [15 0 R] >>",
            /* 15 */ "<< /Type /Annot /Subtype /Widget /F 4 /Parent 14 0 R /P 6 0 R /Rect [10 100 200 120] >>",
            /* 16 */ "<< /Type /Annot /Subtype /Widget /F 4 /FT /Tx /T (keep) /V (stays) /P 5 0 R /Rect [10 100 200 120] >>",
            /* 17 */ "<< /Type /Annot /Subtype /Text /Rect [10 200 30 220] /Contents (HIDEMENOTE) >>",
            /* 18 */ "<< /Type /Outlines /First 19 0 R /Last 19 0 R /Count 1 >>",
            /* 19 */ "<< /Title (second) /Parent 18 0 R /Dest [6 0 R /Fit] >>",
        });
    }

    /// <summary>Every page's size and words, then every field: what a file made of pages holds.</summary>
    private static string Holds(string file, string? password = null)
    {
        using var s = new Session(file, password);
        if (s.Next() is not (float W, float H)[] sizes) return "not opened";
        var f = s.NextForm();
        var pages = sizes.Select((size, i) => $"{size.W:0}x{size.H:0} {(PageText(s, i) is { } t ? string.Join(" ", string.Concat(t.Codes.Select(char.ConvertFromUtf32)).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) : "?")}");
        return string.Join("; ", pages) + " | " + string.Join(" ", f?.Info.Widgets.Select(w => $"{w.Name}={w.Value}@{w.Page + 1}") ?? Array.Empty<string>());
    }

    private static void ManagePages(string dir)
    {
        string tree = Path.Combine(dir, "tree.pdf"), made = Path.Combine(dir, "made.pdf"), form = Path.Combine(dir, "other form.pdf");
        File.WriteAllBytes(tree, Tree());
        File.WriteAllBytes(form, FormSample());
        static PdfPageItem P(int page, int turn = 0, int source = 0) => new(source, page, turn);
        string Make(PdfPageItem[] pages, string[]? sources = null, string password = "")
        {
            var (bytes, expected, error) = PdfClient.Build(sources ?? new[] { tree }, pages, password);
            if (bytes == null) return error;
            File.WriteAllBytes(made, bytes);
            return PdfClient.Check(made, password, expected) == expected ? Holds(made, password.Length > 0 ? password : null) : "reads back differently";
        }

        SelfTest.Eq("pdf pages in a new order keep their size, words and fields", () => Make(new[] { P(3), P(1), P(0), P(2) }),
            "500x500 the fourth page; 400x300 second; 400x300 one; 612x792 third page | grp=HIDEMEVALUE@2 keep=stays@3");
        SelfTest.Eq("pdf a removed page takes its fields", () => Make(new[] { P(0), P(2), P(3) }), "400x300 one; 612x792 third page; 500x500 the fourth page | keep=stays@1");
        SelfTest.Eq("pdf and nothing of it is left in the file", () =>
        {
            var text = Encoding.Latin1.GetString(File.ReadAllBytes(made));
            return $"{text.Contains("HIDEMEVALUE")} {text.Contains("HIDEMENOTE")} {text.Contains("stays")}";
        }, "False False True");
        SelfTest.Eq("pdf turned pages", () => Make(new[] { P(0, 1), P(2, 1), P(3) }), "300x400 one; 792x612 third page; 500x500 the fourth page | keep=stays@1");
        SelfTest.Eq("pdf blank and picture pages", () => Make(new[] { new PdfPageItem(-1, 0, 0, 200, 100), P(0), new PdfPageItem(-1, 0, 1, 200, 100, new PdfPagePicture(new byte[] { 0, 0, 255, 255, 0, 255, 0, 128 }, 2, 1, 2, 1)) }),
            "200x100 ; 400x300 one; 100x200  | keep=stays@2");
        SelfTest.Eq("pdf an added form becomes plain pages", () => Make(new[] { P(1), P(0, 0, 1), P(1, 0, 1) }, new[] { tree, form }),
            "400x300 second; 612x792 Ant Bee Cat keep; 612x792  | grp=HIDEMEVALUE@1");
        string plain = Path.Combine(dir, "plain.pdf");
        File.WriteAllBytes(plain, Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(Tree()).Replace("/AcroForm", "/NoAcForm").Replace("/Subtype /Widget", "/Subtype /Square")));
        SelfTest.Eq("pdf an added form keeps what the tree handed down", () => Make(new[] { P(0), P(0, 0, 1), P(1, 0, 1) }, new[] { form, tree }).Split('|')[0],
            "612x792 ; 400x300 one stays; 400x300 second HIDEMEVALUE ");
        SelfTest.Eq("pdf an added plain file keeps it too", () => Make(new[] { P(0), P(0, 0, 1) }, new[] { plain, plain }), "400x300 one; 400x300 one | ");
        SelfTest.Eq("pdf no pages is refused", () => Make(Array.Empty<PdfPageItem>()), "A PDF needs at least one page");

        string locked = Path.Combine(dir, "locked pages.pdf");
        File.WriteAllBytes(locked, LockedSample());
        SelfTest.Eq("pdf a protected file's pages change and it stays protected", () =>
        {
            string holds = Make(new[] { new PdfPageItem(-1, 0, 0, 100, 100), P(0) }, new[] { locked }, "open");
            using var s = new Session(made);
            return $"{holds} {s.Next()}";
        }, "100x100 ; 612x792 locked words |  Password");

        // in the viewer: one change, undone, redone, kept as a draft, saved
        PdfDrafts.TestRoot = Path.Combine(dir, "data pages");
        try
        {
            var paged = new BlockingCollection<(float W, float H)[]>();
            string Sizes() => paged.TryTake(out var p, SelfTest.Stuck) ? string.Join(" ", p.Select(x => $"{x.W:0}x{x.H:0}")) : "no answer";
            var (bytes, expected, _) = PdfClient.Build(new[] { tree }, new[] { P(3), P(0) }, "");
            using (var s = new Session(tree))
            {
                s.Client.Paged = p => paged.Add(p);
                s.Next(); s.NextForm();
                var done = new BlockingCollection<string>();
                string Replace(byte[] basedOn) { s.Client.Replace(basedOn, bytes!, expected, done.Add); return done.TryTake(out var a, SelfTest.Stuck) ? a : "no answer"; }
                SelfTest.Eq("pdf pages made from an older version are refused", () => Replace(new byte[32]).Contains("changed since"), true);
                SelfTest.Eq("pdf new pages are applied", () => $"{Replace(SHA256.HashData(Tree()))} {Sizes()} {s.NextForm()?.Info.Widgets.Count}", " 500x500 400x300 1");
                SelfTest.Eq("pdf and undone", () => { s.Client.Undo(); return $"{Sizes()} {s.NextForm()?.Info.Widgets.Count}"; }, "400x300 400x300 612x792 500x500 2");
                SelfTest.Eq("pdf and redone", () => { s.Client.Redo(); return $"{Sizes()} {s.NextForm()?.Info.Widgets.Count}"; }, "500x500 400x300 1");
                Close(s, tree);
            }
            using (var s = new Session(tree))
            {
                s.Client.Paged = p => paged.Add(p);
                s.Next();
                SelfTest.Eq("pdf unsaved pages come back", () => $"{Sizes()} {s.NextForm()?.Info.Widgets.Count}", "500x500 400x300 1");
                var doc = PdfDocs.Find(tree)!;
                SelfTest.Eq("pdf a signed file's changed pages never go over it", () => { doc.Signatures = 1; var r = SaveNow(s, tree).Result; doc.Signatures = 0; return r; }, PdfSaveResult.Failed);
                SelfTest.Eq("pdf and save", () => SaveNow(s, tree).Result, PdfSaveResult.Saved);
                Close(s, tree);
            }
            SelfTest.Eq("pdf the saved file has the new pages", () => Holds(tree), "500x500 the fourth page; 400x300 one | keep=stays@2");
        }
        finally { PdfDrafts.TestRoot = null; }
    }
}
