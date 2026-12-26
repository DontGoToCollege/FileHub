using System.IO;
using System.Text;
using FileHub.Platform;

namespace FileHub;

/// <summary>Entry point: answers script queries before WPF loads (a query then takes a fraction of a second), else runs the app.</summary>
public static class Program
{
    /// <summary>A copy running from a build folder or an agent's copy of the project: never the one the owner uses.</summary>
    internal static bool IsBuildCopy(string dir) =>
        dir.Contains(@"\.claude\worktrees\", StringComparison.OrdinalIgnoreCase) || dir.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase)
        || dir.Contains(@"\bin\Release\", StringComparison.OrdinalIgnoreCase);   // no Regex: loading it cost every start reads from a cold disk

    [STAThread]
    public static int Main(string[] args)
    {
        // a build copy gets a name of its own, which also means test mode: however it's started, it can't change the owner's
        // sign-in task, PATH or folder entry, and its launches never reach the owner's running FileHub (2026-12-22)
        string dir = AppContext.BaseDirectory;
        if (!IsBuildCopy(dir))
        {
            // started by a build copy: its name isn't ours
            if (Environment.GetEnvironmentVariable("FILEHUB_INSTANCE")?.StartsWith("build-") == true) Environment.SetEnvironmentVariable("FILEHUB_INSTANCE", null);
        }
        else if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FILEHUB_INSTANCE")))
            Environment.SetEnvironmentVariable("FILEHUB_INSTANCE", "build-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(dir.ToLowerInvariant())))[..8]);
        // --update-swap / --update-probe: a copy of FileHub installing an update, or a new one showing that it runs (Core\Update)
        if (Core.Update.UpdateSwap.TryRun(args) is { } updated) return updated;
        // --pdf-host <shared memory> <pdfium.dll>: the PDF viewer's helper process (PdfHost), started by FileHub only
        if (args is ["--pdf-host", var map, var pdfium]) return Core.Pdf.PdfHost.Run(map, pdfium);
        // --selftest [report]: checks on plain logic, no windows (publish.ps1 runs it). Exit code 0: every check passed.
        int test = Array.FindIndex(args, a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase));
        if (test >= 0)
            return Core.SelfTest.Run(test + 1 < args.Length ? args[test + 1] : Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? "", "selftest.txt"));
        // --test --filework ... / --filework-left: the copy and move engine without windows
        if (Core.Shell.FastCopyCommand.TryRun(args) is { } worked) return worked;
        // --test --zip ...: making and editing zips without windows
        if (Core.Shell.ZipCommand.TryRun(args) is { } zipped) return zipped;
        // --test --convert ...: converting files without windows
        if (Core.Shell.ConvertCommand.TryRun(args) is { } converted) return converted;
        // --pdf-check <file.pdf> <folder>: fills, saves and reads back a copy of a real form, headless (PdfSelfTest.Check)
        if (args is ["--pdf-check", var form, var into]) return Core.Pdf.PdfSelfTest.Check(form, into);
        // --test --filedelete <bin|permanent> <path>...: deletes without asking, in the temp folder only, and reports (testing by hand)
        // --test --filedelete purge <folder> [stop|cancel <stage>[:n]|ms:n]: empties a pretend bin folder in the temp folder
        if (args is ["--test", "--filedelete", var how, .. { Length: > 0 } victims]) return Core.Shell.FastDelete.Test(how, victims);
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
        // a copy is running: it gets the arguments before WPF loads here (a folder opened from another program waited 150 ms for that)
        if (!args.Contains("--restart", StringComparer.OrdinalIgnoreCase) && SingleInstance.IsRunning && SingleInstance.SendToRunningInstance(args)) return 0;
        if (Core.Update.UpdateSwap.AtStart(args)) return 0;   // a new version is installed first; it starts with the same arguments
        StartupLog.Begin();
        Core.Settings.SettingsStore.Warm();
        var app = new App();
        app.InitializeComponent();
        StartupLog.Lap("app resources");
        return app.Run();
    }
}
