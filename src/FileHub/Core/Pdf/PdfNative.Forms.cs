using System.Runtime.InteropServices;

namespace FileHub.Core.Pdf;

/// <summary>PDFium's form-filling, annotation and saving functions, for the helper process (see <see cref="PdfNative"/>).</summary>
internal static unsafe partial class PdfNative
{
    public const int Widget = 20;                                                // FPDF_ANNOT_WIDGET
    public const int Incremental = 1, FullSave = 2;                              // FPDF_INCREMENTAL, FPDF_NO_INCREMENTAL

    /// <summary>FPDF_FILEWRITE.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct FileWrite
    {
        public int Version;
        public delegate* unmanaged[Cdecl]<FileWrite*, byte*, uint, int> WriteBlock;
    }

    public static delegate* unmanaged[Cdecl]<IntPtr, int> GetFormType;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> GetSignatureCount;
    public static delegate* unmanaged[Cdecl]<IntPtr, FileWrite*, uint, int> SaveAsCopy;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> AnnotCount;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr> GetAnnot;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> CloseAnnot;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> AnnotSubtype;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> AnnotFlags;
    public static delegate* unmanaged[Cdecl]<IntPtr, RectF*, int> AnnotRect;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int> FieldType;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int> FieldFlags;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int> SetFieldFlags;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, char*, uint, uint> FieldName;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, char*, uint, uint> FieldLabel;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, char*, uint, uint> FieldValue;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int> OptionCount;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, char*, uint, uint> OptionLabel;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int> OptionSelected;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int> IsChecked;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, char*, uint, uint> FieldScript;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, float*, int> AnnotNumber;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, char*, uint, uint> AnnotString;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, char*, int> SetAnnotString;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int> SetFocusedAnnot;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> KillFocus;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int> SelectAllText;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, char*, void> ReplaceSelection;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, int> FormChar;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, int> SetIndexSelected;

    private static void LoadForms(IntPtr lib)
    {
        IntPtr F(string name) => NativeLibrary.GetExport(lib, name);
        GetFormType = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("FPDF_GetFormType");
        GetSignatureCount = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("FPDF_GetSignatureCount");
        SaveAsCopy = (delegate* unmanaged[Cdecl]<IntPtr, FileWrite*, uint, int>)F("FPDF_SaveAsCopy");
        AnnotCount = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("FPDFPage_GetAnnotCount");
        GetAnnot = (delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr>)F("FPDFPage_GetAnnot");
        CloseAnnot = (delegate* unmanaged[Cdecl]<IntPtr, void>)F("FPDFPage_CloseAnnot");
        AnnotSubtype = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("FPDFAnnot_GetSubtype");
        AnnotFlags = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("FPDFAnnot_GetFlags");
        AnnotRect = (delegate* unmanaged[Cdecl]<IntPtr, RectF*, int>)F("FPDFAnnot_GetRect");
        FieldType = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int>)F("FPDFAnnot_GetFormFieldType");
        FieldFlags = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int>)F("FPDFAnnot_GetFormFieldFlags");
        SetFieldFlags = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int>)F("FPDFAnnot_SetFormFieldFlags");
        FieldName = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, char*, uint, uint>)F("FPDFAnnot_GetFormFieldName");
        FieldLabel = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, char*, uint, uint>)F("FPDFAnnot_GetFormFieldAlternateName");
        FieldValue = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, char*, uint, uint>)F("FPDFAnnot_GetFormFieldValue");
        OptionCount = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int>)F("FPDFAnnot_GetOptionCount");
        OptionLabel = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, char*, uint, uint>)F("FPDFAnnot_GetOptionLabel");
        OptionSelected = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int>)F("FPDFAnnot_IsOptionSelected");
        IsChecked = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int>)F("FPDFAnnot_IsChecked");
        FieldScript = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, char*, uint, uint>)F("FPDFAnnot_GetFormAdditionalActionJavaScript");
        AnnotNumber = (delegate* unmanaged[Cdecl]<IntPtr, byte*, float*, int>)F("FPDFAnnot_GetNumberValue");
        AnnotString = (delegate* unmanaged[Cdecl]<IntPtr, byte*, char*, uint, uint>)F("FPDFAnnot_GetStringValue");
        SetAnnotString = (delegate* unmanaged[Cdecl]<IntPtr, byte*, char*, int>)F("FPDFAnnot_SetStringValue");
        SetFocusedAnnot = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int>)F("FORM_SetFocusedAnnot");
        KillFocus = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("FORM_ForceToKillFocus");
        SelectAllText = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int>)F("FORM_SelectAllText");
        ReplaceSelection = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, char*, void>)F("FORM_ReplaceSelection");
        FormChar = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, int>)F("FORM_OnChar");
        SetIndexSelected = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, int>)F("FORM_SetIndexSelected");
    }
}
