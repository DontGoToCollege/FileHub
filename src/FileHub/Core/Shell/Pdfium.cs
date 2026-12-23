using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileHub.Core.Pdf;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>A PDF's first page drawn, or its text read, by PDFium from FileHub's library (<see cref="Library.Pdfium"/>) in
/// background helper processes (<see cref="PdfHost"/>): a file that crashes or hangs PDFium costs that one file, not
/// FileHub. Thumbnails and text have a helper each, so neither waits behind the other.</summary>
public static class Pdfium
{
    /// <summary>Biggest PDF read whole into memory (thumbnail or text).</summary>
    public const long MaxFile = 256L << 20;

    /// <summary>A helper still busy after this is ended. Thumbnails: under the thumbnail pass's own 15 s. The self-test shortens them.</summary>
    internal static int ThumbDeadline = 10_000, TextDeadline = 120_000;

    private static readonly Worker Thumbs = new(), Texts = new(), Scans = new();

    /// <summary>For the self-test: the helpers' process ids (0: none running).</summary>
    internal static (int Thumbs, int Texts) HelperIds => (Thumbs.Id, Texts.Id);

    /// <summary>Null without PDFium, or for a file it can't draw.</summary>
    public static BitmapSource? FirstPage(string path, int size) => Draw(Thumbs, ThumbDeadline, path, 0, size);

    /// <summary>False once the text-recognition helper has died or been ended for hanging.</summary>
    internal static bool ScanHelperRuns => Scans.Id != 0;

    /// <summary>A page drawn for text recognition, on a helper of its own; null past the last page or when it can't be drawn.</summary>
    public static BitmapSource? Page(string path, int page, int size) => Draw(Scans, 30_000, path, page, size);

    private static BitmapSource? Draw(Worker worker, int deadline, string path, int page, int size) => worker.Ask(path, deadline, helper =>
    {
        helper.Out.Write(PdfHost.ThumbCommand); helper.Out.Write(path); helper.Out.Write(size); helper.Out.Write(page); helper.Out.Flush();
        if (helper.In.ReadByte() != PdfHost.Ok) return null;
        int w = helper.In.ReadInt32(), h = helper.In.ReadInt32();
        unsafe
        {
            var b = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, (IntPtr)(helper.Shared + PdfHost.PixelsAt), w * 4 * h, w * 4);
            b.Freeze();
            return b;
        }
    }, failed: (BitmapSource?)null);

    /// <summary>The text of a PDF's pages, up to <paramref name="maxChars"/>; "" for a scanned (picture-only), damaged or
    /// password-protected one, or one that stopped the helper; null when PDFium isn't there or won't start (so the file is
    /// read again later).</summary>
    public static string? Text(string path, long maxChars)
    {
        if (!Library.Pdfium.Installed) return null;
        return Texts.Ask<string?>(path, TextDeadline, helper =>
        {
            helper.Out.Write(PdfHost.DocumentTextCommand); helper.Out.Write(path); helper.Out.Write(maxChars); helper.Out.Flush();
            return helper.In.ReadString();
        }, failed: "");
    }

    /// <summary>One helper process, one request at a time; ended after a minute without any.</summary>
    private sealed class Worker
    {
        private readonly object _lock = new();
        private PdfHelper? _helper;
        private Timer? _idle;
        private long _used;

        public int Id { get { lock (_lock) return _helper?.Process.Id ?? 0; } }

        /// <summary><paramref name="failed"/> when the helper dies or hangs on this file; default when there's no helper to ask.</summary>
        public T? Ask<T>(string path, int deadline, Func<PdfHelper, T?> ask, T? failed)
        {
            if (Library.Pdfium.MainPath is not { } dll) return default;
            lock (_lock)
            {
                if (_helper != null && _helper.Process.HasExited) End();   // died while idle: not this file's doing
                if (_helper == null)
                {
                    try
                    {
                        _helper = PdfHelper.Start(dll);
                        using (_helper.Deadline(30_000))
                            if (_helper.In.ReadByte() != PdfHost.Ready) throw new InvalidDataException("no answer");
                        try { _helper.Process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                        _idle ??= new Timer(_ => EndIfIdle(), null, 30_000, 30_000);
                    }
                    catch (Exception e) { Log.Warn("The PDF helper didn't start: " + e.Message); End(); return default; }
                }
                try
                {
                    using (_helper.Deadline(deadline)) return ask(_helper);
                }
                catch (Exception e)
                {
                    Log.Warn($"PDF helper stopped on {path}: {e.Message}");
                    End();
                    return failed;
                }
                finally { _used = Environment.TickCount64; }
            }
        }

        private void EndIfIdle()
        {
            if (!Monitor.TryEnter(_lock)) return;
            try { if (_helper != null && Environment.TickCount64 - _used > 60_000) End(); }
            finally { Monitor.Exit(_lock); }
        }

        private void End() { _helper?.Dispose(); _helper = null; }
    }
}
