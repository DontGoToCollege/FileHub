using System.IO;
using FileHub.Core.Shell;

namespace FileHub.Core;

/// <summary>Self-checks for what a line typed in the address bar means: places before programs, and where programs are looked for (made-up paths, no disk).</summary>
public static partial class SelfTest
{
    private static void AddressChecks()
    {
        // Q:\open holds a folder "tools", "cmd.exe" (planted), "code.cmd", "notes.txt" and a folder "code"
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Q:", @"Q:\", @"Q:\open", @"Q:\open\tools", @"Q:\open\code", @"Q:\open\my notes" };
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"Q:\open\cmd.exe", @"Q:\open\code.cmd", @"Q:\open\notes.txt", "cmd.exe", "wt.exe", @".\cmd.exe",   // the last three: FileHub's working folder
            @"Q:\sys\cmd.exe", @"Q:\sys\cmd.com.txt", @"Q:\vs\code.cmd", @"Q:\vs\code", @"Q:\sys\services.msc", @"Q:\apps\word.exe", @"Q:\sys\word.exe",
        };
        string Read(string typed, string? open = @"Q:\open")
        {
            var (kind, target, args) = AddressBar.Read(typed, open, folders.Contains, (p, _) => files.Contains(p));
            return $"{kind} {target}{(args.Length > 0 ? " | " + args : "")}";
        }
        Eq("address: a drive and a full path", () => Read("Q:") + ", " + Read(@"""Q:\open\my notes""") + ", " + Read(@"Q:\open\cmd.exe"), @"Folder Q:, Folder Q:\open\my notes, File Q:\open\cmd.exe");
        Eq("address: a folder here before a program", () => Read("tools") + ", " + Read("code") + ", " + Read(@"tools\..\Code"), @"Folder Q:\open\tools, Folder Q:\open\code, Folder Q:\open\Code");
        Eq("address: a file here", () => Read("notes.txt"), @"File Q:\open\notes.txt");
        Eq("address: a program planted here isn't run", () => Read("cmd.exe") + ", " + Read("cmd"), @"ProgramHere Q:\open\cmd.exe, Command cmd");
        Eq("address: 'code .' isn't the folder code", () => Read("code .") + ", " + Read("code . -n"), "Command code | ., Command code | . -n");
        Eq("address: nothing is here in a virtual folder", () => Read("tools", null) + ", " + Read("cmd.exe /k dir", null), "Command tools, Command cmd.exe | /k dir");
        Eq("address: web and Windows names", () => Read("https://a.b/c d") + ", " + Read("shell:Downloads") + ", " + Read("www.a.com") + ", " + Read("::{20D0}"), "Address https://a.b/c d, Address shell:Downloads, Address http://www.a.com, Address ::{20D0}");
        Eq("address: a path that isn't there", () => Read(@"Q:\none") + ", " + Read("Q:cmd.exe"), @"Command Q:\none, Command Q:cmd.exe");

        string Find(string word) => AddressBar.FindProgram(word, n => n.ToLowerInvariant() switch { "word.exe" => "\"Q:\\apps\\word.exe\"", "wt.exe" => "wt.exe", "gone.exe" => @"Q:\gone.exe", _ => null },
            ["", ".", @"..\open", @" ""Q:\sys\"" ", @"Q:\vs"], files.Contains) ?? "-";
        Eq("program: PATH only, not here or the working folder", () => Find("cmd") + ", " + Find("CMD.EXE") + ", " + Find("wt"), @"Q:\sys\cmd.exe, Q:\sys\CMD.EXE, -");
        Eq("program: App Paths first, a stale entry skipped", () => Find("word") + ", " + Find("gone"), @"Q:\apps\word.exe, -");
        Eq("program: a script, a console, not a plain file", () => Find("code") + ", " + Find("services.msc") + ", " + Find("cmd.com.txt"), @"Q:\vs\code.cmd, Q:\sys\services.msc, -");
        Eq("program: never a path", () => Find(@"Q:\sys\cmd") + ", " + Find(@".\cmd") + ", " + Find("Q:cmd") + ", " + Find(""), "-, -, -, -");
        Eq("program: the real cmd", () => AddressBar.FindProgram("cmd")?.ToLowerInvariant(), Path.Combine(Environment.SystemDirectory, "cmd.exe").ToLowerInvariant());

        // a program starts in its own folder (OBS pinned as a bare .exe got FileHub's and couldn't load its language files)
        string sys = Environment.SystemDirectory, lnk = Path.Combine(Path.GetTempPath(), "FileHub-selftest-" + Environment.ProcessId + ".lnk");
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            var link = shell.CreateShortcut(lnk); link.TargetPath = Path.Combine(sys, "cmd.exe"); link.Save();   // no "Start in"
            Eq("start folder: a program, a shortcut to it", () => (ShellUtil.StartFolder(Path.Combine(sys, "cmd.exe")) + "|" + ShellUtil.StartFolder(lnk)).ToLowerInvariant(), (sys + "|" + sys).ToLowerInvariant());
            Eq("start folder: a bare name or an address", () => ShellUtil.StartFolder("cmd.exe") + "|" + ShellUtil.StartFolder("https://a.b/c"), KnownFolders.Profile + "|" + KnownFolders.Profile);
        }
        finally { File.Delete(lnk); }
    }
}
