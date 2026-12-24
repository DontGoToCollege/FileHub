using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace FileHub.Core.Pdf;

/// <summary>--selftest's checks of forms and saving: totals, number formats, the XFA key, the undo history, drafts and
/// backups as plain logic, then filling, saving and every way a save can fail, through the real helper on PDFs made here.</summary>
internal static partial class PdfSelfTest
{
    private static void FormLogic()
    {
        SelfTest.Eq("pdf total script", () => PdfCalc.Sum("AFSimple_Calculate(\"SUM\", new Array (\"a.0\",  \"b (x)\"));") is { } s ? s.Kind + ":" + string.Join("|", s.Fields) : null, "SUM:a.0|b (x)");
        SelfTest.Eq("pdf total script, one string", () => PdfCalc.Sum("AFSimple_Calculate(\"AVG\", \"one, two\")") is { } s ? s.Kind + ":" + string.Join("|", s.Fields) : null, "AVG:one|two");
        SelfTest.Eq("pdf other scripts aren't totals", () => PdfCalc.Sum("AFSimple_Calculate(\"SUM\", new Array(\"a\")); app.alert(1);") == null && PdfCalc.Sum("event.value = 1;") == null
            && PdfCalc.NumberFormat("AFDate_FormatEx(\"mm/dd/yyyy\")") == null && !PdfCalc.IsNumberKeystroke("AFDate_KeystrokeEx(\"m/d\")"), true);
        var money = PdfCalc.NumberFormat("AFNumber_Format(2, 0, 2, 0, \"\\u20ac\", true);")!;
        SelfTest.Eq("pdf number format", () => $"{PdfCalc.Format(1234567.005m, money)} {PdfCalc.Format(-3, money)}", "€1,234,567.01 (€3.00)");
        SelfTest.Eq("pdf number format, comma point", () => PdfCalc.Format(1234.5m, new(1, 2, 0, "", false)), "1.234,5");
        SelfTest.Eq("pdf numbers read", () => string.Join(" ", new[] { "1,234.50", "€1,234", "(12)", "3,5", "", "abc", "1.234,5" }
            .Select((t, i) => PdfCalc.Parse(t, i == 1 ? money : i == 6 ? new(2, 2, 0, "", false) : null)?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-")), "1234.50 1234 -12 3.5 - - 1234.5");
        SelfTest.Eq("pdf totals", () => string.Join(" ", new[] { "SUM", "PRD", "AVG", "MIN", "MAX" }.Select(k => PdfCalc.Raw(PdfCalc.Calculate(k, new[] { "6", "", "3" }) ?? -1))) + (PdfCalc.Calculate("SUM", new[] { "", " " }) == null ? " empty" : ""), "9 0 3 0 6 empty");
        SelfTest.Eq("pdf total names", () => $"{PdfCalc.Names("row", "row.0")} {PdfCalc.Names("row", "row")} {PdfCalc.Names("row", "rows")}", "True True False");

        byte[] pdf = Encoding.Latin1.GetBytes("<</AcroForm<</XFA[1 0 R]/Perms 2 0 R/XFAx 1>>/V(/XFA \\) /Perms)/T<2F584641>>>\nstream\n/XFA /Perms\nendstream\n%/XFA\n/XFA 3 0 R");
        var copy = (byte[])pdf.Clone();
        SelfTest.Eq("pdf xfa key renamed only as a key", () => $"{PdfForms.DropXfa(copy, 0, true)} {Encoding.Latin1.GetString(copy).Replace('\n', ' ')}",
            "3 <</AcroForm<</XF_[1 0 R]/Perm_ 2 0 R/XFAx 1>>/V(/XFA \\) /Perms)/T<2F584641>>> stream /XFA /Perms endstream %/XFA /XF_ 3 0 R");
        SelfTest.Eq("pdf xfa rename leaves what's before", () => { var c = (byte[])pdf.Clone(); PdfForms.DropXfa(c, 40, false); return c.AsSpan(0, 40).SequenceEqual(pdf.AsSpan(0, 40)) && c.Length == pdf.Length; }, true);

        string Xref(string s) => Encoding.Latin1.GetString(PdfForms.CompleteXref(Encoding.Latin1.GetBytes(s))).Replace('\n', ' ');
        SelfTest.Eq("pdf xref stream gets its type", () => Xref("AB\n1 0 obj <</Root 2 0 R/W[0 4 1]>>stream\nx\nendstream\nstartxref\n3\n%%EOF"), "AB 1 0 obj <</Type/XRef/Root 2 0 R/W[0 4 1]>>stream x endstream startxref 3 %%EOF");
        SelfTest.Eq("pdf a typed one and a table are left", () => Xref("xref\ntrailer<<>>\nstartxref\n0\n%%EOF"), "xref trailer<<>> startxref 0 %%EOF");

        var doc = new PdfDoc("x", new byte[] { 1 }, new byte[32], "0");
        doc.Push(new(new byte[] { 2 }, false, "1"));
        doc.Push(new(new byte[] { 3 }, false, "2"));
        SelfTest.Eq("pdf undo and redo", () => { doc.Undo(); var a = doc.Current.Expected; doc.Redo(); var b = doc.Current.Expected; doc.Undo(); doc.Push(new(new byte[] { 4 }, false, "3")); return $"{a} {b} {doc.CanRedo} {string.Join(",", doc.Bytes())}"; }, "1 2 False 1,4");
        SelfTest.Eq("pdf discard goes back to what's on disk", () => { doc.MarkSaved(doc.Current, new byte[32]); doc.Push(new(new byte[] { 5 }, false, "4")); bool was = doc.Dirty; doc.Discard(); return $"{was} {doc.Dirty} {doc.Current.Expected}"; }, "True False 3");
        SelfTest.Eq("pdf history is capped, the original and the saved stay", () =>
        {
            for (int i = 0; i < 80; i++) doc.Push(new(new byte[] { 9 }, false, "n" + i));
            int steps = doc.Steps;
            while (doc.Undo()) { }
            var first = doc.Current.Expected;
            doc.Discard();
            return $"{steps} {first} {doc.Dirty}";
        }, $"{PdfDoc.MaxSteps} 0 False");
    }

    /// <summary>A form of every kind of field on two pages. With <paramref name="xfa"/> it has an XFA layer too.</summary>
    private static byte[] FormSample(bool xfa = false)
    {
        static string Js(string s) => $"<< /S /JavaScript /JS ({s}) >>";
        const string box = "/Type /Annot /Subtype /Widget /F 4";
        static string Text(string name, int y, string more = "") => $"<< {box} /P 3 0 R /FT /Tx /T ({name}) /Rect [100 {y} 300 {y + 20}] /DA (/Helv 12 Tf 0 g) {more} >>";
        static string Picture(string content) => Stream("/Type /XObject /Subtype /Form /BBox [0 0 20 20]", content);
        static string Button(string more, int x, string state) => $"<< {box} /P 3 0 R {more} /Rect [{x} 300 {x + 20} 320] /AS /Off /AP << /N << /{state} 21 0 R /Off 22 0 R >> >> >>";
        string money = Js("AFNumber_Format(2, 0, 0, 0, \"$\", true);");
        return Build(new[]
        {
            /* 1 */ $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R 6 0 R 7 0 R 8 0 R 9 0 R 10 0 R 11 0 R 12 0 R 15 0 R 16 0 R 17 0 R 18 0 R 19 0 R 26 0 R 27 0 R] /DR << /Font << /Helv 20 0 R >> >> /DA (/Helv 0 Tf 0 g) {(xfa ? "/XFA [(preamble) 23 0 R]" : "")} >> >>",
            /* 2 */ "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
            /* 3 */ "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Annots [5 0 R 6 0 R 7 0 R 8 0 R 9 0 R 10 0 R 11 0 R 13 0 R 14 0 R 15 0 R 16 0 R 17 0 R 18 0 R 24 0 R 26 0 R 27 0 R] >>",
            /* 4 */ "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Annots [25 0 R] >>",
            /* 5 */ Text("name", 700),
            /* 6 */ Text("comb", 670, "/Ff 16777216 /MaxLen 6"),
            /* 7 */ Text("notes", 610, "/Ff 4096"),
            /* 8 */ Text("price", 580, $"/AA << /K {Js("AFNumber_Keystroke(2, 0, 0, 0, \"\", false);")} /F {money} >>"),
            /* 9 */ Text("count", 550),
            /* 10 */ Text("total", 520, $"/Ff 1 /AA << /F {money} /C {Js("AFSimple_Calculate(\"SUM\", new Array (\"price\", \"count\"));")} >>"),
            /* 11 */ Button("/FT /Btn /T (agree)", 100, "Yes"),
            /* 12 */ "<< /FT /Btn /Ff 49152 /T (pick) /Kids [13 0 R 14 0 R] >>",
            /* 13 */ Button("/Parent 12 0 R", 150, "One"),
            /* 14 */ Button("/Parent 12 0 R", 180, "Two"),
            /* 15 */ $"<< {box} /P 3 0 R /FT /Ch /Ff 131072 /T (colour) /Opt [(Red) (Green) (Blue)] /Rect [100 450 300 470] /DA (/Helv 12 Tf 0 g) >>",
            /* 16 */ $"<< {box} /P 3 0 R /FT /Ch /Ff 2097152 /T (many) /Opt [(Ant) (Bee) (Cat)] /Rect [100 370 300 440] /DA (/Helv 12 Tf 0 g) >>",
            /* 17 */ Text("locked", 240, "/Ff 1 /V (keep)"),
            /* 18 */ Text("dated", 210, $"/AA << /F {Js("AFDate_FormatEx(\"mm/dd/yyyy\");")} >>"),
            /* 19 */ "<< /FT /Tx /T (shared) /DA (/Helv 12 Tf 0 g) /Kids [24 0 R 25 0 R] >>",
            /* 20 */ "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            /* 21 */ Picture("0 0 0 rg 4 4 12 12 re f"),
            /* 22 */ Picture(""),
            /* 23 */ Stream("", "<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\"/>"),
            /* 24 */ $"<< {box} /P 3 0 R /Parent 19 0 R /Rect [100 160 300 180] >>",
            /* 25 */ $"<< {box} /P 4 0 R /Parent 19 0 R /Rect [100 700 300 720] >>",
            /* 26 */ $"<< {box} /P 3 0 R /FT /Ch /Ff 393216 /T (city) /Opt [(Ayr) (Bath)] /Rect [100 130 300 150] /DA (/Helv 12 Tf 0 g) >>",
            /* 27 */ Text("pin", 100, "/Ff 8192"),
        });
    }

    private static string Hash(string file)
    {
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(s))[..16];
    }

    /// <summary>Closes a viewer and waits until it has let go of the file.</summary>
    private static void Close(Session s, string path)
    {
        s.Dispose();
        LetGo(path);
    }

    private static void LetGo(string path) => SpinWait.SpinUntil(() => PdfDocs.Find(path)?.Owner == null, SelfTest.Stuck);

    private static PdfFormState? Form(Session s) => s.NextForm();

    private static PdfWidget Field(PdfFormState f, string name, int which = 0) => f.Info.Widgets.Where(w => w.Name == name).ElementAt(which);

    private static PdfFormState? Type(Session s, PdfFormState f, string name, string text)
    {
        var w = Field(f, name);
        s.Client.Edit(new(PdfEditKind.Text, w.Page, w.Index, text));
        return Form(s);
    }

    private static PdfFormState? Tick(Session s, PdfFormState f, string name, int which = 0)
    {
        var w = Field(f, name, which);
        s.Client.Edit(new(PdfEditKind.Toggle, w.Page, w.Index));
        return Form(s);
    }

    private static PdfFormState? Pick(Session s, PdfFormState f, string name, params int[] choices)
    {
        var w = Field(f, name);
        s.Client.Edit(new(PdfEditKind.Choose, w.Page, w.Index, "", choices));
        return Form(s);
    }

    private static string Values(PdfFormState? f) => f == null ? "no answer" : string.Join(" ", f.Info.Widgets.OrderBy(w => w.Name, StringComparer.Ordinal).ThenBy(w => w.Page).ThenBy(w => w.Index)
        .Select(w => w.Type is PdfFieldType.CheckBox or PdfFieldType.Radio ? $"{w.Name}:{(w.Checked ? "x" : "-")}"
            : w.MultiSelect ? $"{w.Name}:{string.Concat(w.Selected.Select(x => x ? "x" : "-"))}" : $"{w.Name}:{w.Value.Replace("\r", "/")}"));

    private static (PdfSaveResult Result, string Message) SaveNow(Session s, string target, bool overwrite = false)
    {
        var done = new System.Collections.Concurrent.BlockingCollection<(PdfSaveResult, string)>();
        s.Client.Save(target, overwrite, (r, m) => done.Add((r, m)));
        var answer = done.TryTake(out var a, SelfTest.Stuck) ? a : (PdfSaveResult.Failed, "no answer");
        s.SkipForms();
        return answer;
    }

    private static void FormsAndSave(string dir)
    {
        PdfDrafts.TestRoot = Path.Combine(dir, "data");
        try { Fill(dir); SaveFailures(dir); Xfa(dir); Locked(dir); LaterEdits(dir); }
        finally { PdfDrafts.TestRoot = null; }
    }

    private static void Fill(string dir)
    {
        string file = Path.Combine(dir, "form é.pdf");
        File.WriteAllBytes(file, FormSample());
        string original = Hash(file);
        var before = File.ReadAllBytes(file);
        string filled;
        using (var s = new Session(file))
        {
            s.Next();
            var f = Form(s);
            SelfTest.Eq("pdf form fields", () => Values(f), "agree:- city: colour: comb: count: dated: locked:keep many:--- name: notes: pick:- pick:- pin: price: shared: shared: total:");
            if (f == null) return;
            SelfTest.Eq("pdf form kinds", () => $"{f.FormType} {f.Info.OtherScripts} {Field(f, "total").Fillable} {Field(f, "locked").Fillable} {Field(f, "many").MultiSelect} {Field(f, "comb").MaxLen}", "1 True False False True 6");
            f = Type(s, f, "name", "Ünïcode Привет")!;
            SelfTest.Eq("pdf typed text", () => Field(f, "name").Value, "Ünïcode Привет");
            f = Type(s, f, "comb", "123456789")!;
            SelfTest.Eq("pdf length limit is kept and said", () => $"{Field(f, "comb").Value} {f.Note}", "123456 Only the first 6 characters fit");
            f = Type(s, f, "notes", "one\r\ntwo")!;
            SelfTest.Eq("pdf two lines", () => Field(f, "notes").Value.Replace("\r\n", "\r"), "one\rtwo");
            var refused = Type(s, f, "price", "twelve")!;
            SelfTest.Eq("pdf number field refuses words", () => $"{refused.Refused}; {Field(refused, "price").Value}", "This field takes numbers only; ");
            f = Type(s, f, "price", "1,234.5")!;
            SelfTest.Eq("pdf number keeps the plain value and totals it", () => $"{Field(f, "price").Value} {Field(f, "total").Value}", "1234.5 1234.5");
            f = Type(s, f, "count", "0.25")!;
            SelfTest.Eq("pdf total follows", () => Field(f, "total").Value, "1234.75");
            f = Tick(s, f, "agree")!;
            f = Tick(s, f, "pick", 1)!;
            SelfTest.Eq("pdf checkbox and radio", () => $"{Field(f, "agree").Checked} {Field(f, "pick").Checked} {Field(f, "pick", 1).Checked}", "True False True");
            f = Tick(s, f, "pick", 0)!;
            SelfTest.Eq("pdf radio moves", () => $"{Field(f, "pick").Checked} {Field(f, "pick", 1).Checked}", "True False");
            f = Pick(s, f, "colour", 2)!;
            f = Pick(s, f, "many", 0, 2)!;
            SelfTest.Eq("pdf drop-down and list", () => $"{Field(f, "colour").Value} {string.Concat(Field(f, "many").Selected.Select(x => x ? "x" : "-"))}", "Blue x-x");
            f = Type(s, f, "city", "Oslo")!;
            SelfTest.Eq("pdf a drop-down that takes typing", () => $"{Field(f, "city").EditableCombo} {Field(f, "city").Value}", "True Oslo");
            f = Pick(s, f, "city", 1)!;
            SelfTest.Eq("pdf and choosing", () => Field(f, "city").Value, "Bath");
            f = Type(s, f, "pin", "4321")!;
            SelfTest.Eq("pdf password box", () => $"{Field(f, "pin").Password} {Field(f, "pin").Value}", "True 4321");
            f = Type(s, f, "shared", "both")!;
            SelfTest.Eq("pdf same name on two pages", () => $"{Field(f, "shared").Value} {Field(f, "shared", 1).Value}", "both both");
            var ticked = Type(s, f, "name", "ok ✓")!;
            SelfTest.Eq("pdf a character that draws blank is reported", () => ticked.Note.Contains('✓') && Field(ticked, "name").Value == "ok ✓", true);
            s.Client.Undo();
            f = Form(s)!;
            SelfTest.Eq("pdf undo", () => Field(f, "name").Value, "Ünïcode Привет");
            s.Client.Redo(); f = Form(s)!;
            SelfTest.Eq("pdf redo", () => Field(f, "name").Value, "ok ✓");
            s.Client.Undo(); f = Form(s)!;
            filled = Values(f);
            SelfTest.Eq("pdf unsaved: the file is untouched and there's a draft", () => $"{Hash(file) == original} {PdfDocs.IsDirty(file)} {PdfDrafts.Exists(file)}", "True True True");
        }
        SelfTest.Eq("pdf unsaved changes outlive the viewer", () => { using var s = new Session(file); s.Next(); var f = Form(s); return $"{Values(f) == filled} {f?.Restored}"; }, "True True");
        LetGo(file);
        // as after a restart: only the draft knows
        ForgetDocs(file);
        using (var s = new Session(file))
        {
            s.Next();
            var f = Form(s);
            SelfTest.Eq("pdf draft is brought back after a restart", () => $"{Values(f) == filled} {f?.Restored}", "True True");
            SelfTest.Eq("pdf saves", () => SaveNow(s, file).Result, PdfSaveResult.Saved);
            SelfTest.Eq("pdf saved file starts with the original, unchanged", () => File.ReadAllBytes(file).AsSpan().StartsWith(before), true);
            SelfTest.Eq("pdf saving removes the draft and keeps the original", () => $"{PdfDrafts.Exists(file)} {Directory.GetFiles(PdfDrafts.BackupFolder).Count(b => Hash(b) == original)}", "False 1");
            SelfTest.Eq("pdf no temporary files left", () => Directory.GetFiles(dir, "*.fhsave*").Length, 0);
        }
        using (var s = new Session(file))
        {
            s.Next();
            var f = Form(s);
            SelfTest.Eq("pdf saved values read back", () => Values(f), filled);
            SelfTest.Eq("pdf filled fields are drawn", () => { var w = Field(f!, "name"); var b = s.Draw(new PdfJob(0, 612, 792, 0, 0, 612, 792, 0)); return Dark(b, (int)w.Area.X, (int)w.Area.Y, (int)w.Area.Width, (int)w.Area.Height) > 30; }, true);
            SelfTest.Eq("pdf the other page's copy is drawn too", () => { var w = Field(f!, "shared", 1); var b = s.Draw(new PdfJob(1, 612, 792, 0, 0, 612, 792, 0)); return Dark(b, (int)w.Area.X, (int)w.Area.Y, (int)w.Area.Width, (int)w.Area.Height) > 30; }, true);
            string flat = Path.Combine(dir, "flat.pdf"), copy = Path.Combine(dir, "copy.pdf");
            var done = new System.Collections.Concurrent.BlockingCollection<PdfSaveResult>();
            s.Client.Flatten(file, (r, _) => done.Add(r));
            SelfTest.Eq("pdf no flattening over the original", () => done.TryTake(out var r, SelfTest.Stuck) ? r : PdfSaveResult.Saved, PdfSaveResult.Failed);
            s.Client.Flatten(flat, (r, _) => done.Add(r));
            SelfTest.Eq("pdf flattened copy", () => done.TryTake(out var r, SelfTest.Stuck) ? r : PdfSaveResult.Failed, PdfSaveResult.Saved);
            using (var flattened = new Session(flat))
            {
                flattened.Next();
                SelfTest.Eq("pdf flattened copy has no fields but shows them", () => { var w = Field(f!, "name"); var page = flattened.Draw(new PdfJob(0, 612, 792, 0, 0, 612, 792, 0)); var form = flattened.NextForm(1000); return $"{form?.Info.Widgets.Count ?? 0} {Dark(page, (int)w.Area.X, (int)w.Area.Y, (int)w.Area.Width, (int)w.Area.Height) > 30}"; }, "0 True");
            }
            string saved = Hash(file);
            var edited = Type(s, f!, "name", "second");
            SelfTest.Eq("pdf save as leaves the file alone", () => $"{SaveNow(s, copy).Result} {Hash(file) == saved} {PdfDocs.IsDirty(file)}", "Saved True False");
            using var other = new Session(copy);
            other.Next();
            SelfTest.Eq("pdf the copy has the changes", () => Field(Form(other)!, "name").Value, "second");
        }
    }

    private static int Dark(System.Windows.Media.Imaging.BitmapSource? b, int x, int y, int w, int h)
    {
        if (b == null) return -1;
        var px = new byte[w * h * 4];
        b.CopyPixels(new System.Windows.Int32Rect(x, y, w, h), px, w * 4, 0);
        int dark = 0;
        for (int i = 0; i < px.Length; i += 4) if (px[i] + px[i + 1] + px[i + 2] < 300) dark++;
        return dark;
    }

    /// <summary>What a restart does to the documents in memory: the drafts on disk stay.</summary>
    private static void ForgetDocs(string path)
    {
        var doc = PdfDocs.Find(path);
        if (doc == null) return;
        var draft = PdfDrafts.Load(path);
        PdfDocs.Discard(path);
        if (draft == null) return;
        var back = new PdfDoc(path, draft.Original, draft.DiskHash, "");
        back.Push(draft.State);
        PdfDrafts.Save(back);
    }

    private static void SaveFailures(string dir)
    {
        string file = Path.Combine(dir, "safe.pdf"), copy = Path.Combine(dir, "safe copy.pdf");
        File.WriteAllBytes(file, FormSample());
        string original = Hash(file);
        var s = new Session(file);
        s.Next();
        var f = Form(s)!;
        f = Type(s, f, "name", "mine")!;
        var doc = f.Doc!;
        string Try(Action<string>? step = null, bool overwrite = false)
        {
            var (result, _) = PdfDocs.Save(doc, file, overwrite, step);
            return $"{result} {Hash(file) == original} {doc.Dirty} {Directory.GetFiles(dir, "*.fhsave*").Length}";
        }
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            SelfTest.Eq("pdf save over a file another program holds", () => Try(), "Locked True True 0");
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            SelfTest.Eq("pdf save over a file another program is writing", () => Try(), "Locked True True 0");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        SelfTest.Eq("pdf save over a read-only file", () => Try(), "ReadOnly True True 0");
        File.SetAttributes(file, FileAttributes.Normal);
        // every point the process or the disk could stop at, up to the swap: the file is still the original
        foreach (string at in new[] { "start", "written", "verified", "checked", "backed up" })
            SelfTest.Eq($"pdf save stopped at '{at}' leaves the file", () =>
            {
                bool untouched = false;
                string result = Try(step => { if (step == at) { untouched = Hash(file) == original; throw new IOException("stopped"); } });
                return $"{untouched} {result}";
            }, "True Failed True True 0");
        SelfTest.Eq("pdf save when the written copy is damaged", () => Try(step =>
        {
            if (step != "written") return;
            var temp = Directory.GetFiles(dir, "safe.pdf.fhsave*.tmp").Single();
            File.WriteAllText(temp, "broken");
        }), "Failed True True 0");
        SelfTest.Eq("pdf save when the checking helper dies", () =>
        {
            PdfClient.CheckStarted = p => p.Kill();
            try { return Try(); }
            finally { PdfClient.CheckStarted = null; }
        }, "Failed True True 0");
        SelfTest.Eq("pdf save when the original can't be kept first", () =>
        {
            string kept = PdfDrafts.BackupFolder, aside = kept + " aside";
            if (Directory.Exists(kept)) Directory.Move(kept, aside);
            File.WriteAllText(kept, "in the way");
            try { return Try(); }
            finally { File.Delete(kept); if (Directory.Exists(aside)) Directory.Move(aside, kept); }
        }, "Failed True True 0");
        SelfTest.Eq("pdf save where nothing may be created", () =>
        {
            string locked = Path.Combine(dir, "no writing"), target = Path.Combine(locked, "x.pdf");
            Directory.CreateDirectory(locked);
            var info = new DirectoryInfo(locked);
            var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.CreateFiles | FileSystemRights.CreateDirectories, AccessControlType.Deny);
            var security = info.GetAccessControl(); security.AddAccessRule(rule); info.SetAccessControl(security);
            try { return PdfSave.Write(target, doc.Bytes(), null, _ => null, null).Result; }
            finally { security.RemoveAccessRule(rule); info.SetAccessControl(security); }
        }, PdfSaveResult.Denied);
        var theirs = FormSample().Concat(Encoding.ASCII.GetBytes("\n% changed by someone else\n")).ToArray();
        File.WriteAllBytes(file, theirs);
        string changed = Hash(file);
        SelfTest.Eq("pdf save over a file changed since", () => { var (r, _) = PdfDocs.Save(doc, file); return $"{r} {Hash(file) == changed} {doc.Dirty}"; }, "Changed True True");
        SelfTest.Eq("pdf replacing it is a choice, and it's kept first", () => { var (r, _) = PdfDocs.Save(doc, file, overwrite: true); return $"{r} {doc.Dirty} {Directory.GetFiles(PdfDrafts.BackupFolder, "safe *").Any(b => Hash(b) == changed)}"; }, "Saved False True");
        f = Type(s, f, "name", "again")!;
        File.Delete(file);
        SelfTest.Eq("pdf save when the file is gone", () => { var (r, _) = PdfDocs.Save(f.Doc!, file); return $"{r} {File.Exists(file)} {f.Doc!.Dirty}"; }, "Changed False True");
        SelfTest.Eq("pdf save as still works then", () => SaveNow(s, copy).Result, PdfSaveResult.Saved);

        // the viewer's own helper dies in the middle of filling: the draft has everything up to then
        Close(s, file);
        PdfDocs.Discard(file);
        File.WriteAllBytes(file, FormSample());
        PdfDrafts.Delete(file);
        string fresh = Hash(file);
        using (var t = new Session(file))
        {
            t.Next();
            var g = Type(t, Form(t)!, "name", "kept")!;
            using var helper = System.Diagnostics.Process.GetProcessById(t.Client.HelperId);
            helper.Kill();
            helper.WaitForExit(SelfTest.Stuck);
            var w = Field(g, "count");
            t.Client.Edit(new(PdfEditKind.Text, w.Page, w.Index, "1"));
            SelfTest.Eq("pdf a change to a dead helper reports it", () => t.Next() is PdfProblem p ? p.ToString() : "no answer", "Stopped");
            Close(t, file);
        }
        SelfTest.Eq("pdf the file and the draft survive a dead helper", () => { var t = new Session(file); t.Next(); var g = Form(t); var seen = $"{Hash(file) == fresh} {Field(g!, "name").Value}"; Close(t, file); return seen; }, "True kept");

        // a draft made for a file that someone then changed: kept apart, never applied to the new one
        ForgetDocs(file);
        File.WriteAllBytes(file, theirs);
        using (var t = new Session(file))
        {
            t.Next();
            var g = Form(t)!;
            SelfTest.Eq("pdf draft of a changed file is held back", () => $"{g.Conflict} '{Field(g, "name").Value}'", "True ''");
            var w = Field(g, "name");
            t.Client.Edit(new(PdfEditKind.Text, w.Page, w.Index, "over"));
            SelfTest.Eq("pdf and no filling over it", () => Form(t)!.Refused.Length > 0 && PdfDrafts.Exists(file), true);
            SelfTest.Eq("pdf it can be saved elsewhere", () => { File.Delete(copy); var r = SaveNow(t, copy).Result; using var c = new Session(copy); c.Next(); return $"{r} {Field(Form(c)!, "name").Value} {Hash(file) == changed}"; }, "Saved kept True");
        }
    }

    /// <summary>Changes made on top of a reloaded version (after undo, a restart's draft, a save and reopening): each is kept
    /// against the original, so every earlier change must still be there.</summary>
    private static void LaterEdits(string dir)
    {
        string file = Path.Combine(dir, "later.pdf");
        File.WriteAllBytes(file, FormSample());
        static string Three(PdfFormState? f) => f == null ? "no answer" : $"{Field(f, "name").Value}|{Field(f, "comb").Value}|{Field(f, "count").Value}";
        var s = new Session(file);
        s.Next();
        var f = Type(s, Form(s)!, "name", "a")!;
        f = Type(s, f, "comb", "b")!;
        s.Client.Undo(); f = Form(s)!;
        f = Type(s, f, "count", "3")!;
        SelfTest.Eq("pdf a change after undo", () => $"{Three(f)} {f.Refused}", "a||3 ");
        s.Client.Undo(); f = Form(s)!;
        SelfTest.Eq("pdf and undoing it", () => Three(f), "a||");
        s.Client.Redo(); f = Form(s)!;
        Close(s, file);
        ForgetDocs(file);
        s = new Session(file);
        s.Next();
        f = Type(s, Form(s)!, "comb", "c")!;
        SelfTest.Eq("pdf a change on top of a draft", () => Three(f), "a|c|3");
        SelfTest.Eq("pdf which saves", () => SaveNow(s, file).Result, PdfSaveResult.Saved);
        f = Type(s, f, "name", "d")!;
        Close(s, file);
        s = new Session(file);
        s.Next();
        f = Type(s, Form(s)!, "comb", "e")!;
        SelfTest.Eq("pdf a change after saving and reopening", () => Three(f), "d|e|3");
        SelfTest.Eq("pdf which saves too", () => SaveNow(s, file).Result, PdfSaveResult.Saved);
        Close(s, file);
        using (var again = new Session(file))
        {
            again.Next();
            SelfTest.Eq("pdf every change is in the file", () => Three(Form(again)), "d|e|3");
            Close(again, file);
        }

        // two views of one file: only one fills it, and what it leaves unsaved is never started over by the other
        var first = new Session(file);
        first.Next();
        var one = Form(first)!;
        using var second = new Session(file);
        second.Next();
        var two = Form(second)!;
        one = Type(first, one, "name", "first view")!;
        two = Type(second, two, "comb", "x")!;
        SelfTest.Eq("pdf a second view can't fill while the first does", () => $"{two.Elsewhere} {two.Refused.Length > 0}", "True True");
        Close(first, file);
        two = Type(second, two, "comb", "y")!;
        SelfTest.Eq("pdf the second view takes over the unsaved version", () => $"{two.Refused.Length > 0} {Three(two)}", "True first view|e|3");
        two = Type(second, two, "comb", "y")!;
        SelfTest.Eq("pdf and fills on top of it", () => Three(two), "first view|y|3");
        PdfDocs.Discard(file);
    }

    private static void Xfa(string dir)
    {
        string file = Path.Combine(dir, "xfa.pdf");
        File.WriteAllBytes(file, FormSample(xfa: true));
        var before = File.ReadAllBytes(file);
        using (var s = new Session(file))
        {
            s.Next();
            var f = Form(s)!;
            SelfTest.Eq("pdf hybrid XFA form is recognised", () => f.FormType, PdfForms.XfaHybrid);
            Type(s, f, "name", "for Adobe too");
            SelfTest.Eq("pdf hybrid XFA form saves", () => SaveNow(s, file).Result, PdfSaveResult.Saved);
        }
        SelfTest.Eq("pdf the original bytes are untouched", () => File.ReadAllBytes(file).AsSpan().StartsWith(before), true);
        using (var s = new Session(file))
        {
            s.Next();
            var f = Form(s)!;
            SelfTest.Eq("pdf the saved form has no XFA layer and keeps the value", () => $"{f.FormType} {Field(f, "name").Value}", "1 for Adobe too");
        }
    }

    private static void Locked(string dir)
    {
        string file = Path.Combine(dir, "locked form.pdf");
        File.WriteAllBytes(file, LockedForm());
        var before = File.ReadAllBytes(file);
        using (var s = new Session(file, "open"))
        {
            s.Next();
            var f = Form(s)!;
            f = Type(s, f, "secret", "typed")!;
            SelfTest.Eq("pdf password form saves", () => SaveNow(s, file).Result, PdfSaveResult.Saved);
        }
        SelfTest.Eq("pdf it stays protected", () => { using var s = new Session(file); return s.Next()?.ToString(); }, "Password");
        SelfTest.Eq("pdf and keeps the value", () => { using var s = new Session(file, "open"); s.Next(); return $"{Field(Form(s)!, "secret").Value} {File.ReadAllBytes(file).AsSpan().StartsWith(before)}"; }, "typed True");
    }

    /// <summary>One text field named "secret", protected like <see cref="LockedSample"/> (strings are encrypted too).</summary>
    private static byte[] LockedForm()
    {
        byte[] pad = Convert.FromHexString("28BF4E5E4E758A4164004E56FFFA01082E2E00B6D0683E802F0CA9FE6453697A");
        byte[] Padded(string s) => Encoding.Latin1.GetBytes(s).Concat(pad).Take(32).ToArray();
        byte[] id = new byte[16], p = BitConverter.GetBytes(-4);
        byte[] owner = Rc4(MD5.HashData(Padded("owner"))[..5], Padded("open"));
        byte[] key = MD5.HashData(Padded("open").Concat(owner).Concat(p).Concat(id).ToArray())[..5];
        string Locked(int obj, string text) => "<" + Convert.ToHexString(Rc4(MD5.HashData(key.Concat(new byte[] { (byte)obj, 0, 0, 0, 0 }).ToArray())[..10], Encoding.Latin1.GetBytes(text))) + ">";
        string hexId = Convert.ToHexString(id);
        return Build(new[]
        {
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] /DR << /Font << /Helv 5 0 R >> >> >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Annots [4 0 R] >>",
            $"<< /Type /Annot /Subtype /Widget /F 4 /P 3 0 R /FT /Tx /T {Locked(4, "secret")} /DA {Locked(4, "/Helv 12 Tf 0 g")} /Rect [100 600 300 620] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Filter /Standard /V 1 /R 2 /P -4 /O <{Convert.ToHexString(owner)}> /U <{Convert.ToHexString(Rc4(key, pad))}> >>",
        }, $"/Encrypt 6 0 R /ID [<{hexId}> <{hexId}>]");
    }
}
