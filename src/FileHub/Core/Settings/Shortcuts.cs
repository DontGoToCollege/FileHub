namespace FileHub.Core.Settings;

/// <summary>
/// Every keyboard shortcut the owner can rebind (Hub → Shortcuts). A binding is a gesture in
/// ListEditorWindow.FormatGesture's form ("Ctrl+Shift+T", "Alt+Left", "Backspace"); "Win" alone is a tap of the Win key.
/// Only changed bindings are saved (General.Shortcuts); the Hub's is General.HubHotkey, as before.
/// </summary>
public static class Shortcuts
{
    public sealed record Def(string Id, string Group, string Label, string Default);

    public const string Global = "Anywhere in Windows", Window = "Explorer window", List = "File list (Explorer and Hub results)", Hub = "File Hub";

    public static readonly Def[] All =
    {
        new("start", Global, "FileHub Start menu (when it replaces the Win key)", "Win"),
        new("explorer", Global, "FileHub Explorer (when it replaces Win+E)", "Win+E"),
        new("hub", Global, "File Hub", "Ctrl+Alt+Space"),
        new("newtab", Window, "New tab", "Ctrl+T"),
        new("closetab", Window, "Close tab", "Ctrl+W"),
        new("reopentab", Window, "Reopen closed tab", "Ctrl+Shift+T"),
        new("nexttab", Window, "Next tab", "Ctrl+Tab"),
        new("prevtab", Window, "Previous tab", "Ctrl+Shift+Tab"),
        new("newwindow", Window, "New window", "Ctrl+N"),
        new("address", Window, "Address bar", "Ctrl+L"),
        new("search", Window, "Search box", "Ctrl+F"),
        new("back", Window, "Back", "Alt+Left"),
        new("forward", Window, "Forward", "Alt+Right"),
        new("up", Window, "Up one folder", "Alt+Up"),
        new("refresh", Window, "Refresh", "F5"),
        new("preview", Window, "Preview pane", "Alt+P"),
        new("dual", Window, "Dual pane", "Ctrl+Shift+D"),
        new("copypath", Window, "Copy path", "Ctrl+Shift+C"),
        new("newfolder", Window, "New folder", "Ctrl+Shift+N"),
        new("undo", Window, "Undo the last file action", "Ctrl+Z"),
        new("open", List, "Open", "Enter"),
        new("properties", List, "Properties", "Alt+Enter"),
        new("uplist", List, "Up one folder (in the list)", "Backspace"),
        new("rename", List, "Rename", "F2"),
        new("copy", List, "Copy", "Ctrl+C"),
        new("cut", List, "Cut", "Ctrl+X"),
        new("paste", List, "Paste", "Ctrl+V"),
        new("selectall", List, "Select all", "Ctrl+A"),
        new("delete", List, "Recycle", "Delete"),
        new("permanentdelete", List, "Delete permanently", "Shift+Delete"),
        new("openfolder", Hub, "Open the result's folder", "Ctrl+Enter"),
    };

    public static Def Find(string id) => All.First(d => d.Id == id);

    public static string Get(string id)
    {
        var g = AppSettings.Current.General;
        if (id == "hub") return g.HubHotkey;
        return g.Shortcuts.TryGetValue(id, out var v) ? v : Find(id).Default;
    }

    public static void Set(string id, string gesture)
    {
        var g = AppSettings.Current.General;
        if (id == "hub") g.HubHotkey = gesture;
        else if (gesture == Find(id).Default) g.Shortcuts.Remove(id);
        else g.Shortcuts[id] = gesture;
    }

    /// <summary>True when the pressed gesture is the one bound to id.</summary>
    public static bool Is(string id, string gesture) => string.Equals(Get(id), gesture, StringComparison.OrdinalIgnoreCase);

    /// <summary>The first of ids bound to the gesture, or null.</summary>
    public static string? Match(string gesture, params string[] ids)
    {
        foreach (var id in ids) if (Is(id, gesture)) return id;
        return null;
    }
}
