using System.Runtime.InteropServices;

namespace FileHub.Core.Pdf;

/// <summary>PDFium's functions for putting a file's pages together (inserting and drawing on new ones), for the helper
/// process (see <see cref="PdfNative"/>).</summary>
internal static unsafe partial class PdfNative
{
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int*, uint, int, int> ImportPages;   // FPDF_ImportPagesByIndex
    public static delegate* unmanaged[Cdecl]<IntPtr, int, double, double, IntPtr> NewPage;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> InsertObject;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> GenerateContent;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> CountObjects;

    private static void LoadPages(IntPtr lib)
    {
        IntPtr F(string name) => NativeLibrary.GetExport(lib, name);
        ImportPages = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int*, uint, int, int>)F("FPDF_ImportPagesByIndex");
        NewPage = (delegate* unmanaged[Cdecl]<IntPtr, int, double, double, IntPtr>)F("FPDFPage_New");
        InsertObject = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)F("FPDFPage_InsertObject");
        GenerateContent = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("FPDFPage_GenerateContent");
        CountObjects = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("FPDFPage_CountObjects");
    }
}
