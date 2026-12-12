using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>A PDF's first page drawn by PDFium from FileHub's library (<see cref="Library.Pdfium"/>); null without it.</summary>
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

    private static LoadMemFn _loadMem = null!; private static CloseDocFn _closeDoc = null!; private static LoadPageFn _loadPage = null!;
    private static ClosePageFn _closePage = null!; private static PageSizeFn _width = null!, _height = null!; private static BitmapCreateFn _create = null!;
    private static FillRectFn _fill = null!; private static RenderFn _render = null!; private static BufferFn _buffer = null!; private static StrideFn _stride = null!;
    private static DestroyFn _destroy = null!;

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
            if (fi.Length > 512L << 20) return null;   // shortcut: whole file read into memory, fine for PDFs under 512 MB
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
}
