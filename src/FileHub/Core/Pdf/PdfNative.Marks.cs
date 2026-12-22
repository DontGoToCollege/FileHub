using System.Runtime.InteropServices;

namespace FileHub.Core.Pdf;

/// <summary>PDFium's markup functions (annotations and the objects stamps are made of), for the helper process (see
/// <see cref="PdfNative"/>).</summary>
internal static unsafe partial class PdfNative
{
    /// <summary>FS_POINTF.</summary>
    [StructLayout(LayoutKind.Sequential)] public struct PointF { public float X, Y; }
    /// <summary>FS_QUADPOINTSF: top left, top right, bottom left, bottom right.</summary>
    [StructLayout(LayoutKind.Sequential)] public struct Quad { public float X1, Y1, X2, Y2, X3, Y3, X4, Y4; }

    public static delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr> CreateAnnot;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int> RemoveAnnot;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int> AnnotIndex;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, IntPtr> LinkedAnnot;
    public static delegate* unmanaged[Cdecl]<IntPtr, RectF*, int> SetAnnotRect;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, char*, int> SetAppearance;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, uint, uint, uint, uint, int> SetAnnotColor;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, uint*, uint*, uint*, uint*, int> GetAnnotColor;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int> SetAnnotFlags;
    public static delegate* unmanaged[Cdecl]<IntPtr, Quad*, int> AppendQuad;
    public static delegate* unmanaged[Cdecl]<IntPtr, nint> QuadCount;
    public static delegate* unmanaged[Cdecl]<IntPtr, nint, Quad*, int> GetQuad;
    public static delegate* unmanaged[Cdecl]<IntPtr, PointF*, nint, int> AddInkStroke;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> RemoveInkList;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint> InkCount;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint, PointF*, uint, uint> InkPath;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int> AppendObject;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int, int, int, int, int, int, double*, double*, int> DeviceToPage;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> NewImageObject;
    public static delegate* unmanaged[Cdecl]<IntPtr*, int, IntPtr, IntPtr, int> SetImageBitmap;
    public static delegate* unmanaged[Cdecl]<IntPtr*, int, IntPtr, FileAccessInfo*, int> LoadJpegInline;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, float, IntPtr> NewTextObject;
    public static delegate* unmanaged[Cdecl]<IntPtr, char*, int> SetObjectText;
    public static delegate* unmanaged[Cdecl]<IntPtr, double, double, double, double, double, double, void> TransformObject;
    public static delegate* unmanaged[Cdecl]<IntPtr, float*, float*, float*, float*, int> ObjectBounds;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint, uint, uint, uint, int> SetFillColor;

    private static void LoadMarks(IntPtr lib)
    {
        IntPtr F(string name) => NativeLibrary.GetExport(lib, name);
        CreateAnnot = (delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr>)F("FPDFPage_CreateAnnot");
        RemoveAnnot = (delegate* unmanaged[Cdecl]<IntPtr, int, int>)F("FPDFPage_RemoveAnnot");
        AnnotIndex = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int>)F("FPDFPage_GetAnnotIndex");
        LinkedAnnot = (delegate* unmanaged[Cdecl]<IntPtr, byte*, IntPtr>)F("FPDFAnnot_GetLinkedAnnot");
        SetAnnotRect = (delegate* unmanaged[Cdecl]<IntPtr, RectF*, int>)F("FPDFAnnot_SetRect");
        SetAppearance = (delegate* unmanaged[Cdecl]<IntPtr, int, char*, int>)F("FPDFAnnot_SetAP");
        SetAnnotColor = (delegate* unmanaged[Cdecl]<IntPtr, int, uint, uint, uint, uint, int>)F("FPDFAnnot_SetColor");
        GetAnnotColor = (delegate* unmanaged[Cdecl]<IntPtr, int, uint*, uint*, uint*, uint*, int>)F("FPDFAnnot_GetColor");
        SetAnnotFlags = (delegate* unmanaged[Cdecl]<IntPtr, int, int>)F("FPDFAnnot_SetFlags");
        AppendQuad = (delegate* unmanaged[Cdecl]<IntPtr, Quad*, int>)F("FPDFAnnot_AppendAttachmentPoints");
        QuadCount = (delegate* unmanaged[Cdecl]<IntPtr, nint>)F("FPDFAnnot_CountAttachmentPoints");
        GetQuad = (delegate* unmanaged[Cdecl]<IntPtr, nint, Quad*, int>)F("FPDFAnnot_GetAttachmentPoints");
        AddInkStroke = (delegate* unmanaged[Cdecl]<IntPtr, PointF*, nint, int>)F("FPDFAnnot_AddInkStroke");
        RemoveInkList = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("FPDFAnnot_RemoveInkList");
        InkCount = (delegate* unmanaged[Cdecl]<IntPtr, uint>)F("FPDFAnnot_GetInkListCount");
        InkPath = (delegate* unmanaged[Cdecl]<IntPtr, uint, PointF*, uint, uint>)F("FPDFAnnot_GetInkListPath");
        AppendObject = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int>)F("FPDFAnnot_AppendObject");
        DeviceToPage = (delegate* unmanaged[Cdecl]<IntPtr, int, int, int, int, int, int, int, double*, double*, int>)F("FPDF_DeviceToPage");
        NewImageObject = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)F("FPDFPageObj_NewImageObj");
        SetImageBitmap = (delegate* unmanaged[Cdecl]<IntPtr*, int, IntPtr, IntPtr, int>)F("FPDFImageObj_SetBitmap");
        LoadJpegInline = (delegate* unmanaged[Cdecl]<IntPtr*, int, IntPtr, FileAccessInfo*, int>)F("FPDFImageObj_LoadJpegFileInline");
        NewTextObject = (delegate* unmanaged[Cdecl]<IntPtr, byte*, float, IntPtr>)F("FPDFPageObj_NewTextObj");
        SetObjectText = (delegate* unmanaged[Cdecl]<IntPtr, char*, int>)F("FPDFText_SetText");
        TransformObject = (delegate* unmanaged[Cdecl]<IntPtr, double, double, double, double, double, double, void>)F("FPDFPageObj_Transform");
        ObjectBounds = (delegate* unmanaged[Cdecl]<IntPtr, float*, float*, float*, float*, int>)F("FPDFPageObj_GetBounds");
        SetFillColor = (delegate* unmanaged[Cdecl]<IntPtr, uint, uint, uint, uint, int>)F("FPDFPageObj_SetFillColor");
    }
}
