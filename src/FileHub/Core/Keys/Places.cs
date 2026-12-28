namespace FileHub.Core.Keys;

/// <summary>
/// Somewhere keys can belong to: a surface or a state of one, in a tree. A wall lets nothing outside it run; in a typing
/// place bare, Shift and AltGr keys are text; a box is a real text box, which also keeps Ctrl+C/X/V/A/Z/Y and undo.
/// </summary>
public sealed record Place(string Id, string? Parent, bool Wall = false, bool Typing = false, bool Box = false);

/// <summary>Every place. A surface's stack (innermost first) is what <see cref="Resolver"/> walks.</summary>
public static class Places
{
    public static readonly Place[] All =
    {
        new("app", null),
        new("explorer", "app"), new("list", "explorer"), new("tree", "explorer"),
        new("viewer", "explorer"), new("picture", "viewer"), new("video", "viewer"), new("audio", "video"), new("pdf", "viewer"), new("markup", "pdf"),
        new("hub", "app"), new("pdfpages", "app"), new("start", "app"),
        new("searchpage", "hub"), new("settingsresults", "hub"), new("startlist", "start"), new("flyout", "app"), new("strip", "app"),
        new("taskbar", "app"), new("spacemap", "app"),
        // states a surface adds itself, with or without the keyboard
        new("text", "explorer", Typing: true, Box: true), new("subtitles", "video", Typing: true), new("crop", "viewer"), new("slideshow", "viewer"),
        new("preview", "list"), new("tile", "explorer"),
        new("menu", "app", Wall: true), new("dialog", "app", Wall: true), new("keytips", "app", Wall: true),
        // apart from the tree: these work anywhere in Windows, through the keyboard hook
        new("global", null),
    };

    public static Place Find(string id) => All.First(p => p.Id == id);

    /// <summary>One place is inside the other (the inner one wins there, which isn't a clash).</summary>
    public static bool Nested(string a, string b) => Within(a, b) || Within(b, a);
    private static bool Within(string inner, string outer)
    {
        for (var p = Find(inner).Parent; p != null; p = Find(p).Parent) if (p == outer) return true;
        return false;
    }
}
