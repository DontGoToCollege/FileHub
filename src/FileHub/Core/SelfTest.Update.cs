/// <summary>Self-checks for FileHub's updates: comparing versions, the note beside FileHub.exe, what a start does with the files it finds, and a download that stops coming.</summary>
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using FileHub.Core.Shell;
using FileHub.Core.Update;

namespace FileHub.Core;

public static partial class SelfTest
{
    private static void UpdateChecks()
    {
        static Version V(string t) => UpdatePlan.ToVersion(t)!;
        Eq("update versions", () => string.Join(",", new[] { "v0.3.250", "0.3.250.0", "0.3.250+abc", "0.4", "", null, "new", "0.3.x" }.Select(t => UpdatePlan.ToVersion(t)?.ToString() ?? "-")), "0.3.250,0.3.250,0.3.250,0.4.0,-,-,-,-");
        Eq("update compares numbers, not text", () => V("0.3.1000") > V("0.3.999") && V("0.10.0") > V("0.9.9") && !(V("v0.3.250") > V("0.3.250.0")), true);
        Eq("update note", () => string.Join("|", new[] { "trying 0.3.250 1", "bad 0.3.250 0 it stopped with code 3", "ready 0.3.250", "", "none 0.3.250 0", "bad x 0" }.Select(t => UpdateNote.Parse(t)?.ToString() ?? "-")),
            "trying 0.3.250 1|bad 0.3.250 0 it stopped with code 3|-|-|-|-");

        // the starting FileHub.exe is 2; 3 is the new one, 1 an old one
        string D(string note, string? fresh, bool previous, bool watched = false, bool moving = false) => UpdatePlan.Decide(V("0.0.2"), fresh == null ? null : V("0.0." + fresh), previous, UpdateNote.Parse(note), watched, moving).ToString();
        Eq("update nothing there", () => D("", null, false), "None");
        Eq("update ready", () => D("ready 0.0.3 0", "3", true), "Install");
        Eq("update ready, the copy is gone", () => D("ready 0.0.3 0", "3", false), "Install");
        Eq("update kept for the button", () => D("held 0.0.3 0", "3", true), "None");
        Eq("update cut off before the swap", () => D("trying 0.0.3 0", "3", true), "Install");
        Eq("update being tried", () => string.Join(",", Enumerable.Range(0, 4).Select(n => D($"trying 0.0.2 {n}", null, true))), "Trial,Trial,PutBack,PutBack");
        Eq("update without a copy has nothing to go back to", () => D("trying 0.0.2 9", null, false) + D("bad 0.0.2 0", null, false), "CleanUpNone");
        Eq("update cut off while putting back", () => D("bad 0.0.2 0", null, true), "PutBack");
        Eq("update put back", () => D("bad 0.0.3 0", null, true) + "," + D("bad 0.0.3 0", null, false), "CleanUp,None");
        Eq("update never downgrades", () => D("ready 0.0.1 0", "1", true) + "," + D("ready 0.0.2 0", "2", true) + "," + D("trying 0.0.1 0", "1", false), "CleanUp,CleanUp,CleanUp");
        Eq("update file that isn't the one in the note", () => D("ready 0.0.3 0", "4", true) + "," + D("", "3", false) + "," + D("bad 0.0.3 0", "3", true), "CleanUp,CleanUp,CleanUp");
        Eq("update a newer version put there by hand", () => D("trying 0.0.1 1", null, true) + "," + D("ready 0.0.1 0", null, true), "CleanUp,CleanUp");
        Eq("update starts while the first one is watched don't count", () => string.Join(",", Enumerable.Range(0, 4).Select(n => D($"trying 0.0.2 {n}", null, true, watched: true))) + "," + D("bad 0.0.2 0", null, true, watched: true), "Trial,None,None,None,PutBack");
        Eq("update waits for a move of the data folder", () => D("ready 0.0.3 0", "3", true, moving: true) + "," + D("trying 0.0.3 0", "3", true, moving: true) + "," + D("trying 0.0.2 2", null, true, moving: true), "None,None,PutBack");
        Eq("update closed on purpose doesn't count", () => string.Join(",", new[] { "trying 0.0.2 2", "trying 0.0.2 1", "trying 0.0.2 0" }.Select(t => UpdateNote.Parse(t)!.Closed())), "trying 0.0.2 1,trying 0.0.2 0,trying 0.0.2 0");
        Eq("update build folders", () => string.Join(",", new[] { @"C:\FileHub\", @"C:\FileHub\dist\", @"C:\x\Bin\Release\net10\", @"C:\x\obj\y\", @"C:\distant\" }.Where(UpdateFiles.IsBuildOutput)), @"C:\FileHub\dist\,C:\x\Bin\Release\net10\,C:\x\obj\y\");
        Eq("update settled: the copy watching can't judge any more", () =>
        {
            using var verdict = UpdateSwap.NewVerdict();
            bool before = UpdateSwap.Watched && verdict.WaitOne(0) && verdict.Set();
            return $"{before} {UpdateSwap.Settle()} {verdict.WaitOne(0)}";
        }, "True True False");
        Eq("download that stops coming", () =>
        {
            using var server = new TcpListener(IPAddress.Loopback, 0);
            server.Start();
            var usual = GitHubRelease.Stalled;
            string file = Path.Combine(Path.GetTempPath(), "FileHub-stall-" + Guid.NewGuid().ToString("N")[..8]);
            using var done = new ManualResetEventSlim();
            var answer = Task.Run(() =>
            {
                using var c = server.AcceptTcpClient();
                var s = c.GetStream();
                s.ReadAtLeast(new byte[4096], 1);
                s.Write("HTTP/1.1 200 OK\r\nContent-Length: 1000\r\n\r\nhalf of it"u8);
                done.Wait(Stuck);
            });
            try
            {
                GitHubRelease.Stalled = TimeSpan.FromSeconds(1);
                using var asset = JsonDocument.Parse($"{{\"name\":\"x\",\"digest\":\"sha256:0\",\"browser_download_url\":\"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/x\"}}");
                var get = Task.Run(() => GitHubRelease.DownloadAsync(asset.RootElement, file, _ => { }));
                return Task.WaitAny([get], Stuck) < 0 ? "still waiting" : get.Exception?.InnerException?.GetType().Name;
            }
            finally { GitHubRelease.Stalled = usual; done.Set(); answer.Wait(Stuck); File.Delete(file); }
        }, "TimeoutException");
    }
}
