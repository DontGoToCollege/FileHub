using System.IO;
using System.Security.Cryptography;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.Core.Pdf;

/// <summary>Changed pages, the client's side: the new file is made in a helper of its own (<see cref="Build"/>) and put into
/// the open file as one change, with the same history, draft and safe save as any other.</summary>
public sealed partial class PdfClient
{
    /// <summary>The pages were put in another order (or an undo of that): the sizes now. Everything read by page is stale.</summary>
    public Action<(float, float)[]>? Paged;

    private (float, float)[] _loadedSizes = Array.Empty<(float, float)>();

    public bool Editable => _editable;

    /// <summary>The new file for these pages (<paramref name="sources"/>[0] is the file they're from, by its own numbers) and
    /// what reading it back must give. Error is "" when it worked. Blocks: call it off the UI thread.</summary>
    public static (byte[]? Bytes, string Expected, string Error) Build(IReadOnlyList<string> sources, IReadOnlyList<PdfPageItem> pages, string password)
    {
        try
        {
            using var h = PdfHelper.Start(Library.Pdfium.MainPath ?? throw new InvalidOperationException("PDFium isn't installed"));
            using (h.Deadline(300_000))
            {
                if (h.In.ReadByte() != PdfHost.Ready) throw new InvalidDataException("the helper didn't start");
                var o = h.Out;
                o.Write(PdfHost.BuildCommand);
                o.Write(password);
                o.Write(sources.Count);
                foreach (var s in sources) o.Write(s);
                o.Write(pages.Count);
                foreach (var p in pages)
                {
                    o.Write(p.Source); o.Write(p.Page); o.Write(p.Turn); o.Write(p.W); o.Write(p.H);
                    o.Write(p.Picture != null);
                    if (p.Picture is not { } picture) continue;
                    o.Write(picture.Data.Length); o.Write(picture.Data); o.Write(picture.RawWidth); o.Write(picture.RawHeight);
                    o.Write(picture.Width); o.Write(picture.Height);
                }
                o.Flush();
                if (h.In.ReadByte() != PdfHost.Ok) return (null, "", h.In.ReadString());
                var bytes = h.In.ReadBytes(h.In.ReadInt32());
                return (bytes, h.In.ReadString(), "");
            }
        }
        catch (Exception e)
        {
            Log.Warn("PDF pages: " + e.Message);
            return (null, "", "The pages couldn't be put together (" + e.Message + ")");
        }
    }

    private byte[] NowBytes(PdfHelper h)
    {
        if (_doc != null && !_conflict) lock (_doc) return _doc.Bytes();
        return OriginalBytes(h);
    }

    /// <summary>The version on screen, whole, and the password it takes.</summary>
    public void Snapshot(Action<byte[]?, string> done) => Do(h =>
    {
        byte[]? bytes = null;
        if (_editable && !_conflict) bytes = NowBytes(h);
        done(bytes, _keep);
    });

    /// <summary>The changed pages become the open file's next version; <paramref name="done"/> gets "" or why not.
    /// <paramref name="basedOn"/>: SHA-256 of the version they were made from, which must still be the one shown.</summary>
    public void Replace(byte[] basedOn, byte[] bytes, string expected, Action<string> done) => Do(h =>
    {
        if (!_editable) { done("This file is too big to change"); return; }
        if (_conflict) { done("This file changed on disk: save or discard your earlier version first"); return; }
        if (!SHA256.HashData(NowBytes(h)).AsSpan().SequenceEqual(basedOn)) { done("The file changed since this window was opened: close it and open it again"); return; }
        if (!History(h)) { done("This file is being changed somewhere else"); return; }
        var doc = _doc!;
        if (!SHA256.HashData(doc.Bytes()).AsSpan().SequenceEqual(basedOn)) { done("The file changed since this window was opened: close it and open it again"); return; }
        if (!Load(h, bytes)) { done("The new pages couldn't be loaded"); return; }
        string note = "";
        lock (doc)
        {
            doc.Push(new PdfState(bytes, true, expected));
            try { PdfDrafts.Save(doc); }
            catch (Exception e) { Log.Warn("PDF draft: " + e.Message); note = "Couldn't write the safety copy of your changes: save now. " + e.Message; }
        }
        ReadFields(h);
        Paged?.Invoke(_loadedSizes);
        Tell(note, redraw: true);
        PdfDocs.NotifyChanged();
        done("");
    });
}
