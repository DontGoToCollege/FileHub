using System.Runtime.InteropServices;

namespace FileHub.Core.Pdf;

/// <summary>The PDFium functions the viewer's helper process calls (see <see cref="PdfHost"/>); nothing here runs inside
/// FileHub itself. PDFium isn't thread-safe: the helper calls all of it from one thread.</summary>
internal static unsafe partial class PdfNative
{
    public const int Annot = 0x01;                                                  // FPDF_ANNOT
    public const int Bgra = 4;                                                      // FPDFBitmap_BGRA: with an alpha channel, form text is smoothed in grey (BGRx gives it colour fringes)
    public const int Grayscale = 0x08, Printing = 0x800;                            // FPDF_GRAYSCALE, FPDF_PRINTING
    public const uint ErrorPassword = 4;

    [StructLayout(LayoutKind.Sequential)] public struct SizeF { public float Width, Height; }

    /// <summary>IFSDK_PAUSE: PDFium asks between slices whether to stop.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Pause
    {
        public int Version;
        public delegate* unmanaged[Cdecl]<Pause*, int> NeedToPauseNow;
        public int* Cancel;   // our own: the shared "cancel this request" slot
        public int Request;
    }

    /// <summary>FPDF_FILEACCESS, for files too big to hold in memory ("unsigned long" is 32-bit on Windows).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct FileAccessInfo
    {
        public uint Length;
        public delegate* unmanaged[Cdecl]<IntPtr, uint, byte*, uint, int> GetBlock;
        public IntPtr Param;
    }

    public static delegate* unmanaged[Cdecl]<void> InitLibrary;
    public static delegate* unmanaged[Cdecl]<void*, int, byte*, IntPtr> LoadMemDocument;
    public static delegate* unmanaged[Cdecl]<FileAccessInfo*, byte*, IntPtr> LoadCustomDocument;
    public static delegate* unmanaged[Cdecl]<uint> GetLastError;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> GetPageCount;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, SizeF*, int> GetPageSizeByIndex;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr> LoadPage;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> ClosePage;
    public static delegate* unmanaged[Cdecl]<int, int, int, void*, int, IntPtr> CreateBitmap;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int, int, int, uint, int> FillRect;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> DestroyBitmap;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, int, int, int, int, Pause*, int> RenderStart;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> RenderClose;
    public static delegate* unmanaged[Cdecl]<IntPtr, void*, IntPtr> InitForms;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> FormAfterLoadPage;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> FormBeforeClosePage;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int, int, int, int, int, int, void> DrawForms;

    // printing and the background helper (PdfHost.Print, PdfHost.Work)
    public static delegate* unmanaged[Cdecl]<IntPtr, void> CloseDocument;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> ExitForms;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, int, int, int, int, void> RenderPage;       // to a device context
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, int, int, int, int, void> RenderBitmap;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int> FlattenPage;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int, char*, int> TextGetText;

    public static void Load(string dll)
    {
        IntPtr lib = NativeLibrary.Load(dll);
        IntPtr F(string name) => NativeLibrary.GetExport(lib, name);
        InitLibrary = (delegate* unmanaged[Cdecl]<void>)F("FPDF_InitLibrary");
        LoadMemDocument = (delegate* unmanaged[Cdecl]<void*, int, byte*, IntPtr>)F("FPDF_LoadMemDocument");
        LoadCustomDocument = (delegate* unmanaged[Cdecl]<FileAccessInfo*, byte*, IntPtr>)F("FPDF_LoadCustomDocument");
        GetLastError = (delegate* unmanaged[Cdecl]<uint>)F("FPDF_GetLastError");
        GetPageCount = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("FPDF_GetPageCount");
        GetPageSizeByIndex = (delegate* unmanaged[Cdecl]<IntPtr, int, SizeF*, int>)F("FPDF_GetPageSizeByIndexF");
        LoadPage = (delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr>)F("FPDF_LoadPage");
        ClosePage = (delegate* unmanaged[Cdecl]<IntPtr, void>)F("FPDF_ClosePage");
        CreateBitmap = (delegate* unmanaged[Cdecl]<int, int, int, void*, int, IntPtr>)F("FPDFBitmap_CreateEx");
        FillRect = (delegate* unmanaged[Cdecl]<IntPtr, int, int, int, int, uint, int>)F("FPDFBitmap_FillRect");
        DestroyBitmap = (delegate* unmanaged[Cdecl]<IntPtr, void>)F("FPDFBitmap_Destroy");
        RenderStart = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, int, int, int, int, Pause*, int>)F("FPDF_RenderPageBitmap_Start");
        RenderClose = (delegate* unmanaged[Cdecl]<IntPtr, void>)F("FPDF_RenderPage_Close");
        InitForms = (delegate* unmanaged[Cdecl]<IntPtr, void*, IntPtr>)F("FPDFDOC_InitFormFillEnvironment");
        FormAfterLoadPage = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)F("FORM_OnAfterLoadPage");
        FormBeforeClosePage = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)F("FORM_OnBeforeClosePage");
        DrawForms = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int, int, int, int, int, int, void>)F("FPDF_FFLDraw");
        CloseDocument = (delegate* unmanaged[Cdecl]<IntPtr, void>)F("FPDF_CloseDocument");
        ExitForms = (delegate* unmanaged[Cdecl]<IntPtr, void>)F("FPDFDOC_ExitFormFillEnvironment");
        RenderPage = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, int, int, int, int, void>)F("FPDF_RenderPage");
        RenderBitmap = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, int, int, int, int, void>)F("FPDF_RenderPageBitmap");
        FlattenPage = (delegate* unmanaged[Cdecl]<IntPtr, int, int>)F("FPDFPage_Flatten");
        TextGetText = (delegate* unmanaged[Cdecl]<IntPtr, int, int, char*, int>)F("FPDFText_GetText");
        LoadText(lib);
        LoadForms(lib);
        LoadMarks(lib);
        LoadPages(lib);
        LoadClean(lib);
        InitLibrary();
    }
}
