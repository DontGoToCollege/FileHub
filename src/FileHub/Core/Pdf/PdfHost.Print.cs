using System.Drawing.Printing;
using System.IO;
using System.Runtime.InteropServices;

namespace FileHub.Core.Pdf;

/// <summary>
/// Printing, in the helper process: Windows' printer path doesn't draw form fields, so each page is flattened (in memory;
/// the file is never written) and drawn on the printer's device context. A driver that rejects the first page gets the job
/// again as 300 dpi pictures.
/// </summary>
internal static unsafe partial class PdfHost
{
    private static readonly HashSet<int> Flattened = new(), Unflattened = new();

    private static void Print(BinaryReader input, BinaryWriter output, byte* shared)
    {
        string printer = input.ReadString(), file = input.ReadString(), title = input.ReadString();
        int copies = input.ReadInt32(); var sides = (PrintSides)input.ReadInt32();
        bool actual = input.ReadBoolean(), grey = input.ReadBoolean(), picture = input.ReadBoolean();
        var pages = new int[input.ReadInt32()];
        for (int i = 0; i < pages.Length; i++) pages[i] = input.ReadInt32();
        IntPtr portrait = IntPtr.Zero, landscape = IntPtr.Zero;
        byte status = Failed;
        string message = "";
        try
        {
            // flattening reads only what a page has of its own (PushedDown); over 512 MB it's left as it is
            if (_data != null && Flattened.Count == 0)
                try
                {
                    byte[] down;
                    fixed (byte* p = _key) down = PushedDown(new ReadOnlySpan<byte>(_data, (int)_length).ToArray(), _key.Length <= 1 ? null : p);
                    Use(Native(down), down.Length);
                }
                catch (Exception e) when (e is InvalidDataException or FormatException or OverflowException) { }
            var settings = new PrinterSettings { PrinterName = printer };
            if (!settings.IsValid) throw new InvalidOperationException("The printer isn't available.");
            settings.Copies = 1;
            if (settings.CanDuplex) settings.Duplex = sides switch { PrintSides.LongEdge => Duplex.Vertical, PrintSides.ShortEdge => Duplex.Horizontal, _ => Duplex.Simplex };
            var paper = (PageSettings)settings.DefaultPageSettings.Clone();
            paper.Color = !grey;
            paper.Landscape = false; portrait = settings.GetHdevmode(paper);
            paper.Landscape = true; landscape = settings.GetHdevmode(paper);
            var sequence = PdfPrint.Sequence(pages, copies, sides != PrintSides.One && settings.CanDuplex).ToArray();
            (status, message) = SendJob(output, (int*)shared, printer, file, title, sequence, GlobalLock(portrait), GlobalLock(landscape), actual, grey, picture, out bool retry);
            if (retry && !picture)
                (status, message) = SendJob(output, (int*)shared, printer, file, title, sequence, GlobalLock(portrait), GlobalLock(landscape), actual, grey, true, out _);
        }
        catch (Exception e) { status = Failed; message = e.Message; }
        finally
        {
            if (portrait != IntPtr.Zero) GlobalFree(portrait);
            if (landscape != IntPtr.Zero) GlobalFree(landscape);
        }
        output.Write(status);
        output.Write(message);
    }

    /// <summary>One whole job. Retry: a page failed before anything had gone to the paper.</summary>
    private static (byte, string) SendJob(BinaryWriter output, int* cancel, string printer, string file, string title, int[] sequence,
        IntPtr portrait, IntPtr landscape, bool actual, bool grey, bool picture, out bool retry)
    {
        retry = false;
        int count = PdfNative.GetPageCount(_doc);
        bool Wide(int index) { PdfNative.SizeF s; return PdfNative.GetPageSizeByIndex(_doc, index, &s) != 0 && s.Width > s.Height; }
        bool wide = sequence.Length > 0 && sequence[0] >= 0 && Wide(sequence[0]);
        IntPtr dc = CreateDCW("WINSPOOL", printer, null, wide ? landscape : portrait);
        if (dc == IntPtr.Zero) return (Failed, "The printer didn't answer.");
        bool open = false;
        fixed (char* name = title)
        fixed (char* to = file)
        try
        {
            var info = new DocInfo { Size = sizeof(DocInfo), Name = name, Output = file.Length > 0 ? to : null };
            if (StartDocW(dc, &info) <= 0)
                return Marshal.GetLastWin32Error() == 1223 /* ERROR_CANCELLED */ ? (Cancelled, "") : (Failed, "The printer didn't accept the job.");
            open = true;
            for (int i = 0; i < sequence.Length; i++)
            {
                if (Volatile.Read(ref *cancel) == PrintRequest) return (Cancelled, "");
                int index = sequence[i];
                if (index >= count) return (Failed, "The file has fewer pages than before.");
                if (index >= 0 && Wide(index) != wide)
                {
                    wide = !wide;
                    ResetDCW(dc, wide ? landscape : portrait);
                }
                bool ok = StartPage(dc) > 0;
                if (ok && index >= 0)
                {
                    int saved = SaveDC(dc);
                    ok = DrawPage(dc, index, actual, grey, picture);
                    RestoreDC(dc, saved);
                }
                if (ok) ok = EndPage(dc) > 0;
                if (!ok)
                {
                    retry = i == 0;
                    return (Failed, $"The printer failed on page {index + 1}." + (picture ? "" : " \"Print as picture\" may get it through."));
                }
                output.Write(PrintProgress); output.Write(i + 1); output.Write(sequence.Length); output.Flush();
            }
            if (Volatile.Read(ref *cancel) == PrintRequest) return (Cancelled, "");
            open = false;
            return EndDoc(dc) > 0 ? (Ok, "") : (Failed, "The printer didn't finish the job.");
        }
        finally
        {
            if (open) AbortDoc(dc);
            DeleteDC(dc);
        }
    }

    private static bool DrawPage(IntPtr dc, int index, bool actual, bool grey, bool picture)
    {
        Flatten(index);
        IntPtr page = PdfNative.LoadPage(_doc, index);
        if (page == IntPtr.Zero) return false;
        bool forms = Unflattened.Contains(index) && _form != IntPtr.Zero;
        if (forms) PdfNative.FormAfterLoadPage(page, _form);
        try
        {
            PdfNative.SizeF size;
            if (PdfNative.GetPageSizeByIndex(_doc, index, &size) == 0) return false;
            var sheet = new PrintSheet(GetDeviceCaps(dc, 110), GetDeviceCaps(dc, 111), GetDeviceCaps(dc, 112), GetDeviceCaps(dc, 113),
                GetDeviceCaps(dc, 8), GetDeviceCaps(dc, 10), GetDeviceCaps(dc, 88), GetDeviceCaps(dc, 90));
            var (x, y, w, h) = PdfPrint.Place(size.Width, size.Height, sheet, actual);
            int flags = PdfNative.Annot | PdfNative.Printing | (grey ? PdfNative.Grayscale : 0);
            // a page whose fields couldn't be flattened is printed as a picture, the only way its fields show
            if (!picture && !forms) { PdfNative.RenderPage(dc, page, x, y, w, h, 0, flags); return true; }
            return DrawPicture(dc, page, sheet, x, y, w, h, flags, forms);
        }
        finally
        {
            if (forms) PdfNative.FormBeforeClosePage(page, _form);
            PdfNative.ClosePage(page);
        }
    }

    private static bool DrawPicture(IntPtr dc, IntPtr page, PrintSheet s, int x, int y, int w, int h, int flags, bool forms)
    {
        // only the part on the paper is drawn (an actual-size poster would be gigabytes), at 300 dpi or less
        int left = Math.Max(0, x), top = Math.Max(0, y), right = Math.Min(s.AreaW, x + w), bottom = Math.Min(s.AreaH, y + h);
        if (right <= left || bottom <= top) return true;
        double kx = Math.Min(1.0, 300.0 / s.DpiX), ky = Math.Min(1.0, 300.0 / s.DpiY);
        int bw = Math.Clamp((int)Math.Round((right - left) * kx), 1, 10000), bh = Math.Clamp((int)Math.Round((bottom - top) * ky), 1, 10000);
        byte* bits = (byte*)NativeMemory.Alloc((nuint)bw * 4 * (nuint)bh);
        IntPtr bitmap = PdfNative.CreateBitmap(bw, bh, PdfNative.Bgra, bits, bw * 4);
        try
        {
            if (bitmap == IntPtr.Zero) return false;
            PdfNative.FillRect(bitmap, 0, 0, bw, bh, 0xFFFFFFFF);
            double fx = bw / (double)(right - left), fy = bh / (double)(bottom - top);
            int sx = (int)Math.Round((x - left) * fx), sy = (int)Math.Round((y - top) * fy), sw = (int)Math.Round(w * fx), sh = (int)Math.Round(h * fy);
            PdfNative.RenderBitmap(bitmap, page, sx, sy, sw, sh, 0, flags);
            if (forms) PdfNative.DrawForms(_form, bitmap, page, sx, sy, sw, sh, 0, flags);
            var header = new BitmapHeader { Size = sizeof(BitmapHeader), Width = bw, Height = -bh, Planes = 1, BitCount = 32 };
            SetStretchBltMode(dc, 4 /* HALFTONE */);
            SetBrushOrgEx(dc, 0, 0, IntPtr.Zero);
            int lines = StretchDIBits(dc, left, top, right - left, bottom - top, 0, 0, bw, bh, bits, &header, 0, 0x00CC0020 /* SRCCOPY */);
            return lines != 0 && lines != -1;
        }
        finally
        {
            if (bitmap != IntPtr.Zero) PdfNative.DestroyBitmap(bitmap);
            NativeMemory.Free(bits);
        }
    }

    /// <summary>Makes a page's form fields and markup part of the page, in memory, once.</summary>
    private static void Flatten(int index)
    {
        if (Flattened.Contains(index) || Unflattened.Contains(index)) return;
        IntPtr page = PdfNative.LoadPage(_doc, index);
        if (page == IntPtr.Zero) return;
        // loading it in the form module gives fields that have no stored appearance one
        if (_form != IntPtr.Zero) { PdfNative.FormAfterLoadPage(page, _form); PdfNative.FormBeforeClosePage(page, _form); }
        int done = PdfNative.FlattenPage(page, 1 /* FLAT_PRINT */);
        PdfNative.ClosePage(page);
        (done == 0 /* FLATTEN_FAIL */ ? Unflattened : Flattened).Add(index);
    }

    [StructLayout(LayoutKind.Sequential)] private struct DocInfo { public int Size; public char* Name, Output, DataType; public int Type; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader { public int Size, Width, Height; public short Planes, BitCount; public int Compression, SizeImage, XPels, YPels, Used, Important; }

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateDCW(string driver, string device, string? port, IntPtr devmode);
    [DllImport("gdi32.dll")] private static extern IntPtr ResetDCW(IntPtr dc, IntPtr devmode);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(IntPtr dc, int index);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern int StartDocW(IntPtr dc, DocInfo* info);
    [DllImport("gdi32.dll")] private static extern int StartPage(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int EndPage(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int EndDoc(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int AbortDoc(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int SaveDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool RestoreDC(IntPtr dc, int saved);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr old);
    [DllImport("gdi32.dll")] private static extern int StretchDIBits(IntPtr dc, int x, int y, int w, int h, int sx, int sy, int sw, int sh, void* bits, BitmapHeader* info, uint usage, uint rop);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr handle);
}
