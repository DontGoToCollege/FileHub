using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace FileHub.Core.Pdf;

/// <summary>The background helper's two jobs for <see cref="Core.Shell.Pdfium"/>: a file's first page as a thumbnail, and
/// its text for the content index. Each file is loaded, used and closed within the one request.</summary>
internal static unsafe partial class PdfHost
{
    /// <summary>Runs <paramref name="use"/> on the file's document; false when it can't be read or opened (damaged, or a password).</summary>
    private static bool WithDocument(string path, Action<IntPtr> use)
    {
        byte* data = null;
        IntPtr doc = IntPtr.Zero;
        try
        {
            using (var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.SequentialScan))
            {
                long length = RandomAccess.GetLength(handle);
                if (length > Core.Shell.Pdfium.MaxFile) return false;   // shortcut: whole file read into memory, fine for PDFs under 256 MB
                data = (byte*)NativeMemory.Alloc((nuint)Math.Max(1, length));
                for (long at = 0; at < length;)
                {
                    int got = RandomAccess.Read(handle, new Span<byte>(data + at, (int)Math.Min(length - at, 1 << 24)), at);
                    if (got <= 0) return false;
                    at += got;
                }
                doc = PdfNative.LoadMemDocument(data, (int)length, null);
            }
            if (doc == IntPtr.Zero) return false;
            use(doc);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        finally
        {
            if (doc != IntPtr.Zero) PdfNative.CloseDocument(doc);
            NativeMemory.Free(data);
        }
    }

    /// <summary>Ok, width, height, then page <paramref name="number"/> as BGRx in the shared pixels, form fields drawn; or Failed.</summary>
    private static void Thumb(byte* shared, string path, int size, int number, BinaryWriter output)
    {
        int w = 0, h = 0;
        WithDocument(path, doc =>
        {
            PdfNative.SizeF s;
            if (PdfNative.GetPageCount(doc) <= number || PdfNative.GetPageSizeByIndex(doc, number, &s) == 0 || !(s.Width > 0 && s.Height > 0)) return;
            double k = Math.Clamp(size, 16, 4096) / (double)Math.Max(s.Width, s.Height);
            int width = Math.Max(1, (int)(s.Width * k)), height = Math.Max(1, (int)(s.Height * k));
            var info = NativeMemory.AllocZeroed(1024);
            *(int*)info = 1;   // FPDF_FORMFILLINFO version 1, no callbacks (as in Open)
            IntPtr form = PdfNative.InitForms(doc, info), page = IntPtr.Zero, bitmap = IntPtr.Zero;
            try
            {
                page = PdfNative.LoadPage(doc, number);
                if (page == IntPtr.Zero) return;
                if (form != IntPtr.Zero) PdfNative.FormAfterLoadPage(page, form);
                bitmap = PdfNative.CreateBitmap(width, height, PdfNative.Bgra, shared + PixelsAt, width * 4);
                if (bitmap == IntPtr.Zero) return;
                PdfNative.FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
                PdfNative.RenderBitmap(bitmap, page, 0, 0, width, height, 0, PdfNative.Annot);
                if (form != IntPtr.Zero) PdfNative.DrawForms(form, bitmap, page, 0, 0, width, height, 0, PdfNative.Annot);
                (w, h) = (width, height);
            }
            finally
            {
                if (bitmap != IntPtr.Zero) PdfNative.DestroyBitmap(bitmap);
                if (page != IntPtr.Zero)
                {
                    if (form != IntPtr.Zero) PdfNative.FormBeforeClosePage(page, form);
                    PdfNative.ClosePage(page);
                }
                if (form != IntPtr.Zero) PdfNative.ExitForms(form);
                NativeMemory.Free(info);
            }
        });
        output.Write(w > 0 ? Ok : Failed);
        if (w > 0) { output.Write(w); output.Write(h); }
    }

    /// <summary>The pages' text up to <paramref name="maxChars"/>; "" for a scanned, damaged or password-protected file.</summary>
    private static void DocumentText(string path, long maxChars, BinaryWriter output)
    {
        var text = new StringBuilder();
        WithDocument(path, doc =>
        {
            int pages = PdfNative.GetPageCount(doc);
            for (int i = 0; i < pages && text.Length < maxChars; i++)
            {
                IntPtr page = PdfNative.LoadPage(doc, i), words = IntPtr.Zero;
                if (page == IntPtr.Zero) continue;
                try
                {
                    words = PdfNative.TextLoadPage(page);
                    int n = words == IntPtr.Zero ? 0 : PdfNative.TextCountChars(words);
                    if (n <= 0) continue;
                    var buffer = new char[n + 1];   // UTF-16, with the terminator
                    fixed (char* p = buffer)
                    {
                        int got = PdfNative.TextGetText(words, 0, n, p);
                        if (got > 1) text.Append(p, got - 1).Append('\n');
                    }
                }
                finally
                {
                    if (words != IntPtr.Zero) PdfNative.TextClosePage(words);
                    PdfNative.ClosePage(page);
                }
            }
        });
        output.Write(text.ToString(0, (int)Math.Min(text.Length, maxChars)));
    }
}
