/// <summary>Self-checks for FileHub's updates: comparing versions, the note beside FileHub.exe, and what a start does with the files it finds.</summary>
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
        string D(string note, string? fresh, bool previous) => UpdatePlan.Decide(V("0.0.2"), fresh == null ? null : V("0.0." + fresh), previous, UpdateNote.Parse(note)).ToString();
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
    }
}
