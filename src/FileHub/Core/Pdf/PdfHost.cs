using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace FileHub.Core.Pdf;

/// <summary>
/// The PDF viewer's helper process (--pdf-host &lt;shared memory name&gt; &lt;pdfium.dll&gt;): holds one PDF and draws
/// its pages, so a damaged file that crashes PDFium only ends this process. Commands arrive on stdin and are answered on
/// stdout, one at a time; pixels go into the shared memory, whose first int is the request FileHub wants cancelled.
/// It ends when stdin closes (FileHub closed the file, or is gone) and is in FileHub's kill-on-close job besides.
/// </summary>
internal static unsafe partial class PdfHost
{
    public const int PixelsAt = 4096;          // the shared memory: a header page (the cancel slot), then BGRx pixels
    public const int MaxSide = 4096;           // the biggest bitmap one request may ask for
    public const long SharedBytes = PixelsAt + (long)MaxSide * MaxSide * 4;
    public const byte Ready = 0x52, OpenCommand = 1, RenderCommand = 2, TextCommand = 3, FindCommand = 4, OutlineCommand = 5, InfoCommand = 6;
    public const byte PrintCommand = 7, ThumbCommand = 8, DocumentTextCommand = 9, PrintProgress = 20;
    public const byte FieldsCommand = 10, EditCommand = 11, OriginalCommand = 12, ReloadCommand = 13, FlatCommand = 14, CheckCommand = 15;
    public const byte MarkCommand = 16, MarksCommand = 17, BuildCommand = 18;
    public const byte CleanCommand = 19, RunCommand = 21;
    public const int PrintRequest = 1;          // the cancel slot's value that stops a print
    public const byte Ok = 0, Cancelled = 1, Failed = 2, NeedsPassword = 3, Unreadable = 4;
    private const int PagesKept = 6;           // parsed pages kept open: tiles of one page don't reparse it
    private const long InMemoryMax = 512L << 20;

    private static IntPtr _doc, _form;
    private static void* _formInfo;
    private static byte[] _key = { 0 };        // the password, NUL-ended, for reloading (memory only, this process)
    private static int _formType, _signatures;
    private static byte* _data;                // the file, alive as long as the document
    private static FileStream? _file;          // only over InMemoryMax
    private static long _length;
    private static readonly List<(int index, IntPtr page)> Pages = new();

    public static int Run(string mapName, string pdfiumDll)
    {
        SetErrorMode(0x0001 /* FAILCRITICALERRORS */ | 0x0002 /* NOGPFAULTERRORBOX */);   // a crash here is FileHub's to report, not Windows'
        try
        {
            using var map = MemoryMappedFile.OpenExisting(mapName);
            using var view = map.CreateViewAccessor(0, SharedBytes);
            byte* shared = null;
            view.SafeMemoryMappedViewHandle.AcquirePointer(ref shared);
            PdfNative.Load(pdfiumDll);
            using var input = new BinaryReader(Console.OpenStandardInput(), Encoding.UTF8);
            using var output = new BinaryWriter(Console.OpenStandardOutput(), Encoding.UTF8);
            output.Write(Ready); output.Flush();
            while (true)
            {
                switch (input.ReadByte())
                {
                    case OpenCommand: Open(input.ReadString(), input.ReadString(), output); break;
                    case TextCommand: Text(input.ReadInt32(), input.ReadBoolean(), output); break;
                    case FindCommand: Find(input.ReadInt32(), input.ReadString(), output); break;
                    case OutlineCommand: Outline(output); break;
                    case InfoCommand: Info(output); break;
                    case PrintCommand: Print(input, output, shared); break;
                    case ThumbCommand: Thumb(shared, input.ReadString(), input.ReadInt32(), input.ReadInt32(), output); break;
                    case DocumentTextCommand: DocumentText(input.ReadString(), input.ReadInt64(), output); break;
                    case FieldsCommand: Fields(output); break;
                    case EditCommand: Edit(input, output, shared); break;
                    case OriginalCommand: Original(output); break;
                    case ReloadCommand: Reload(input, output); break;
                    case FlatCommand: Flat(output); break;
                    case CheckCommand: Check(input, output); break;
                    case MarkCommand: Mark(input, output); break;
                    case MarksCommand: MarkList(input.ReadInt32(), output); break;
                    case BuildCommand: Build(input, output); break;
                    case CleanCommand: Clean(input, output); break;
                    case RunCommand: RunAt(input, output); break;
                    case RenderCommand:
                        int id = input.ReadInt32(), page = input.ReadInt32(), fullW = input.ReadInt32(), fullH = input.ReadInt32(),
                            x = input.ReadInt32(), y = input.ReadInt32(), w = input.ReadInt32(), h = input.ReadInt32(), rotate = input.ReadInt32();
                        bool keep = input.ReadBoolean();
                        output.Write(Render(shared, id, page, fullW, fullH, x, y, w, h, rotate, keep));
                        break;
                    default: return 2;
                }
                output.Flush();
            }
        }
        catch (EndOfStreamException) { return 0; }   // FileHub closed the pipe: the file is closed
        catch (Exception) { return 1; }
    }

    private static void Open(string path, string password, BinaryWriter output)
    {
        if (_doc != IntPtr.Zero) throw new InvalidOperationException("one PDF per helper");
        byte[] key = _key = Encoding.UTF8.GetBytes(password + "\0");
        try
        {
            var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.SequentialScan);
            long length = _length = RandomAccess.GetLength(handle);
            if (length > InMemoryMax)
            {
                if (length > uint.MaxValue) throw new IOException("the file is over 4 GB");
                _file = new FileStream(handle, FileAccess.Read, 1 << 16);
                var access = (PdfNative.FileAccessInfo*)NativeMemory.Alloc((nuint)sizeof(PdfNative.FileAccessInfo));
                *access = new() { Length = (uint)length, GetBlock = &ReadBlock };
                fixed (byte* p = key) _doc = PdfNative.LoadCustomDocument(access, password.Length == 0 ? null : p);
            }
            else
            {
                using (handle)   // read whole and closed: FileHub never holds the file
                {
                    _data = (byte*)NativeMemory.Alloc((nuint)Math.Max(1, length));
                    for (long at = 0; at < length;)
                    {
                        int got = RandomAccess.Read(handle, new Span<byte>(_data + at, (int)Math.Min(length - at, 1 << 24)), at);
                        if (got <= 0) throw new IOException("the file changed while it was read");
                        at += got;
                    }
                }
                fixed (byte* p = key) _doc = PdfNative.LoadMemDocument(_data, (int)length, password.Length == 0 ? null : p);
            }
        }
        catch (Exception e) { output.Write(Unreadable); output.Write(e.Message); return; }
        if (_doc == IntPtr.Zero)
        {
            bool locked = PdfNative.GetLastError() == PdfNative.ErrorPassword;
            output.Write(locked ? NeedsPassword : Failed); output.Write(locked ? "password" : "damaged, or not a PDF");
            return;
        }
        InitForms();
        int count = PdfNative.GetPageCount(_doc);
        if (count <= 0) { output.Write(Failed); output.Write("it has no pages"); return; }
        output.Write(Ok);
        WriteSizes(output, count);
        // a form's file is fingerprinted, so a save can tell that someone else changed it since
        _formType = PdfNative.GetFormType(_doc);
        _signatures = Math.Max(0, PdfNative.GetSignatureCount(_doc));
        output.Write(_formType);
        output.Write(_signatures);
        output.Write(_data != null);   // held whole in memory: it can be changed
        bool hashed = _formType != 0 && _data != null;
        output.Write(hashed);
        if (hashed) output.Write(System.Security.Cryptography.SHA256.HashData(new ReadOnlySpan<byte>(_data, (int)_length)));
    }

    private static void WriteSizes(BinaryWriter output, int count)
    {
        output.Write(count);
        for (int i = 0; i < count; i++)
        {
            PdfNative.SizeF s;
            if (PdfNative.GetPageSizeByIndex(_doc, i, &s) == 0 || !(s.Width >= 1 && s.Height >= 1)) s = new() { Width = 612, Height = 792 };
            output.Write(Math.Min(s.Width, 14400)); output.Write(Math.Min(s.Height, 14400));   // PDF's own page limit
        }
    }

    // the form module draws form fields; FPDF_FORMFILLINFO is version 1 and every callback null (PDFium checks each)
    private static void InitForms()
    {
        if (_formInfo == null)
        {
            _formInfo = NativeMemory.AllocZeroed(1024);
            *(int*)_formInfo = 1;
        }
        _form = PdfNative.InitForms(_doc, _formInfo);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int ReadBlock(IntPtr param, uint position, byte* buffer, uint size)
    {
        try
        {
            _file!.Position = position;
            _file.ReadExactly(new Span<byte>(buffer, checked((int)size)));
            return 1;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int NeedToPause(PdfNative.Pause* p) => Volatile.Read(ref *p->Cancel) == p->Request ? 1 : 0;

    private static IntPtr PageAt(int index)
    {
        int at = Pages.FindIndex(p => p.index == index);
        if (at >= 0)
        {
            var hit = Pages[at];
            Pages.RemoveAt(at); Pages.Add(hit);
            return hit.page;
        }
        IntPtr page = PdfNative.LoadPage(_doc, index);
        if (page == IntPtr.Zero) return page;
        if (_form != IntPtr.Zero) PdfNative.FormAfterLoadPage(page, _form);
        Pages.Add((index, page));
        while (Pages.Count > PagesKept)
        {
            if (_form != IntPtr.Zero) PdfNative.FormBeforeClosePage(Pages[0].page, _form);
            PdfNative.ClosePage(Pages[0].page);
            Pages.RemoveAt(0);
        }
        return page;
    }

    /// <summary>Draws the tile (x, y, w, h) of page <paramref name="index"/> drawn fullW × fullH, into the shared pixels.</summary>
    private static byte Render(byte* shared, int id, int index, int fullW, int fullH, int x, int y, int w, int h, int rotate, bool keep)
    {
        if (_doc == IntPtr.Zero || w < 1 || h < 1 || w > MaxSide || h > MaxSide) return Failed;
        int* cancel = (int*)shared;
        if (Volatile.Read(ref *cancel) == id) return Cancelled;
        // a sidebar thumbnail isn't kept: it would push the pages in view out
        bool own = !keep && Pages.FindIndex(p => p.index == index) < 0;
        IntPtr page = own ? PdfNative.LoadPage(_doc, index) : PageAt(index);
        if (page == IntPtr.Zero) return Failed;
        if (own && _form != IntPtr.Zero) PdfNative.FormAfterLoadPage(page, _form);
        try { return Draw(shared, id, page, fullW, fullH, x, y, w, h, rotate, cancel); }
        finally
        {
            if (own)
            {
                if (_form != IntPtr.Zero) PdfNative.FormBeforeClosePage(page, _form);
                PdfNative.ClosePage(page);
            }
        }
    }

    private static byte Draw(byte* shared, int id, IntPtr page, int fullW, int fullH, int x, int y, int w, int h, int rotate, int* cancel)
    {
        IntPtr bitmap = PdfNative.CreateBitmap(w, h, PdfNative.Bgra, shared + PixelsAt, w * 4);
        if (bitmap == IntPtr.Zero) return Failed;
        try
        {
            PdfNative.FillRect(bitmap, 0, 0, w, h, 0xFFFFFFFF);
            var pause = new PdfNative.Pause { Version = 1, NeedToPauseNow = &NeedToPause, Cancel = cancel, Request = id };
            int status = PdfNative.RenderStart(bitmap, page, -x, -y, fullW, fullH, rotate, PdfNative.Annot, &pause);
            PdfNative.RenderClose(page);
            if (Volatile.Read(ref *cancel) == id) return Cancelled;
            if (status != 2 /* FPDF_RENDER_DONE */) return Failed;
            if (_form != IntPtr.Zero) PdfNative.DrawForms(_form, bitmap, page, -x, -y, fullW, fullH, rotate, PdfNative.Annot);
            return Ok;
        }
        finally { PdfNative.DestroyBitmap(bitmap); }
    }

    [DllImport("kernel32.dll")] private static extern uint SetErrorMode(uint mode);
}
