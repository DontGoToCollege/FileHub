using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>A PDF's first page drawn, or its text read, by PDFium from FileHub's library (<see cref="Library.Pdfium"/>); null without it.</summary>
public static class Pdfium
{
    private static readonly object Lock = new();   // PDFium isn't thread-safe: one page at a time
    private static IntPtr _lib;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void InitFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr LoadMemFn(IntPtr data, int size, string? password);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void CloseDocFn(IntPtr doc);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr LoadPageFn(IntPtr doc, int index);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ClosePageFn(IntPtr page);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate float PageSizeFn(IntPtr page);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr BitmapCreateFn(int w, int h, int alpha);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FillRectFn(IntPtr bmp, int l, int t, int w, int h, uint color);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void RenderFn(IntPtr bmp, IntPtr page, int x, int y, int w, int h, int rotate, int flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr BufferFn(IntPtr bmp);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int StrideFn(IntPtr bmp);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void DestroyFn(IntPtr bmp);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int PageCountFn(IntPtr doc);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr TextLoadFn(IntPtr page);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void TextCloseFn(IntPtr textPage);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int TextCountFn(IntPtr textPage);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int TextGetFn(IntPtr textPage, int start, int count, IntPtr buffer);   // UTF-16, count + 1 units

    private static LoadMemFn _loadMem = null!; private static CloseDocFn _closeDoc = null!; private static LoadPageFn _loadPage = null!;
    private static ClosePageFn _closePage = null!; private static PageSizeFn _width = null!, _height = null!; private static BitmapCreateFn _create = null!;
    private static FillRectFn _fill = null!; private static RenderFn _render = null!; private static BufferFn _buffer = null!; private static StrideFn _stride = null!;
    private static DestroyFn _destroy = null!; private static PageCountFn _pageCount = null!; private static TextLoadFn _textLoad = null!;
    private static TextCloseFn _textClose = null!; private static TextCountFn _textCount = null!; private static TextGetFn _textGet = null!;

    /// <summary>Biggest PDF read whole into memory (thumbnail or text).</summary>
    public const long MaxFile = 256L << 20;

    private static T Fn<T>(string name) => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_lib, name));

    private static bool Load()
    {
        if (_lib != IntPtr.Zero) return true;
        if (Library.Pdfium.MainPath is not { } dll) return false;
        try
        {
            _lib = NativeLibrary.Load(dll);
            Fn<InitFn>("FPDF_InitLibrary")();
            _loadMem = Fn<LoadMemFn>("FPDF_LoadMemDocument"); _closeDoc = Fn<CloseDocFn>("FPDF_CloseDocument");
            _loadPage = Fn<LoadPageFn>("FPDF_LoadPage"); _closePage = Fn<ClosePageFn>("FPDF_ClosePage");
            _width = Fn<PageSizeFn>("FPDF_GetPageWidthF"); _height = Fn<PageSizeFn>("FPDF_GetPageHeightF");
            _create = Fn<BitmapCreateFn>("FPDFBitmap_Create"); _fill = Fn<FillRectFn>("FPDFBitmap_FillRect");
            _render = Fn<RenderFn>("FPDF_RenderPageBitmap"); _buffer = Fn<BufferFn>("FPDFBitmap_GetBuffer");
            _stride = Fn<StrideFn>("FPDFBitmap_GetStride"); _destroy = Fn<DestroyFn>("FPDFBitmap_Destroy");
            _pageCount = Fn<PageCountFn>("FPDF_GetPageCount"); _textLoad = Fn<TextLoadFn>("FPDFText_LoadPage");
            _textClose = Fn<TextCloseFn>("FPDFText_ClosePage"); _textCount = Fn<TextCountFn>("FPDFText_CountChars");
            _textGet = Fn<TextGetFn>("FPDFText_GetText");
            return true;
        }
        catch (Exception ex) { Log.Warn("PDFium didn't load: " + ex.Message); _lib = IntPtr.Zero; return false; }
    }

    public static BitmapSource? FirstPage(string path, int size)
    {
        byte[] data;
        try
        {
            var fi = new FileInfo(path);
            if (fi.Length > MaxFile) return null;   // shortcut: whole file read into memory, fine for PDFs under 256 MB
            data = File.ReadAllBytes(path);   // from memory: PDFium's own file loader takes only ANSI paths
        }
        catch { return null; }
        lock (Lock)
        {
            if (!Load()) return null;
            var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            IntPtr doc = IntPtr.Zero, page = IntPtr.Zero, bmp = IntPtr.Zero;
            try
            {
                doc = _loadMem(pin.AddrOfPinnedObject(), data.Length, null);
                if (doc == IntPtr.Zero) return null;   // damaged or password-protected
                page = _loadPage(doc, 0);
                if (page == IntPtr.Zero) return null;
                double pw = _width(page), ph = _height(page);
                if (pw <= 0 || ph <= 0) return null;
                double s = size / Math.Max(pw, ph);
                int w = Math.Max(1, (int)(pw * s)), h = Math.Max(1, (int)(ph * s));
                bmp = _create(w, h, 0);
                if (bmp == IntPtr.Zero) return null;
                _fill(bmp, 0, 0, w, h, 0xFFFFFFFF);
                _render(bmp, page, 0, 0, w, h, 0, 0x01);   // FPDF_ANNOT: with annotations, BGRx like Bgr32
                int stride = _stride(bmp);
                var b = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, _buffer(bmp), stride * h, stride);
                b.Freeze();
                return b;
            }
            catch (Exception ex) { Log.Warn("PDF thumbnail failed for " + path + ": " + ex.Message); return null; }
            finally
            {
                if (bmp != IntPtr.Zero) _destroy(bmp);
                if (page != IntPtr.Zero) _closePage(page);
                if (doc != IntPtr.Zero) _closeDoc(doc);
                pin.Free();
            }
        }
    }

    /// <summary>The text of a PDF's pages, up to <paramref name="maxChars"/>; "" for a scanned (picture-only), damaged or
    /// password-protected one; null when PDFium isn't there (so the file is read again once it is).</summary>
    public static string? Text(string path, long maxChars)
    {
        if (!Library.Pdfium.Installed) return null;
        lock (Lock)   // the file is read inside too: parallel content readers would each hold a whole PDF in memory
        {
            if (!Load()) return null;
            byte[] data;
            try { if (new FileInfo(path).Length > MaxFile) return ""; data = File.ReadAllBytes(path); }
            catch (Exception ex) { Log.Warn("PDF text: can't read " + path + ": " + ex.Message); return ""; }
            var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            IntPtr doc = IntPtr.Zero;
            var sb = new System.Text.StringBuilder();
            try
            {
                doc = _loadMem(pin.AddrOfPinnedObject(), data.Length, null);
                if (doc == IntPtr.Zero) return "";
                int pages = _pageCount(doc);
                for (int i = 0; i < pages && sb.Length < maxChars; i++)
                {
                    IntPtr page = _loadPage(doc, i), text = IntPtr.Zero;
                    if (page == IntPtr.Zero) continue;
                    try
                    {
                        text = _textLoad(page);
                        if (text == IntPtr.Zero) continue;
                        int n = _textCount(text);
                        if (n <= 0) continue;
                        // a native buffer: a char[] is marshalled 1 byte a char, and PDFium's UTF-16 overran it (0.3.122 crashed)
                        IntPtr buf = Marshal.AllocHGlobal((n + 1) * 2);
                        try
                        {
                            int got = _textGet(text, 0, n, buf);
                            if (got > 1) sb.Append(Marshal.PtrToStringUni(buf, got - 1)).Append('\n');
                        }
                        finally { Marshal.FreeHGlobal(buf); }
                    }
                    finally
                    {
                        if (text != IntPtr.Zero) _textClose(text);
                        _closePage(page);
                    }
                }
                return sb.Length > maxChars ? sb.ToString(0, (int)maxChars) : sb.ToString();
            }
            catch (Exception ex) { Log.Warn("PDF text failed for " + path + ": " + ex.Message); return sb.ToString(); }
            finally
            {
                if (doc != IntPtr.Zero) _closeDoc(doc);
                pin.Free();
            }
        }
    }
}
