using System.Runtime.InteropServices;

namespace FileHub.Core.Pdf;

/// <summary>PDFium's text, link, outline and document-detail functions, for the helper process (see
/// <see cref="PdfNative"/>). "unsigned long" is 32-bit on Windows.</summary>
internal static unsafe partial class PdfNative
{
    public const int ActionGoTo = 1, ActionUri = 3;   // PDFACTION_*: launching programs and opening files are ignored

    /// <summary>FS_RECTF.</summary>
    [StructLayout(LayoutKind.Sequential)] public struct RectF { public float Left, Top, Right, Bottom; }

    public static delegate* unmanaged[Cdecl]<IntPtr, int, int, int, int, int, double, double, int*, int*, int> PageToDevice;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> TextLoadPage;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> TextClosePage;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> TextCountChars;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, uint> TextGetUnicode;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, RectF*, int> TextGetLooseCharBox;
    public static delegate* unmanaged[Cdecl]<IntPtr, int*, IntPtr*, int> LinkEnumerate;
    public static delegate* unmanaged[Cdecl]<IntPtr, RectF*, int> LinkGetAnnotRect;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> LinkGetDest;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> LinkGetAction;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint> ActionGetType;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> ActionGetDest;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void*, uint, uint> ActionGetUri;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int> DestGetPageIndex;
    public static delegate* unmanaged[Cdecl]<IntPtr, int*, int*, int*, float*, float*, float*, int> DestGetLocation;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> WebLinksLoad;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> WebLinksClose;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> WebLinksCount;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, char*, int, int> WebLinksUrl;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int> WebLinksCountRects;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int, double*, double*, double*, double*, int> WebLinksRect;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> BookmarkFirstChild;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> BookmarkNextSibling;
    public static delegate* unmanaged[Cdecl]<IntPtr, void*, uint, uint> BookmarkTitle;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> BookmarkDest;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> BookmarkAction;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, void*, uint, uint> GetMetaText;
    public static delegate* unmanaged[Cdecl]<IntPtr, int*, int> GetFileVersion;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> GetSecurityRevision;

    private static void LoadText(IntPtr lib)
    {
        IntPtr F(string name) => NativeLibrary.GetExport(lib, name);
        PageToDevice = (delegate* unmanaged[Cdecl]<IntPtr, int, int, int, int, int, double, double, int*, int*, int>)F("FPDF_PageToDevice");
        TextLoadPage = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)F("FPDFText_LoadPage");
        TextClosePage = (delegate* unmanaged[Cdecl]<IntPtr, void>)F("FPDFText_ClosePage");
        TextCountChars = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("FPDFText_CountChars");
        TextGetUnicode = (delegate* unmanaged[Cdecl]<IntPtr, int, uint>)F("FPDFText_GetUnicode");
        TextGetLooseCharBox = (delegate* unmanaged[Cdecl]<IntPtr, int, RectF*, int>)F("FPDFText_GetLooseCharBox");
        LinkEnumerate = (delegate* unmanaged[Cdecl]<IntPtr, int*, IntPtr*, int>)F("FPDFLink_Enumerate");
        LinkGetAnnotRect = (delegate* unmanaged[Cdecl]<IntPtr, RectF*, int>)F("FPDFLink_GetAnnotRect");
        LinkGetDest = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr>)F("FPDFLink_GetDest");
        LinkGetAction = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)F("FPDFLink_GetAction");
        ActionGetType = (delegate* unmanaged[Cdecl]<IntPtr, uint>)F("FPDFAction_GetType");
        ActionGetDest = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr>)F("FPDFAction_GetDest");
        ActionGetUri = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void*, uint, uint>)F("FPDFAction_GetURIPath");
        DestGetPageIndex = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int>)F("FPDFDest_GetDestPageIndex");
        DestGetLocation = (delegate* unmanaged[Cdecl]<IntPtr, int*, int*, int*, float*, float*, float*, int>)F("FPDFDest_GetLocationInPage");
        WebLinksLoad = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)F("FPDFLink_LoadWebLinks");
        WebLinksClose = (delegate* unmanaged[Cdecl]<IntPtr, void>)F("FPDFLink_CloseWebLinks");
        WebLinksCount = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("FPDFLink_CountWebLinks");
        WebLinksUrl = (delegate* unmanaged[Cdecl]<IntPtr, int, char*, int, int>)F("FPDFLink_GetURL");
        WebLinksCountRects = (delegate* unmanaged[Cdecl]<IntPtr, int, int>)F("FPDFLink_CountRects");
        WebLinksRect = (delegate* unmanaged[Cdecl]<IntPtr, int, int, double*, double*, double*, double*, int>)F("FPDFLink_GetRect");
        BookmarkFirstChild = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr>)F("FPDFBookmark_GetFirstChild");
        BookmarkNextSibling = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr>)F("FPDFBookmark_GetNextSibling");
        BookmarkTitle = (delegate* unmanaged[Cdecl]<IntPtr, void*, uint, uint>)F("FPDFBookmark_GetTitle");
        BookmarkDest = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr>)F("FPDFBookmark_GetDest");
        BookmarkAction = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)F("FPDFBookmark_GetAction");
        GetMetaText = (delegate* unmanaged[Cdecl]<IntPtr, byte*, void*, uint, uint>)F("FPDF_GetMetaText");
        GetFileVersion = (delegate* unmanaged[Cdecl]<IntPtr, int*, int>)F("FPDF_GetFileVersion");
        GetSecurityRevision = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("FPDF_GetSecurityHandlerRevision");
    }
}
