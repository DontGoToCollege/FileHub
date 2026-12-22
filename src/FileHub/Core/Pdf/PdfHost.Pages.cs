using System.IO;
using System.Runtime.InteropServices;

namespace FileHub.Core.Pdf;

/// <summary>
/// The page manager's new file, made in a helper of its own: added pages are put at the end by PDFium, the pages are put in
/// order by <see cref="PdfRewrite"/>, PDFium writes the whole file afresh (so removed content is gone), and the result is
/// compared with what went in, page by page and field by field, before it's handed back. Nothing here writes a file.
/// </summary>
internal static unsafe partial class PdfHost
{
    /// <summary>A file's bytes in native memory.</summary>
    private static byte* Native(byte[] bytes)
    {
        byte* data = (byte*)NativeMemory.Alloc((nuint)Math.Max(1, bytes.Length));
        bytes.CopyTo(new Span<byte>(data, bytes.Length));
        return data;
    }

    /// <summary>The same file with everything the page tree hands down written on the pages themselves. PDFium's flattening
    /// (and its page moving) only reads what a page has of its own, and would give such a page Letter size and no fonts.</summary>
    private static byte[] PushedDown(byte[] bytes, byte* password)
    {
        fixed (byte* data = bytes)
        {
            IntPtr doc = PdfNative.LoadMemDocument(data, bytes.Length, password);
            if (doc == IntPtr.Zero) throw new InvalidDataException("The file can't be opened");
            try
            {
                var whole = Save(doc, PdfNative.FullSave) ?? throw new InvalidDataException("PDFium couldn't write the file");
                int count = PdfNative.GetPageCount(doc);
                return PdfRewrite.Arrange(whole, count, Enumerable.Range(0, count).ToArray(), new int[count]);
            }
            finally { PdfNative.CloseDocument(doc); }
        }
    }

    private static void Build(BinaryReader input, BinaryWriter output)
    {
        string password = input.ReadString();
        var sources = new string[Math.Clamp(input.ReadInt32(), 1, 1000)];
        for (int i = 0; i < sources.Length; i++) sources[i] = input.ReadString();
        var items = new PdfPageItem[Math.Clamp(input.ReadInt32(), 0, 100_000)];
        for (int i = 0; i < items.Length; i++)
        {
            int source = input.ReadInt32(), page = input.ReadInt32(), turn = input.ReadInt32();
            float w = input.ReadSingle(), h = input.ReadSingle();
            PdfPagePicture? picture = input.ReadBoolean()
                ? new(input.ReadBytes(input.ReadInt32()), input.ReadInt32(), input.ReadInt32(), input.ReadDouble(), input.ReadDouble()) : null;
            items[i] = new(source, page, turn, w, h, picture);
        }
        try
        {
            var (bytes, expected) = Put(password, sources, items);
            output.Write(Ok);
            output.Write(bytes.Length);
            output.Write(bytes);
            output.Write(expected);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or FormatException or OverflowException or ArgumentException or KeyNotFoundException)
        {
            Refuse(output, e.Message);
        }
    }

    private static (byte[] Bytes, string Expected) Put(string password, string[] sources, PdfPageItem[] items)
    {
        if (items.Length == 0) throw new InvalidDataException("A PDF needs at least one page");
        _key = System.Text.Encoding.UTF8.GetBytes(password + "\0");
        var file = File.ReadAllBytes(sources[0]);
        if (!Use(Native(file), file.Length)) throw new InvalidDataException("The file can't be opened");
        if (_formType == PdfForms.XfaDynamic) throw new InvalidDataException("This is an Adobe XFA form: its pages can't be changed");
        int own = PdfNative.GetPageCount(_doc);

        // added pages go at the end, in any order; order[] then says where each belongs
        var order = new int[items.Length];
        foreach (var group in items.Select((item, at) => (item, at)).Where(x => x.item.Source > 0).GroupBy(x => x.item.Source))
            Import(sources[group.Key], group.ToList(), order);
        for (int i = 0; i < items.Length; i++)
        {
            var item = items[i];
            if (item.Source == 0) order[i] = item.Page >= 0 && item.Page < own ? item.Page : throw new InvalidDataException("A page isn't there any more");
            else if (item.Source < 0) order[i] = Blank(item);
        }

        var whole = Save(_doc, PdfNative.FullSave) ?? throw new InvalidDataException("PDFium couldn't write the file");
        if (!Use(Native(whole), whole.Length)) throw new InvalidDataException("The new file couldn't be read back");
        var prints = Enumerable.Range(0, PdfNative.GetPageCount(_doc)).Select(PageSum).ToArray();
        var fields = Scan();

        var turns = items.Select(i => ((i.Turn % 4) + 4) % 4).ToArray();
        var arranged = PdfRewrite.Arrange(whole, own, order, turns);
        if (!Use(Native(arranged), arranged.Length)) throw new InvalidDataException("The new file couldn't be read back");
        var result = Save(_doc, PdfNative.FullSave) ?? throw new InvalidDataException("PDFium couldn't write the file");
        PdfForms.DropXfa(result, 0, true);   // the XFA layer describes the old pages, and a rewrite breaks usage rights
        if (result.Length > InMemoryMax) throw new InvalidDataException("The result would be over 512 MB");
        if (!Use(Native(result), result.Length)) throw new InvalidDataException("The new file couldn't be read back");

        // nothing is handed back unless every page and field is where it belongs
        int count = PdfNative.GetPageCount(_doc);
        if (count != items.Length) throw new InvalidDataException($"The result has {count} pages instead of {items.Length}; nothing was changed");
        for (int i = 0; i < count; i++)
        {
            var was = prints[order[i]];
            if (turns[i] % 2 != 0) was = was with { Width = was.Height, Height = was.Width };
            if (PageSum(i) != was) throw new InvalidDataException($"Page {i + 1} wouldn't come out as it is now; nothing was changed");
        }
        var after = Scan();
        var byPage = fields.ToLookup(f => f.Page);
        var expected = items.Select((_, i) => byPage[order[i]].Select(f => f with { Page = i })).SelectMany(f => f);
        int type = PdfNative.GetFormType(_doc);
        if (PdfForms.Digest(type, count, after) != PdfForms.Digest(type, count, expected))
            throw new InvalidDataException("Some form fields would be lost or changed; nothing was changed");
        return (result, PdfForms.Digest(type, count, after) + MarkDigest(Enumerable.Range(0, count).ToArray()));
    }

    private sealed record Sum(int Width, int Height, int Objects, int Annots, int Letters);

    private static Sum PageSum(int index)
    {
        var size = SizeOf(index);
        IntPtr page = Load(index);
        if (page == IntPtr.Zero) throw new InvalidDataException($"Page {index + 1} is damaged");
        IntPtr text = PdfNative.TextLoadPage(page);
        var sum = new Sum((int)Math.Round(size.Width), (int)Math.Round(size.Height), PdfNative.CountObjects(page),
            PdfNative.AnnotCount(page), text == IntPtr.Zero ? -1 : Letters(text));
        if (text != IntPtr.Zero) PdfNative.TextClosePage(text);
        Unload(page);
        return sum;
    }

    /// <summary>The page's visible characters: the spaces and line ends PDFium makes up depend on how the page is turned.</summary>
    private static int Letters(IntPtr text)
    {
        var chars = new char[Math.Clamp(PdfNative.TextCountChars(text), 0, PdfText.MaxChars) + 1];
        fixed (char* p = chars) if (chars.Length > 1) PdfNative.TextGetText(text, 0, chars.Length - 1, p);
        return chars.Count(c => c > ' ' && !char.IsWhiteSpace(c));
    }

    /// <summary>Adds the asked-for pages of another file. One with a form is flattened first: two forms can't be one.</summary>
    private static void Import(string path, List<(PdfPageItem Item, int At)> wanted, int[] order)
    {
        var bytes = File.ReadAllBytes(path);
        for (int pass = 0; ; pass++)
        {
            byte* data = Native(bytes);
            IntPtr from = PdfNative.LoadMemDocument(data, bytes.Length, null);
            try
            {
                if (from == IntPtr.Zero) throw new InvalidDataException("An inserted file can't be opened (damaged, or it needs a password)");
                if (pass == 0 && PdfNative.GetFormType(from) != 0)
                {
                    bytes = FlatCopy(bytes, null) ?? throw new InvalidDataException("An inserted form couldn't be made part of its pages");
                    continue;
                }
                var pages = wanted.Select(w => w.Item.Page).Distinct().ToArray();
                if (pages.Any(p => p < 0 || p >= PdfNative.GetPageCount(from))) throw new InvalidDataException("An inserted page isn't there");
                int end = PdfNative.GetPageCount(_doc);
                fixed (int* p = pages)
                    if (PdfNative.ImportPages(_doc, from, p, (uint)pages.Length, end) == 0) throw new InvalidDataException("The pages couldn't be inserted");
                foreach (var (item, at) in wanted) order[at] = end + Array.IndexOf(pages, item.Page);
                return;
            }
            finally
            {
                if (from != IntPtr.Zero) PdfNative.CloseDocument(from);
                NativeMemory.Free(data);
            }
        }
    }

    /// <summary>A new page at the end, empty or with a picture in the middle of it; its place.</summary>
    private static int Blank(PdfPageItem item)
    {
        int at = PdfNative.GetPageCount(_doc);
        double width = Math.Clamp(item.W, 3, 14400), height = Math.Clamp(item.H, 3, 14400);
        IntPtr page = PdfNative.NewPage(_doc, at, width, height);
        if (page == IntPtr.Zero) throw new InvalidDataException("A page couldn't be added");
        try
        {
            if (item.Picture is not { } picture) return at;
            IntPtr image = PdfNative.NewImageObject(_doc);
            bool ok = image != IntPtr.Zero;
            if (ok && picture.RawWidth == 0)
            {
                _jpeg = picture.Data;
                var access = new PdfNative.FileAccessInfo { Length = (uint)picture.Data.Length, GetBlock = &ReadJpeg };
                ok = PdfNative.LoadJpegInline(null, 0, image, &access) != 0;
                _jpeg = null;
            }
            else if (ok)
            {
                if (picture.RawHeight <= 0 || picture.Data.Length != (long)picture.RawWidth * picture.RawHeight * 4) throw new InvalidDataException("That picture can't be added");
                fixed (byte* pixels = picture.Data)
                {
                    IntPtr bitmap = PdfNative.CreateBitmap(picture.RawWidth, picture.RawHeight, PdfNative.Bgra, pixels, picture.RawWidth * 4);
                    ok = bitmap != IntPtr.Zero && PdfNative.SetImageBitmap(null, 0, image, bitmap) != 0;
                    if (bitmap != IntPtr.Zero) PdfNative.DestroyBitmap(bitmap);
                }
            }
            if (!ok) throw new InvalidDataException("That picture can't be added");
            double fit = Math.Min(width / Math.Max(1, picture.Width), height / Math.Max(1, picture.Height));
            double w = picture.Width * fit, h = picture.Height * fit;
            PdfNative.TransformObject(image, w, 0, 0, h, (width - w) / 2, (height - h) / 2);
            PdfNative.InsertObject(page, image);
            if (PdfNative.GenerateContent(page) == 0) throw new InvalidDataException("That picture can't be added");
            return at;
        }
        finally { PdfNative.ClosePage(page); }
    }
}
