using System.Runtime.InteropServices;

namespace FileHub.Core.Pdf;

/// <summary>PDFium's functions for a page's own objects (fixing a typo in one), for the helper process (see
/// <see cref="PdfNative"/>).</summary>
internal static unsafe partial class PdfNative
{
    public static delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr> GetObject;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> ObjectType;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, char*, uint, uint> ObjectGetText;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> ObjectFont;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> TextRenderMode;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr> CharObject;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int> IsGenerated;

    private static void LoadClean(IntPtr lib)
    {
        IntPtr F(string name) => NativeLibrary.GetExport(lib, name);
        GetObject = (delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr>)F("FPDFPage_GetObject");
        ObjectType = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("FPDFPageObj_GetType");
        ObjectGetText = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, char*, uint, uint>)F("FPDFTextObj_GetText");
        ObjectFont = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)F("FPDFTextObj_GetFont");
        TextRenderMode = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("FPDFTextObj_GetTextRenderMode");
        CharObject = (delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr>)F("FPDFText_GetTextObject");
        IsGenerated = (delegate* unmanaged[Cdecl]<IntPtr, int, int>)F("FPDFText_IsGenerated");
    }
}
