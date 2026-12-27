using System.IO;
using System.IO.Compression;
using System.Text;
using FileHub.Core.Indexing;
using FileHub.Core.Shell;
using Microsoft.Data.Sqlite;

namespace FileHub.Core;

/// <summary>Self-checks for what the content index reads: tiny files made in a temp folder.</summary>
public static partial class SelfTest
{
    private static void ContentChecks()
    {
        string dir = Path.Combine(Path.GetTempPath(), "FileHub-selftest-content-" + Environment.ProcessId);
        try
        {
            Directory.CreateDirectory(dir);
            Eq("office text", () => OfficeChecks(dir), "");
            Eq("archive names", () => ArchiveChecks(dir), "");
            Eq("part of a big text file", () => PartialChecks(dir), "");
            Eq("which files are read", WhichFiles, "");
            Eq("a changing file is read again after longer and longer waits", () => Reread(m => m <= 200), "0 5 15 35 75 135 195 205");
            Eq("a file gone quiet is read 5 minutes later, and the waits start over", () => Reread(m => m <= 21 || m is >= 60 and <= 66), "0 5 15 26 60 65 71");
            Eq("a file saved now and then is read at once", () => Reread(m => m % 30 == 0), "0 30 60 90 120 150 180 210 240");
            Eq("a temporary file is read once it's quiet", () => Reread(m => m <= 2 || m == 40, Path.GetTempPath() + "x.log"), "7 45");
            Eq("a file held by a copy is read right after it", Held, "a");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    private const long Mb = 1 << 20;

    private static string Made(string dir, string name, Encoding? names, params (string part, string text)[] parts)
    {
        string file = Path.Combine(dir, name);
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create, names);
        foreach (var (part, text) in parts)
        {
            using var w = new StreamWriter(zip.CreateEntry(part).Open());
            w.Write(text);
        }
        return file;
    }

    /// <summary>The words of <paramref name="wanted"/> that are missing and of <paramref name="unwanted"/> that are there.</summary>
    private static string Words(string name, string? text, string wanted, string unwanted = "")
    {
        var have = (text ?? "").Split(new[] { ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var bad = wanted.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !have.Contains(w)).Select(w => "-" + w)
            .Concat(unwanted.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(have.Contains).Select(w => "+" + w)).ToList();
        return bad.Count == 0 ? "" : $"{name}: {string.Join(" ", bad)}; ";
    }

    private static string OfficeChecks(string dir)
    {
        static string P(string word) => $"<r><p><t>{word}</t></p></r>";
        string docx = Made(dir, "a.docx", null, ("word/document.xml", P("body")), ("word/header1.xml", P("head")), ("word/footer2.xml", P("foot")),
            ("word/footnotes.xml", P("note")), ("word/endnotes.xml", P("end")), ("word/comments.xml", P("remark")), ("word/styles.xml", P("style")));
        string pptx = Made(dir, "a.pptx", null, ("ppt/slides/slide1.xml", P("slide")), ("ppt/notesSlides/notesSlide1.xml", P("speaker")),
            ("ppt/comments/comment1.xml", P("remark")), ("ppt/slideLayouts/slideLayout1.xml", P("layout")), ("ppt/slideMasters/slideMaster1.xml", P("master")),
            ("ppt/notesMasters/notesMaster1.xml", P("notesmaster")));
        string xlsx = Made(dir, "a.xlsx", null,
            ("xl/worksheets/sheet1.xml", "<worksheet><c><v>12345</v></c><c t=\"inlineStr\"><is><t>inline</t></is></c></worksheet>"),
            ("xl/workbook.xml", "<workbook><sheets><sheet name=\"Forecast\"/></sheets><definedName>hidden</definedName></workbook>"),
            ("xl/sharedStrings.xml", "<sst><si><t>shared</t></si></sst>"), ("xl/comments1.xml", "<comments><t>remark</t></comments>"));
        string bomb = Made(dir, "bomb.docx", null, ("word/document.xml", "<p>first " + string.Concat(Enumerable.Repeat("word ", 1_000_000)) + "</p>"));
        string small = ContentIndexer.ExtractText(bomb, "docx", 1000) ?? "";
        // a word split over two formatting runs is one word; cells and string items stay apart
        static string R(string a) => $"<r><t>{a}</t></r>";
        string cells = $"<tc><p>{R("left")}</p></tc><tc><p>{R("right")}</p></tc>";
        string split = Made(dir, "split.docx", null, ("word/document.xml", $"<d><p>{R("Hel")}{R("lo")}</p><tbl><tr>{cells}</tr></tbl></d>"));
        string slide = Made(dir, "split.pptx", null, ("ppt/slides/slide1.xml", $"<s><p>{R("Pre")}{R("sent")}{R(" ")}{R("day")}</p></s>"));
        string book = Made(dir, "split.xlsx", null, ("xl/sharedStrings.xml", $"<sst><si>{R("Bud")}{R("get")}</si><si><t>first</t></si><si><t>second</t></si></sst>"),
            ("xl/worksheets/sheet1.xml", $"<worksheet><c><is>{R("In")}{R("line")}</is></c><c><is><t>next</t></is></c></worksheet>"));
        return Words("split docx", ContentIndexer.ExtractText(split, "docx", Mb), "Hello left right", "Hel lo")
            + Words("split pptx", ContentIndexer.ExtractText(slide, "pptx", Mb), "Present day", "Pre sent")
            + Words("split xlsx", ContentIndexer.ExtractText(book, "xlsx", Mb), "Budget first second Inline next", "Bud get")
            + Words("docx", ContentIndexer.ExtractText(docx, "docx", Mb), "body head foot note end remark", "style")
            + Words("pptx", ContentIndexer.ExtractText(pptx, "pptx", Mb), "slide speaker remark", "layout master notesmaster")
            + Words("xlsx", ContentIndexer.ExtractText(xlsx, "xlsx", Mb), "Forecast shared inline remark", "12345 hidden")
            + Words("over the limit", small, "first") + (small.Length <= 1000 ? "" : $"not capped: {small.Length}");
    }

    private static string ArchiveChecks(string dir)
    {
        string zip = Made(dir, "a.zip", null, ("Trips/Holiday_Budget-2024.xlsx", "secretinside"));
        string old = Made(dir, "old.cbz", Encoding.Latin1, ("café_menu.txt", "x"));
        string broken = Path.Combine(dir, "broken.zip");
        File.WriteAllText(broken, "not a zip");
        var bad = new StringBuilder();
        string names = ContentIndexer.ExtractText(zip, "zip", 10) ?? "";   // no size limit on the archive, one on the text
        if (names.Length == 0) bad.Append("small limit gave nothing; ");
        names = ContentIndexer.ExtractText(zip, "zip", Mb) ?? "";
        bad.Append(Words("zip", names, "Trips/Holiday_Budget-2024.xlsx", "secretinside"));
        if (!(ContentIndexer.ExtractText(old, "cbz", Mb) ?? "").Contains("menu")) bad.Append("non-UTF-8 name; ");
        if (ContentIndexer.ExtractText(broken, "zip", Mb) != "") bad.Append("broken zip; ");

        // "_", "-" and "." split words in the content index's tokenizer
        using (var c = new SqliteConnection("Data Source=:memory:"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "CREATE VIRTUAL TABLE t USING fts5(body, tokenize='unicode61 remove_diacritics 2'); INSERT INTO t VALUES($b); SELECT count(*) FROM t WHERE t MATCH $q";
            cmd.Parameters.AddWithValue("$b", names);
            cmd.Parameters.AddWithValue("$q", Database.MetaDb.ToFtsQuery("budget holiday 2024"));
            if ((long)cmd.ExecuteScalar()! != 1) bad.Append("words of a name aren't found; ");
        }

        if (!Library.SevenZip.Installed) { if (ContentIndexer.ExtractText(zip, "7z", Mb) != null) bad.Append("without 7-Zip: not null; "); return bad.ToString(); }
        File.WriteAllText(Path.Combine(dir, "Quarterly_Report.txt"), "x");
        void Pack(string to, params string[] more)
        {
            var psi = new System.Diagnostics.ProcessStartInfo(Library.SevenZip.MainPath!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            foreach (var a in new[] { "a", Path.Combine(dir, to), Path.Combine(dir, "Quarterly_Report.txt") }.Concat(more)) psi.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(psi)!;
            p.StandardOutput.ReadToEnd();
            p.WaitForExit(20_000);
        }
        Pack("a.7z"); Pack("locked.7z", "-psecret", "-mhe=on");
        bad.Append(Words("7z", ContentIndexer.ExtractText(Path.Combine(dir, "a.7z"), "7z", Mb), "Quarterly_Report.txt"));
        if (ContentIndexer.ExtractText(Path.Combine(dir, "locked.7z"), "7z", Mb) != "") bad.Append("password-protected 7z; ");
        return bad.ToString();
    }

    private static string PartialChecks(string dir)
    {
        string file = Path.Combine(dir, "big.log");
        File.WriteAllText(file, "start " + "é€😀" + " end", new UTF8Encoding(false));
        var bad = new StringBuilder();
        // bytes: "start " 6, é 2, € 3, 😀 4
        foreach (var (limit, want) in new[] { (7, "start "), (8, "start é"), (10, "start é"), (11, "start é€"), (14, "start é€"), (15, "start é€😀"), (100, "start é€😀 end") })
            if (ContentIndexer.ExtractText(file, "log", limit) is var got && got != want) bad.Append($"{limit} bytes gave \"{got}\"; ");
        return bad.ToString();
    }

    /// <summary>The minutes at which a file that changes at the given minutes gets read, over four hours.</summary>
    private static string Reread(Func<int, bool> changes, string path = @"D:\logs\x.log")
    {
        var times = new RereadTimes(TimeSpan.FromMinutes(5));
        var read = new List<int>();
        for (int m = 0; m <= 240; m++)
        {
            var now = DateTime.UnixEpoch.AddMinutes(m);
            if (!(changes(m) && times.Change(path, now)) && times.Due(now, 10, _ => false).Count == 0) continue;
            times.Done([path], now); read.Add(m);
        }
        return string.Join(" ", read);
    }

    private static string Held()
    {
        var times = new RereadTimes(TimeSpan.FromMinutes(5));
        var now = DateTime.UnixEpoch;
        times.Hold("a", now);
        return string.Join(",", times.Due(now, 10, _ => true).Concat(times.Due(now.AddSeconds(1), 10, _ => false)));
    }

    private static string WhichFiles()
    {
        var bad = new StringBuilder();
        var listed = new HashSet<string>(new[] { "txt", "pdf", "zip" }, StringComparer.OrdinalIgnoreCase);
        void Is(string ext, long size, ContentIndexer.Reading want, FileAttributes attributes = FileAttributes.Archive)
        {
            var got = ContentIndexer.WhatToRead(listed, ext, size, attributes, Mb);
            if (got != want) bad.Append($".{ext} {size}: {got}; ");
        }
        const ContentIndexer.Reading no = ContentIndexer.Reading.No, yes = ContentIndexer.Reading.Listed, sniff = ContentIndexer.Reading.Sniffed;
        Is("TXT", 50 * Mb, yes); Is("zip", 900 * Mb, yes); Is("pdf", 100 * Mb, yes); Is("pdf", 300 * Mb, no);
        Is("", 10, sniff); Is("myformat", 10, sniff); Is("", 0, no);
        Is("exe", 10, no); Is("JPG", 10, no); Is("sqlite", 10, no); Is("vhdx", 10, no); Is("tar", 10, no);
        Is("log", 10, no);   // a default type taken off the list stays off
        Is("", 10, no, FileAttributes.Offline); Is("zip", 10, no, FileAttributes.Offline); Is("txt", 10, yes, FileAttributes.Offline);
        foreach (var (path, skipped) in new[] { (@"D:\stuff\notes\README", false), (@"D:\code\app\.git\HEAD", true), (@"D:\code\app\node_modules\x\LICENSE", true),
                     (Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\x", true), (Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) + @"\x\y", true),
                     (@"D:\Temp\FileHub-zip\ab12cd34\secret.jpg", true), (@"D:\Temp\FileHub-zipped\x", false) })
            if (ContentIndexer.InSkippedPlace(path) != skipped) bad.Append(path + "; ");
        // taken out of an archive, maybe one with a password: types on the list aren't read there either
        if (!Shell.ZipFolder.IsTemp(@"C:\Users\LONGNA~1\AppData\Local\Temp\filehub-ZIP\ab12cd34\1\secret.txt") || Shell.ZipFolder.IsTemp(@"D:\FileHub-zip.txt")) bad.Append("archive temp; ");
        string binary = "MZ\u0001\u0002\u0003\u0004 text", text = "#!/bin/sh\r\n\techo héllo\f";
        if (ContentIndexer.LooksLikeText(Encoding.UTF8.GetBytes(binary), true) || !ContentIndexer.LooksLikeText(Encoding.UTF8.GetBytes(text), true)
            || ContentIndexer.LooksLikeText(new byte[] { 65, 0, 66 }, true) || !ContentIndexer.LooksLikeText(new byte[] { 0xFF, 0xFE, 65, 0 }, true)) bad.Append("sniff; ");
        return bad.ToString();
    }
}
