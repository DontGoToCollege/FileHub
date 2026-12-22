using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;

namespace FileHub.Core.Pdf;

/// <summary>Form fields as plain logic: the model, the save fingerprint, the XFA key drop, Tab order. PDFium's FPDF_FORMFIELD_* numbers.</summary>
public enum PdfFieldType { Button = 1, CheckBox = 2, Radio = 3, Combo = 4, List = 5, Text = 6, Signature = 7 }

/// <summary>One form widget as the helper reports it. Index is the annotation's number on its page; Area is in points of the
/// page as the file shows it (like text boxes and links).</summary>
public sealed record PdfWidget(int Page, int Index, PdfFieldType Type, int Flags, string Name, string Label, Rect Area,
    string Value, bool Checked, string[] Options, bool[] Selected, int MaxLen, bool Hidden)
{
    public bool ReadOnly => (Flags & 1) != 0;
    public bool Multiline => Type == PdfFieldType.Text && (Flags & (1 << 12)) != 0;
    public bool Password => Type == PdfFieldType.Text && (Flags & (1 << 13)) != 0;
    public bool EditableCombo => Type == PdfFieldType.Combo && (Flags & (1 << 18)) != 0;
    public bool MultiSelect => Type == PdfFieldType.List && (Flags & (1 << 21)) != 0;
    public bool Fillable => !ReadOnly && !Hidden && Type is PdfFieldType.CheckBox or PdfFieldType.Radio or PdfFieldType.Combo or PdfFieldType.List or PdfFieldType.Text;
}

/// <summary>What the viewer knows about a file's form.</summary>
public sealed record PdfFormInfo(IReadOnlyList<PdfWidget> Widgets, bool OtherScripts);

public enum PdfEditKind : byte { Text = 1, Toggle = 2, Choose = 3 }

/// <summary>One change the user made: the widget, and the typed text or the chosen option numbers.</summary>
public sealed record PdfEdit(PdfEditKind Kind, int Page, int Index, string Text = "", int[]? Choices = null)
{
    public string Name { get; init; } = "";   // the field's, checked against Index: markup removed before it moves the numbers
}

/// <summary>Form fields as they cross the helper's pipe, and the fingerprint a saved file is checked against.</summary>
public static class PdfForms
{
    public const int MaxWidgets = 50_000, MaxText = 1 << 20;
    public const int XfaDynamic = 2, XfaHybrid = 3;   // FPDF_GetFormType

    public static void Write(BinaryWriter o, PdfFormInfo info)
    {
        o.Write(info.OtherScripts);
        o.Write(info.Widgets.Count);
        foreach (var w in info.Widgets)
        {
            o.Write(w.Page); o.Write(w.Index); o.Write((int)w.Type); o.Write(w.Flags); o.Write(w.Name); o.Write(w.Label);
            o.Write((float)w.Area.X); o.Write((float)w.Area.Y); o.Write((float)w.Area.Width); o.Write((float)w.Area.Height);
            o.Write(w.Value); o.Write(w.Checked); o.Write(w.Options.Length);
            for (int i = 0; i < w.Options.Length; i++) { o.Write(w.Options[i]); o.Write(w.Selected[i]); }
            o.Write(w.MaxLen); o.Write(w.Hidden);
        }
    }

    public static PdfFormInfo Read(BinaryReader i)
    {
        bool other = i.ReadBoolean();
        int count = i.ReadInt32();
        if (count < 0 || count > MaxWidgets) throw new InvalidDataException("bad field count");
        var list = new PdfWidget[count];
        for (int n = 0; n < count; n++)
        {
            int page = i.ReadInt32(), index = i.ReadInt32(); var type = (PdfFieldType)i.ReadInt32(); int flags = i.ReadInt32();
            string name = i.ReadString(), label = i.ReadString();
            var area = new Rect(i.ReadSingle(), i.ReadSingle(), Math.Max(0, i.ReadSingle()), Math.Max(0, i.ReadSingle()));
            string value = i.ReadString(); bool on = i.ReadBoolean();
            int options = i.ReadInt32();
            if (options < 0 || options > MaxWidgets) throw new InvalidDataException("bad option count");
            var names = new string[options]; var chosen = new bool[options];
            for (int k = 0; k < options; k++) { names[k] = i.ReadString(); chosen[k] = i.ReadBoolean(); }
            list[n] = new(page, index, type, flags, name, label, area, value, on, names, chosen, i.ReadInt32(), i.ReadBoolean());
        }
        return new(list, other);
    }

    /// <summary>Everything a save has to keep: the form kind, the page count and every field's value and ticks.</summary>
    public static string Digest(int formType, int pages, IEnumerable<PdfWidget> widgets)
    {
        var text = new StringBuilder();
        foreach (var w in widgets)
        {
            text.Append(w.Page).Append('\u0001').Append(w.Index).Append('\u0001').Append(w.Name).Append('\u0001').Append(w.Value).Append('\u0001').Append(w.Checked ? '1' : '0');
            foreach (bool s in w.Selected) text.Append(s ? '1' : '0');
            text.Append('\u0002');
        }
        return $"type={formType} pages={pages} fields={Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..32]}";
    }

    /// <summary>PDFium's incremental save can end in a cross-reference stream without the /Type /XRef the format requires
    /// (PDFium doesn't mind, stricter readers may). It's the last object, so adding it moves nothing that's pointed at.</summary>
    public static byte[] CompleteXref(byte[] pdf)
    {
        int tail = pdf.AsSpan().LastIndexOf("startxref"u8);
        if (tail < 0) return pdf;
        var number = Encoding.ASCII.GetString(pdf, tail + 9, Math.Min(32, pdf.Length - tail - 9)).Split('%')[0].Trim();
        if (!int.TryParse(number, out int at) || at < 0 || at >= tail || pdf.AsSpan(at).StartsWith("xref"u8)) return pdf;
        int open = pdf.AsSpan(at, tail - at).IndexOf("<<"u8), stream = pdf.AsSpan(at, tail - at).IndexOf("stream"u8);
        if (open < 0 || stream < open) return pdf;
        var dictionary = pdf.AsSpan(at + open, stream - open);
        if (dictionary.IndexOf("/Type"u8) >= 0 || dictionary.IndexOf("/W"u8) < 0) return pdf;
        int insert = at + open + 2;
        return [.. pdf.AsSpan(0, insert), .. "/Type/XRef"u8, .. pdf.AsSpan(insert)];
    }

    /// <summary>The next (or previous) fillable field in the file's own order, going round; null when there's none.</summary>
    public static PdfWidget? Next(IReadOnlyList<PdfWidget> widgets, int page, int index, bool back)
    {
        var fillable = widgets.Where(w => w.Fillable).OrderBy(w => w.Page).ThenBy(w => w.Index).ToList();
        if (fillable.Count == 0) return null;
        return back
            ? fillable.LastOrDefault(w => w.Page < page || w.Page == page && w.Index < index) ?? fillable[^1]
            : fillable.FirstOrDefault(w => w.Page > page || w.Page == page && w.Index > index) ?? fillable[0];
    }

    /// <summary>
    /// A form with an XFA layer keeps two copies of its values, and Adobe shows the XFA one: filled through the ordinary
    /// fields it would look blank there. So in the bytes FileHub adds (from <paramref name="from"/> on; the original is
    /// never touched) the /XFA key is renamed, which leaves every offset as it was and Adobe with the ordinary fields.
    /// <paramref name="usageRights"/> does the same to /Perms (Adobe Reader's "extended features", which any change breaks).
    /// Names are only renamed in the file's structure, never inside strings (a typed value) or streams. Returns how many.
    /// </summary>
    public static int DropXfa(byte[] pdf, int from, bool usageRights)
    {
        int renamed = 0, i = Math.Max(0, from);
        static bool Ends(byte c) => c is 0 or 9 or 10 or 12 or 13 or 32 or (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';
        while (i < pdf.Length)
        {
            byte c = pdf[i];
            if (c == '%') { while (i < pdf.Length && pdf[i] is not (10 or 13)) i++; }
            else if (c == '(')
            {
                int depth = 0;
                for (; i < pdf.Length; i++)
                {
                    if (pdf[i] == '\\') { i++; continue; }
                    if (pdf[i] == '(') depth++;
                    else if (pdf[i] == ')' && --depth == 0) { i++; break; }
                }
            }
            else if (c == '<' && i + 1 < pdf.Length && pdf[i + 1] == '<') i += 2;
            else if (c == '<') { while (i < pdf.Length && pdf[i] != '>') i++; i++; }
            else if (c == '/')
            {
                int end = i + 1;
                while (end < pdf.Length && !Ends(pdf[end])) end++;
                var name = pdf.AsSpan(i + 1, end - i - 1);
                if (name.SequenceEqual("XFA"u8) || usageRights && name.SequenceEqual("Perms"u8)) { pdf[end - 1] = (byte)'_'; renamed++; }
                i = end;
            }
            else if (c == 's' && pdf.AsSpan(i).StartsWith("stream"u8) && i + 6 < pdf.Length && pdf[i + 6] is 10 or 13)
            {
                int at = pdf.AsSpan(i + 6).IndexOf("endstream"u8);
                i = at < 0 ? pdf.Length : i + 6 + at + 9;
            }
            else i++;
        }
        return renamed;
    }
}
