using System.IO;
using System.Text;
using FileHub.Platform;

namespace FileHub;

/// <summary>Entry point: answers script queries before WPF loads (a query then takes a fraction of a second), else runs the app.</summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // --pdf-host <shared memory> <pdfium.dll>: the PDF viewer's helper process (PdfHost), started by FileHub only
        if (args is ["--pdf-host", var map, var pdfium]) return Core.Pdf.PdfHost.Run(map, pdfium);
        // --selftest [report]: checks on plain logic, no windows (publish.ps1 runs it). Exit code 0: every check passed.
        int test = Array.FindIndex(args, a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase));
        if (test >= 0)
            return Core.SelfTest.Run(test + 1 < args.Length ? args[test + 1] : Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? "", "selftest.txt"));
        // --pdf-check <file.pdf> <folder>: fills, saves and reads back a copy of a real form, headless (PdfSelfTest.Check)
        if (args is ["--pdf-check", var form, var into]) return Core.Pdf.PdfSelfTest.Check(form, into);
        // --selected [file]: for scripts (AutoHotkey). Prints the paths selected in the FileHub window in front (or the
        // last one used), one per line, as UTF-8, or writes them to the file (UTF-8 with BOM). Exit code 2: no window open.
        int sel = Array.FindIndex(args, a => a.Equals("--selected", StringComparison.OrdinalIgnoreCase));
        if (sel >= 0)
        {
            string? answer = SingleInstance.Query("selected");
            if (answer == null || answer.StartsWith('\0')) return 2;
            if (sel + 1 < args.Length) File.WriteAllText(args[sel + 1], answer, new UTF8Encoding(true));
            else { using var o = Console.OpenStandardOutput(); o.Write(Encoding.UTF8.GetBytes(answer)); }
            return 0;
        }
        StartupLog.Begin();
        var app = new App();
        app.InitializeComponent();
        StartupLog.Lap("app resources");
        return app.Run();
    }
}
