using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;
using FileHub.Core.Shell;

namespace FileHub.Core.Pdf;

/// <summary>
/// --pdf-check &lt;file.pdf&gt; &lt;output folder&gt;: tries a real form headless. On a copy in the folder it fills every field,
/// saves, opens the result afresh and compares, makes a flattened copy and draws the pages of each as PNGs. The given file
/// is only read. Report: &lt;name&gt;.txt in the folder; exit code 0 when everything read back the same.
/// </summary>
internal static partial class PdfSelfTest
{
    public static int Check(string input, string folder)
    {
        Directory.CreateDirectory(folder);
        string name = Path.GetFileNameWithoutExtension(input), work = Path.Combine(folder, name + " filled.pdf"), flat = Path.Combine(folder, name + " flat.pdf");
        var report = new StringBuilder();
        bool ok = true;
        void Say(string line) => report.AppendLine(line);
        void Must(bool good, string what) { Say((good ? "ok    " : "FAIL  ") + what); ok &= good; }
        try
        {
            if (!Library.Pdfium.Installed) throw new InvalidOperationException("PDFium isn't installed (set FILEHUB_LIBRARY)");
            if (string.Equals(Path.GetFullPath(input), Path.GetFullPath(work), StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("give a folder of its own");
            string given = Hash(input);
            PdfDrafts.TestRoot = Path.Combine(folder, "data");
            File.Copy(input, work, true);
            File.SetAttributes(work, FileAttributes.Normal);
            PdfDrafts.Delete(work);
            var original = File.ReadAllBytes(work);
            var wanted = new Dictionary<(int, int), string>();
            using (var s = new Session(work))
            {
                if (s.Next() is not (float W, float H)[] pages) throw new InvalidDataException("didn't open");
                if (s.NextForm() is not { } f) { Say($"{pages.Length} pages, no form"); return 0; }
                var kinds = f.Info.Widgets.GroupBy(w => w.Type).Select(g => $"{g.Count()} {g.Key} ({g.Count(w => !w.Fillable)} not fillable)");
                Say($"{pages.Length} pages; form type {f.FormType}{(f.FormType == PdfForms.XfaHybrid ? " (hybrid XFA)" : "")}; signatures {f.Signatures}; scripts FileHub doesn't run: {f.Info.OtherScripts}");
                Say("fields: " + string.Join(", ", kinds));
                int n = 0, refused = 0, notes = 0;
                foreach (var w in f.Info.Widgets.Where(w => w.Fillable).OrderBy(w => w.Page).ThenBy(w => w.Index).ToList())
                {
                    n++;
                    var now = f.Info.Widgets.First(x => x.Page == w.Page && x.Index == w.Index);
                    PdfFormState? Do(PdfEdit edit) { s.Client.Edit(edit); return s.NextForm(); }
                    PdfFormState? next;
                    if (w.Type is PdfFieldType.CheckBox or PdfFieldType.Radio) next = now.Checked ? f : Do(new(PdfEditKind.Toggle, w.Page, w.Index));
                    else if (w.Type is PdfFieldType.List || w.Type == PdfFieldType.Combo && !w.EditableCombo)
                        next = w.Options.Length == 0 ? f : Do(new(PdfEditKind.Choose, w.Page, w.Index, "", new[] { w.Options.Length - 1 }));
                    else
                    {
                        string text = w.MaxLen is > 0 and < 4 ? "7" : "T" + n;
                        next = Do(new(PdfEditKind.Text, w.Page, w.Index, text));
                        if (next?.Refused.Length > 0) next = Do(new(PdfEditKind.Text, w.Page, w.Index, (n % 90 + 1).ToString()));
                    }
                    if (next == null) throw new InvalidDataException($"no answer at field {w.Name}");
                    if (next.Refused.Length > 0) { refused++; Say($"      refused {w.Name} (page {w.Page + 1}): {next.Refused}"); }
                    if (next.Note.Length > 0 && notes++ < 10) Say($"      note {w.Name}: {next.Note}");
                    f = next;
                }
                Must(refused == 0, $"{n} fillable widgets filled, {refused} refused");
                foreach (var w in f.Info.Widgets) wanted[(w.Page, w.Index)] = $"{w.Name}={w.Value}|{w.Checked}|{string.Concat(w.Selected)}";
                // each box must show what was put in it (another widget of the same field may have changed it since)
                int empty = f.Info.Widgets.Count(w => w.Fillable && w.Type == PdfFieldType.Text && w.Value.Length == 0);
                Say($"      text fields left empty: {empty}; checked boxes: {f.Info.Widgets.Count(w => w.Checked)}");
                var (result, message) = SaveNow(s, work);
                Must(result == PdfSaveResult.Saved, $"saved {result} {message}");
            }
            var saved = File.ReadAllBytes(work);
            Must(saved.AsSpan().StartsWith(original), $"the original {original.Length:N0} bytes are intact at the front; saved file {saved.Length:N0} bytes");
            using (var s = new Session(work))
            {
                var pages = (ValueTuple<float, float>[])s.Next()!;
                var f = s.NextForm()!;
                Must(f.FormType == 1, $"reopened: form type {f.FormType} (1 = ordinary form, 3 = still has the XFA layer Adobe would show instead)");
                int same = f.Info.Widgets.Count(w => wanted.TryGetValue((w.Page, w.Index), out var v) && v == $"{w.Name}={w.Value}|{w.Checked}|{string.Concat(w.Selected)}");
                Must(same == wanted.Count && f.Info.Widgets.Count == wanted.Count, $"reopened: {same} of {wanted.Count} widgets hold the same values");
                Pictures(s, pages, folder, name + " filled");
                var done = new System.Collections.Concurrent.BlockingCollection<(PdfSaveResult, string)>();
                s.Client.Flatten(flat, (r, m) => done.Add((r, m)));
                Must(done.TryTake(out var answer, 60_000) && answer.Item1 == PdfSaveResult.Saved, "flattened copy " + answer.Item2);
            }
            using (var s = new Session(flat))
            {
                var pages = (ValueTuple<float, float>[])s.Next()!;
                Pictures(s, pages, folder, name + " flat");
            }
            Must(Hash(input) == given, "the given file is unchanged");
        }
        catch (Exception e) { Must(false, e.ToString()); }
        finally
        {
            PdfDrafts.TestRoot = null;
            File.WriteAllText(Path.Combine(folder, name + ".txt"), report.ToString(), Encoding.UTF8);
        }
        return ok ? 0 : 1;
    }

    private static void Pictures(Session s, (float W, float H)[] pages, string folder, string name)
    {
        for (int i = 0; i < Math.Min(pages.Length, 4); i++)
        {
            int w = (int)(pages[i].W * 1.5), h = (int)(pages[i].H * 1.5);
            if (s.Draw(new PdfJob(i, w, h, 0, 0, w, h, 0)) is not { } picture) continue;
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(picture));
            using var file = File.Create(Path.Combine(folder, $"{name} p{i + 1}.png"));
            png.Save(file);
        }
    }
}
