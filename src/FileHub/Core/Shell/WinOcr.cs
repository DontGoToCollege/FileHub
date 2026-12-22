using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FileHub.Core.Shell;

/// <summary>
/// Windows' own text recognition (Windows.Media.Ocr), called through its WinRT vtables: .NET has no built-in WinRT since
/// .NET 5, and the net10.0-windows10.0.x target would need a NuGet package and add to the exe. Works unpackaged.
/// Use from one thread at a time.
/// </summary>
internal sealed unsafe class WinOcr : IDisposable
{
    private readonly IntPtr _engine;

    private WinOcr(IntPtr engine, int maxDimension) { _engine = engine; MaxDimension = maxDimension; }

    /// <summary>The longest side Windows takes.</summary>
    public int MaxDimension { get; }

    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr className, in Guid iid, out IntPtr factory);
    [DllImport("combase.dll")] private static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string text, int length, out IntPtr hstring);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr hstring);
    [DllImport("combase.dll")] private static extern char* WindowsGetStringRawBuffer(IntPtr hstring, out uint length);

    private static IntPtr Factory(string name, string iid)
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString(name, name.Length, out var s));
        try { Marshal.ThrowExceptionForHR(RoGetActivationFactory(s, new Guid(iid), out var f)); return f; }
        finally { WindowsDeleteString(s); }
    }

    // vtable slot n of a COM object (0-2 IUnknown, 3-5 IInspectable, then the interface's own in order)
    private static void* Slot(IntPtr p, int n) => (*(void***)p)[n];
    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    /// <summary>An engine for the user's profile languages; null when Windows has no OCR language installed.</summary>
    public static WinOcr? Create()
    {
        IntPtr statics = Factory("Windows.Media.Ocr.OcrEngine", "5BFFA85A-3384-3540-9940-699120D428A8");
        try
        {
            uint max; IntPtr engine;
            Check(((delegate* unmanaged<IntPtr, uint*, int>)Slot(statics, 6))(statics, &max));
            Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)Slot(statics, 10))(statics, &engine));   // TryCreateFromUserProfileLanguages
            return engine == IntPtr.Zero ? null : new WinOcr(engine, (int)Math.Min(max, int.MaxValue));
        }
        finally { Marshal.Release(statics); }
    }

    /// <summary>The words in the picture, lines joined by spaces ("" for none). Waits on the calling thread.</summary>
    public string Read(BitmapSource picture)
    {
        if (picture.PixelWidth > MaxDimension || picture.PixelHeight > MaxDimension)
        {
            double k = (double)MaxDimension / Math.Max(picture.PixelWidth, picture.PixelHeight);
            picture = new TransformedBitmap(picture, new ScaleTransform(k, k));
        }
        if (picture.Format != PixelFormats.Bgra32) picture = new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0);
        int w = picture.PixelWidth, h = picture.PixelHeight;
        var pixels = new byte[checked(w * h * 4)];
        picture.CopyPixels(pixels, w * 4, 0);
        OntoWhite(pixels);

        IntPtr crypto = IntPtr.Zero, buffer = IntPtr.Zero, bitmaps = IntPtr.Zero, bitmap = IntPtr.Zero, op = IntPtr.Zero, info = IntPtr.Zero, result = IntPtr.Zero;
        try
        {
            crypto = Factory("Windows.Security.Cryptography.CryptographicBuffer", "320B7E22-3CB0-4CDF-8663-1D28910065EB");
            fixed (byte* p = pixels) Check(((delegate* unmanaged<IntPtr, uint, byte*, IntPtr*, int>)Slot(crypto, 9))(crypto, (uint)pixels.Length, p, &buffer));
            bitmaps = Factory("Windows.Graphics.Imaging.SoftwareBitmap", "DF0385DB-672F-4A9D-806E-C2442F343E86");
            Check(((delegate* unmanaged<IntPtr, IntPtr, int, int, int, IntPtr*, int>)Slot(bitmaps, 9))(bitmaps, buffer, 87 /* Bgra8 */, w, h, &bitmap));
            Check(((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, int>)Slot(_engine, 6))(_engine, bitmap, &op));
            Check(Marshal.QueryInterface(op, new Guid("00000036-0000-0000-C000-000000000046"), out info));   // IAsyncInfo
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                int status; Check(((delegate* unmanaged<IntPtr, int*, int>)Slot(info, 7))(info, &status));
                if (status == 1) break;
                if (status != 0) { int error; Check(((delegate* unmanaged<IntPtr, int*, int>)Slot(info, 8))(info, &error)); Check(error); throw new OperationCanceledException(); }
                if (waited.Elapsed.TotalSeconds > 60) throw new TimeoutException("Windows' text recognition didn't finish");
                Thread.Sleep(5);
            }
            Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)Slot(op, 8))(op, &result));
            IntPtr text; Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)Slot(result, 8))(result, &text));
            try { char* c = WindowsGetStringRawBuffer(text, out uint n); return new string(c, 0, (int)n); }
            finally { WindowsDeleteString(text); }
        }
        finally
        {
            foreach (var o in new[] { result, info, op, bitmap, bitmaps, buffer, crypto }) if (o != IntPtr.Zero) Marshal.Release(o);
        }
    }

    /// <summary>See-through pixels become white: black lettering on nothing would otherwise be black on black.</summary>
    private static void OntoWhite(byte[] bgra)
    {
        for (int i = 3; i < bgra.Length; i += 4)
        {
            int a = bgra[i];
            if (a == 255) continue;
            for (int c = 1; c <= 3; c++) bgra[i - c] = (byte)((bgra[i - c] * a + 255 * (255 - a)) / 255);
            bgra[i] = 255;
        }
    }

    public void Dispose() => Marshal.Release(_engine);
}
