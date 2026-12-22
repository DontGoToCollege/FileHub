using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace FileHub.Core.Pdf;

/// <summary>
/// Forms, in the helper process: what the fields are, one change at a time (typed into PDFium's own form filler, so the
/// field is redrawn), the totals that follow from it, and the file as it would be saved: the original bytes with PDFium's
/// incremental update after them. Nothing here writes a file.
/// </summary>
internal static unsafe partial class PdfHost
{
    private sealed record Rules(PdfSum? Sum, PdfNumberFormat? Format, bool Numbers, bool Other);

    private static readonly Dictionary<int, IntPtr> Held = new();   // pages kept loaded while a change is made
    private static MemoryStream? _saved;
    private static HashSet<int>? _fieldPages;   // after the first look: filling never moves a field to another page

    // ------------------------------------------------------------------ pages and fields

    private static void ClosePages()
    {
        foreach (var (_, page) in Pages) Unload(page);
        Pages.Clear();
    }

    private static IntPtr Load(int index)
    {
        IntPtr page = PdfNative.LoadPage(_doc, index);
        if (page != IntPtr.Zero) PdfNative.FormAfterLoadPage(page, _form);
        return page;
    }

    private static void Unload(IntPtr page)
    {
        if (_form != IntPtr.Zero) PdfNative.FormBeforeClosePage(page, _form);
        PdfNative.ClosePage(page);
    }

    private static IntPtr Hold(int index)
    {
        if (!Held.TryGetValue(index, out var page)) Held[index] = page = Load(index);
        return page;
    }

    private static void Release()
    {
        foreach (var page in Held.Values) Unload(page);
        Held.Clear();
    }

    private static string Utf16(Func<IntPtr, uint, uint> read)
    {
        uint bytes = read(IntPtr.Zero, 0);
        if (bytes <= 2 || bytes > PdfForms.MaxText * 2) return "";
        var text = new char[bytes / 2];
        fixed (char* p = text) read((IntPtr)p, bytes);
        return new string(text, 0, text.Length - 1);
    }

    /// <summary>Every form widget of the file, and by (page, annotation) the scripts FileHub runs for it.</summary>
    private static List<PdfWidget> Scan(Dictionary<(int, int), Rules>? rules = null)
    {
        var found = new List<PdfWidget>();
        if (_form == IntPtr.Zero || PdfNative.GetFormType(_doc) == 0) return found;
        int pages = PdfNative.GetPageCount(_doc);
        var with = new HashSet<int>();
        for (int i = 0; i < pages && found.Count < PdfForms.MaxWidgets; i++)
        {
            if (_fieldPages?.Contains(i) == false) continue;
            bool held = Held.TryGetValue(i, out var page);
            if (!held) page = Load(i);
            if (page == IntPtr.Zero) continue;
            int count = PdfNative.AnnotCount(page);
            var size = SizeOf(i);
            for (int k = 0; k < count && found.Count < PdfForms.MaxWidgets; k++)
            {
                IntPtr a = PdfNative.GetAnnot(page, k);
                if (a == IntPtr.Zero) continue;
                try
                {
                    if (PdfNative.AnnotSubtype(a) != PdfNative.Widget) continue;
                    int type = PdfNative.FieldType(_form, a);
                    if (type < 1 || type > 7) continue;
                    PdfNative.RectF r;
                    if (PdfNative.AnnotRect(a, &r) == 0) continue;
                    var options = new string[Math.Clamp(PdfNative.OptionCount(_form, a), 0, 5000)];
                    var selected = new bool[options.Length];
                    for (int o = 0; o < options.Length; o++)
                    {
                        int n = o;
                        options[o] = Utf16((b, len) => PdfNative.OptionLabel(_form, a, n, (char*)b, len));
                        selected[o] = PdfNative.OptionSelected(_form, a, o) != 0;
                    }
                    float max = 0;
                    fixed (byte* key = "MaxLen\0"u8) if (PdfNative.AnnotNumber(a, key, &max) == 0) max = 0;
                    var widget = new PdfWidget(i, k, (PdfFieldType)type, PdfNative.FieldFlags(_form, a),
                        Utf16((b, n) => PdfNative.FieldName(_form, a, (char*)b, n)),
                        Utf16((b, n) => PdfNative.FieldLabel(_form, a, (char*)b, n)),
                        Shown(page, size, r.Left, r.Top, r.Right, r.Bottom),
                        Utf16((b, n) => PdfNative.FieldValue(_form, a, (char*)b, n)),
                        type is 2 or 3 && PdfNative.IsChecked(_form, a) != 0,
                        options, selected, (int)max, (PdfNative.AnnotFlags(a) & (2 | 32)) != 0);   // hidden, no view
                    found.Add(widget);
                    with.Add(i);
                    if (rules != null) rules[(i, k)] = RulesOf(a);
                }
                finally { PdfNative.CloseAnnot(a); }
            }
            if (!held) Unload(page);
        }
        _fieldPages = with;
        return found;
    }

    private static Rules RulesOf(IntPtr annot)
    {
        string Script(int which) => Utf16((b, n) => PdfNative.FieldScript(_form, annot, which, (char*)b, n)).Trim();
        string key = Script(12), format = Script(13), validate = Script(14), calculate = Script(15);
        var sum = calculate.Length > 0 ? PdfCalc.Sum(calculate) : null;
        var number = format.Length > 0 ? PdfCalc.NumberFormat(format) : null;
        bool numbers = key.Length > 0 && PdfCalc.IsNumberKeystroke(key);
        bool other = key.Length > 0 && !numbers || format.Length > 0 && number == null || validate.Length > 0 || calculate.Length > 0 && sum == null;
        return new(sum, number, numbers || number != null, other);
    }

    private static void Fields(BinaryWriter output)
    {
        ClosePages();
        var rules = new Dictionary<(int, int), Rules>();
        var widgets = Scan(rules);
        output.Write(Ok);
        PdfForms.Write(output, new(widgets, rules.Values.Any(r => r.Other)));
    }

    // ------------------------------------------------------------------ a change

    /// <summary>Puts text in a text or editable combo field the way typing does; false when PDFium won't focus it.</summary>
    private static bool Put(PdfWidget w, string text)
    {
        IntPtr page = Hold(w.Page), a = PdfNative.GetAnnot(page, w.Index);
        if (a == IntPtr.Zero) return false;
        try
        {
            if (w.ReadOnly) PdfNative.SetFieldFlags(_form, a, w.Flags & ~1);   // totals are usually read-only to the user
            try
            {
                if (PdfNative.SetFocusedAnnot(_form, a) == 0) return false;
                PdfNative.SelectAllText(_form, page);
                fixed (char* p = text) PdfNative.ReplaceSelection(_form, page, p);
                PdfNative.KillFocus(_form);
                return true;
            }
            finally { if (w.ReadOnly) PdfNative.SetFieldFlags(_form, a, w.Flags); }
        }
        finally { PdfNative.CloseAnnot(a); }
    }

    private static string ValueOf(PdfWidget w)
    {
        IntPtr a = PdfNative.GetAnnot(Hold(w.Page), w.Index);
        try { return Utf16((b, n) => PdfNative.FieldValue(_form, a, (char*)b, n)); }
        finally { PdfNative.CloseAnnot(a); }
    }

    /// <summary>A number field shows its format and keeps the plain number, as in Acrobat: typed in formatted (so it draws
    /// that way), then the value alone is set back. A field whose value lives elsewhere keeps the plain number.</summary>
    private static bool PutNumber(PdfWidget w, decimal value, PdfNumberFormat format)
    {
        string raw = PdfCalc.Raw(Math.Round(value, format.Decimals, MidpointRounding.AwayFromZero)), shown = PdfCalc.Format(value, format);
        if (w.MaxLen > 0 && shown.Length > w.MaxLen) shown = raw;
        if (!Put(w, shown)) return false;
        if (shown == raw) return true;
        IntPtr a = PdfNative.GetAnnot(Hold(w.Page), w.Index);
        bool kept = false;
        fixed (byte* key = "V\0"u8)
        {
            nint at = (nint)key;
            if (Utf16((b, n) => PdfNative.AnnotString(a, (byte*)at, (char*)b, n)) == shown)
                fixed (char* p = raw) kept = PdfNative.SetAnnotString(a, key, p) != 0;
        }
        PdfNative.CloseAnnot(a);
        return kept || Put(w, raw);
    }

    /// <summary>What the field looks like now, as a fingerprint of its pixels.</summary>
    private static string Picture(byte* shared, PdfWidget w)
    {
        IntPtr page = Hold(w.Page);
        var size = SizeOf(w.Page);
        int fullW = (int)Math.Clamp(size.Width * 2, 1, 8000), fullH = (int)Math.Clamp(size.Height * 2, 1, 8000);
        double sx = fullW / size.Width, sy = fullH / size.Height;
        int x = (int)(w.Area.X * sx), y = (int)(w.Area.Y * sy);
        int width = (int)Math.Clamp(Math.Ceiling(w.Area.Width * sx), 1, 2048), height = (int)Math.Clamp(Math.Ceiling(w.Area.Height * sy), 1, 2048);
        *(int*)shared = 0;
        if (Draw(shared, -1, page, fullW, fullH, x, y, width, height, 0, (int*)shared) != Ok) return "";
        return Convert.ToHexString(SHA256.HashData(new ReadOnlySpan<byte>(shared + PixelsAt, width * height * 4)));
    }

    /// <summary>Characters the field's font stores but draws as nothing ("✓" in Helvetica): each is tried alone against the
    /// empty field. The caller sets the real text afterwards.</summary>
    private static string Blank(byte* shared, PdfWidget w, string text)
    {
        var odd = text.EnumerateRunes().Where(r => r.Value > 0x7E && !System.Text.Rune.IsWhiteSpace(r)).Distinct().Take(24).ToList();
        if (odd.Count == 0 || w.Password || !Put(w, "")) return "";
        string empty = Picture(shared, w);
        var blank = odd.Where(r => Put(w, r.ToString()) && Picture(shared, w) == empty).Select(r => r.ToString()).ToList();
        return blank.Count == 0 ? "" : $"Saved, but {string.Join(" ", blank)} may not show in this field";
    }

    private static void Edit(BinaryReader input, BinaryWriter output, byte* shared)
    {
        var kind = (PdfEditKind)input.ReadByte();
        int page = input.ReadInt32(), index = input.ReadInt32();
        string text = input.ReadString();
        var choices = new int[input.ReadInt32()];
        for (int i = 0; i < choices.Length; i++) choices[i] = input.ReadInt32();
        string name = input.ReadString();
        int[] marked = ReadPages(input);
        ClosePages();
        var rules = new Dictionary<(int, int), Rules>();
        var before = Scan(rules);
        var w = before.FirstOrDefault(f => f.Page == page && f.Index == index);
        if (w == null || !w.Fillable || name.Length > 0 && w.Name != name || _formType == PdfForms.XfaDynamic) { Refuse(output, "That field can't be filled"); return; }
        var rule = rules.GetValueOrDefault((page, index))!;
        string note = "";
        try
        {
            // the field's other widgets (other pages too) and every total: PDFium only redraws pages that are loaded
            foreach (var f in before.Where(f => f.Name == w.Name || rules.GetValueOrDefault((f.Page, f.Index))?.Sum != null)) Hold(f.Page);
            Hold(w.Page);
            switch (kind)
            {
                case PdfEditKind.Text:
                {
                    if (w.Type != PdfFieldType.Text && !w.EditableCombo) { Refuse(output, "That field can't be typed in"); return; }
                    text = text.Replace("\r\n", "\r").Replace('\n', '\r');
                    if (!w.Multiline) text = text.Replace("\r", " ");
                    if (rule.Numbers && text.Trim().Length > 0)
                    {
                        if (PdfCalc.Parse(text, rule.Format) is not { } number) { Refuse(output, "This field takes numbers only"); return; }
                        if (rule.Format is { } format) { if (!PutNumber(w, number, format)) { Refuse(output, "The field didn't take it"); return; } break; }
                    }
                    note = Blank(shared, w, text);
                    if (!Put(w, text)) { Refuse(output, "The field didn't take it"); return; }
                    if (text.Length > 0 && ValueOf(w).Length < text.Length) note = $"Only the first {ValueOf(w).Length} characters fit";
                    break;
                }
                case PdfEditKind.Toggle:
                {
                    if (w.Type is not (PdfFieldType.CheckBox or PdfFieldType.Radio)) { Refuse(output, "That field can't be ticked"); return; }
                    IntPtr a = PdfNative.GetAnnot(Hold(w.Page), w.Index);
                    PdfNative.SetFocusedAnnot(_form, a);
                    PdfNative.FormChar(_form, Hold(w.Page), ' ', 0);
                    PdfNative.KillFocus(_form);
                    PdfNative.CloseAnnot(a);
                    break;
                }
                case PdfEditKind.Choose:
                {
                    if (w.Type is not (PdfFieldType.Combo or PdfFieldType.List)) { Refuse(output, "That field has no list"); return; }
                    IntPtr a = PdfNative.GetAnnot(Hold(w.Page), w.Index);
                    PdfNative.SetFocusedAnnot(_form, a);
                    if (w.MultiSelect) for (int i = 0; i < w.Options.Length; i++) PdfNative.SetIndexSelected(_form, Hold(w.Page), i, choices.Contains(i) ? 1 : 0);
                    else if (choices is [var one] && one >= 0 && one < w.Options.Length) PdfNative.SetIndexSelected(_form, Hold(w.Page), one, 1);
                    PdfNative.KillFocus(_form);
                    PdfNative.CloseAnnot(a);
                    break;
                }
                default: Refuse(output, "Unknown change"); return;
            }
            if (!Recalculate(w.Name, before, rules)) note = "A total couldn't be worked out: check it before you rely on it";
        }
        finally { Release(); }
        var after = Scan();
        int saved = SavedType, pages = PdfNative.GetPageCount(_doc);
        bool changed = PdfForms.Digest(saved, pages, before) != PdfForms.Digest(saved, pages, after);
        Reply(output, note, changed, after, rules.Values.Any(r => r.Other), marked, -1, -1);
    }

    /// <summary>The form kind a written copy has: XFA is dropped on the way.</summary>
    private static int SavedType => _formType == PdfForms.XfaHybrid ? 1 : _formType;

    private static int[] ReadPages(BinaryReader input)
    {
        var pages = new int[Math.Clamp(input.ReadInt32(), 0, 100_000)];
        for (int i = 0; i < pages.Length; i++) pages[i] = input.ReadInt32();
        return pages;
    }

    /// <summary>What a change answers: the new version's bytes and fingerprint, the fields, and the mark to select.</summary>
    private static void Reply(BinaryWriter output, string note, bool changed, List<PdfWidget> after, bool otherScripts, int[] marked, int selectPage, int selectIndex)
    {
        byte[]? bytes = null;
        bool appended = false;
        if (changed)
        {
            bytes = Save(_doc, PdfNative.Incremental);
            if (bytes == null) { output.Write(Failed); output.Write("PDFium couldn't write the file"); return; }
            appended = _data != null && bytes.Length > _length && bytes.AsSpan(0, (int)_length).SequenceEqual(new ReadOnlySpan<byte>(_data, (int)_length));
            if (appended) bytes = PdfAnnots.Slim(bytes, (int)_length);
            bytes = PdfForms.CompleteXref(bytes);
        }
        output.Write(Ok);
        output.Write(note);
        output.Write(changed);
        if (changed)
        {
            // XFA is dropped only from what this save added to the bytes loaded. Usually only that goes back: FileHub has
            // what's loaded. It may be a later version than the original it keeps them against (after undo, or a draft)
            if (_formType == PdfForms.XfaHybrid) PdfForms.DropXfa(bytes!, appended ? (int)_length : 0, _signatures == 0);
            int from = appended ? (int)_length : 0;
            output.Write(appended);
            output.Write(bytes!.Length - from);
            output.Write(bytes, from, bytes.Length - from);
            output.Write(PdfForms.Digest(SavedType, PdfNative.GetPageCount(_doc), after) + MarkDigest(marked));
        }
        output.Write(selectPage);
        output.Write(selectIndex);
        PdfForms.Write(output, new(after, otherScripts));
    }

    private static void Refuse(BinaryWriter output, string why)
    {
        output.Write(Failed);
        output.Write(why);
    }

    /// <summary>The totals that depend on the changed field, and on those totals in turn.</summary>
    private static bool Recalculate(string changed, List<PdfWidget> widgets, Dictionary<(int, int), Rules> rules)
    {
        bool complete = true;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in widgets) values.TryAdd(f.Name, f.Value);
        var first = widgets.First(f => f.Name == changed);
        values[changed] = ValueOf(first);
        var moved = new HashSet<string> { changed };
        var totals = widgets.Where(f => f.Type == PdfFieldType.Text && rules.GetValueOrDefault((f.Page, f.Index))?.Sum != null)
            .GroupBy(f => f.Name).Select(g => g.First()).ToList();
        for (int pass = 0; pass < 5; pass++)
        {
            bool any = false;
            foreach (var total in totals)
            {
                var rule = rules[(total.Page, total.Index)];
                if (total.Name == changed) continue;   // what was just typed stands
                var inputs = values.Keys.Where(n => n != total.Name && rule.Sum!.Fields.Any(r => PdfCalc.Names(r, n))).ToList();
                if (!inputs.Any(moved.Contains)) continue;
                var result = PdfCalc.Calculate(rule.Sum!.Kind, inputs.Select(n => values[n]).ToList());
                string now = values[total.Name], next = "";
                if (result is { } r) next = PdfCalc.Raw(rule.Format is { } f ? Math.Round(r, f.Decimals, MidpointRounding.AwayFromZero) : r);
                if (next == now) continue;
                bool ok = result is { } value && rule.Format is { } format ? PutNumber(total, value, format) : Put(total, next);
                if (!ok) { complete = false; continue; }
                values[total.Name] = ValueOf(total);
                moved.Add(total.Name);
                any = true;
            }
            if (!any) break;
        }
        return complete;
    }

    // ------------------------------------------------------------------ the file

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int WriteBlock(PdfNative.FileWrite* self, byte* data, uint size)
    {
        try { _saved!.Write(new ReadOnlySpan<byte>(data, checked((int)size))); return 1; }
        catch { return 0; }
    }

    private static byte[]? Save(IntPtr doc, int flags)
    {
        _saved = new MemoryStream();
        try
        {
            var write = new PdfNative.FileWrite { Version = 1, WriteBlock = &WriteBlock };
            return PdfNative.SaveAsCopy(doc, &write, (uint)flags) != 0 ? _saved.ToArray() : null;
        }
        finally { _saved = null; }
    }

    private static void Original(BinaryWriter output)
    {
        if (_data == null) { output.Write(Failed); return; }
        output.Write(Ok);
        output.Write((int)_length);
        output.Write(new ReadOnlySpan<byte>(_data, (int)_length));
    }

    /// <summary>The open document replaced by these bytes (undo, redo, a draft, changed pages): same password. The answer
    /// is the pages' sizes, which a change to the pages moves.</summary>
    private static void Reload(BinaryReader input, BinaryWriter output)
    {
        int length = input.ReadInt32();
        byte* data = (byte*)NativeMemory.Alloc((nuint)Math.Max(1, length));
        for (int at = 0; at < length;)
        {
            int got = input.Read(new Span<byte>(data + at, Math.Min(length - at, 1 << 20)));
            if (got <= 0) throw new EndOfStreamException();
            at += got;
        }
        if (!Use(data, length)) { output.Write(Failed); return; }
        output.Write(Ok);
        WriteSizes(output, PdfNative.GetPageCount(_doc));
    }

    /// <summary>These bytes (in native memory, taken over) become the open document; false leaves the one there.</summary>
    private static bool Use(byte* data, int length)
    {
        IntPtr doc;
        fixed (byte* p = _key) doc = PdfNative.LoadMemDocument(data, length, _key.Length <= 1 ? null : p);
        if (doc == IntPtr.Zero) { NativeMemory.Free(data); return false; }
        ClosePages();
        if (_form != IntPtr.Zero) PdfNative.ExitForms(_form);
        if (_doc != IntPtr.Zero) PdfNative.CloseDocument(_doc);
        NativeMemory.Free(_data);
        _doc = doc; _data = data; _length = length;
        _fieldPages = null;   // pages may have moved
        InitForms();
        _formType = PdfNative.GetFormType(_doc);
        return true;
    }

    /// <summary>A copy with the fields made part of the pages, written whole. The open document isn't touched.</summary>
    private static void Flat(BinaryWriter output)
    {
        byte[]? now = Save(_doc, PdfNative.Incremental), flat = null;
        if (now != null)
            fixed (byte* p = _key)
                flat = FlatCopy(now, _key.Length <= 1 ? null : p);
        if (flat == null) { output.Write(Failed); return; }
        PdfForms.DropXfa(flat, 0, true);
        output.Write(Ok);
        output.Write(flat.Length);
        output.Write(flat);
    }

    private static byte[]? FlatCopy(byte[] now, byte* password)
    {
        byte[]? flat = null;
        try { now = PushedDown(now, password); }
        catch (Exception e) when (e is InvalidDataException or FormatException or OverflowException) { return null; }
        fixed (byte* data = now)
        {
            IntPtr doc = PdfNative.LoadMemDocument(data, now.Length, password);
            if (doc == IntPtr.Zero) return null;
            var info = NativeMemory.AllocZeroed(1024);
            *(int*)info = 1;
            IntPtr form = PdfNative.InitForms(doc, info);
            bool ok = true;
            int pages = PdfNative.GetPageCount(doc);
            for (int i = 0; i < pages && ok; i++)
            {
                IntPtr page = PdfNative.LoadPage(doc, i);
                if (page == IntPtr.Zero) { ok = false; break; }
                // loading it in the form module gives fields that have no stored appearance one
                PdfNative.FormAfterLoadPage(page, form); PdfNative.FormBeforeClosePage(page, form);
                ok = PdfNative.FlattenPage(page, 0 /* FLAT_NORMALDISPLAY */) != 0;
                PdfNative.ClosePage(page);
            }
            if (ok) flat = Save(doc, PdfNative.FullSave);
            PdfNative.ExitForms(form);
            PdfNative.CloseDocument(doc);
            NativeMemory.Free(info);
        }
        return flat;
    }

    /// <summary>What a written file holds, for comparing with what it should: form kind, pages and fields.</summary>
    private static void Check(BinaryReader input, BinaryWriter output)
    {
        int[] marked = ReadPages(input);
        ClosePages();
        var widgets = Scan();
        output.Write(Ok);
        output.Write(PdfForms.Digest(PdfNative.GetFormType(_doc), PdfNative.GetPageCount(_doc), widgets) + MarkDigest(marked));
    }
}
