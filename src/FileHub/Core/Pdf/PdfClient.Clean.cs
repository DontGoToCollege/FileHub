using System.IO;
using System.Windows;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.Core.Pdf;

/// <summary>The client's side of a redacted or smaller copy (made in a helper of its own) and of looking up the run of
/// text a typo is in.</summary>
public sealed partial class PdfClient
{
    /// <summary>Blocks: call it off the UI thread. A file that takes a password to open is refused: the copy would
    /// come out without one.</summary>
    public static PdfCleanResult Clean(byte[] pdf, string password, PdfCleanRequest request)
    {
        static PdfCleanResult Not(string why) => new(null, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), why);
        if (password.Length > 0) return Not("This file needs a password to open, and a copy would come out without it: FileHub doesn't make one");
        return CleanUnchecked(pdf, password, request, Not);
    }

    internal static PdfCleanResult CleanUnchecked(byte[] pdf, string password, PdfCleanRequest request, Func<string, PdfCleanResult> not)
    {
        try
        {
            using var h = PdfHelper.Start(Library.Pdfium.MainPath ?? throw new InvalidOperationException("PDFium isn't installed"));
            using (h.Deadline(600_000))
            {
                if (h.In.ReadByte() != PdfHost.Ready) throw new InvalidDataException("the helper didn't start");
                var o = h.Out;
                o.Write(PdfHost.CleanCommand);
                o.Write(password);
                o.Write(pdf.Length);
                o.Write(pdf);
                o.Write(request.RemoveComments); o.Write(request.RemoveAttachments); o.Write(request.RemoveDetails); o.Write(request.ShrinkPictures);
                o.Write(request.Areas.Count);
                foreach (var a in request.Areas) { o.Write(a.Page); o.Write(a.Area.X); o.Write(a.Area.Y); o.Write(a.Area.Width); o.Write(a.Area.Height); }
                o.Flush();
                if (h.In.ReadByte() != PdfHost.Ok) return not(h.In.ReadString());
                int length = h.In.ReadInt32();
                var bytes = length > 0 ? h.In.ReadBytes(length) : null;
                string[] List() => Enumerable.Range(0, h.In.ReadInt32()).Select(_ => h.In.ReadString()).ToArray();
                return new(bytes, List(), List(), List(), "");
            }
        }
        catch (Exception e)
        {
            Log.Warn("PDF copy: " + e.Message);
            return not("The copy couldn't be made (" + e.Message + ")");
        }
    }

    /// <summary>The run of text at a point of a page: its words and where it is, or why there's none to change.</summary>
    public void RunAt(int page, Point at, Action<string?, Rect, string> done) => Do(h =>
    {
        h.Out.Write(PdfHost.RunCommand); h.Out.Write(page); h.Out.Write(at.X); h.Out.Write(at.Y); h.Out.Flush();
        if (h.In.ReadByte() != PdfHost.Ok) { done(null, default, h.In.ReadString()); return; }
        string text = h.In.ReadString();
        done(text, PdfText.ReadRect(h.In), "");
    });
}
