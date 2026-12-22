using System.Text.RegularExpressions;
using FileHub.Core.Shell;

namespace FileHub.Core.Search;

/// <summary>
/// Every sort the Explorer can offer: the file-system basics plus file details the metadata indexer stores
/// (key "prop:&lt;name&gt;"), with their default Sort by list and hotkeys.
/// </summary>
public static class SortFields
{
    public static readonly (string Key, string Label)[] Basics =
    {
        ("Name", "Name"), ("Date", "Date"), ("Modified", "Date modified"), ("Created", "Date created"),
        ("Type", "Type"), ("Size", "Size"), ("Extension", "Extension"), ("Location", "Location"),
    };

    /// <summary>Basics first, then file details (pixel sizes are left out: Dimensions covers them).</summary>
    public static readonly (string Key, string Label)[] All = Basics.Concat(
        PropertyReader.Keys.Select(k => k.Name).Where(n => n is not ("Width" or "Height" or "FrameWidth" or "FrameHeight"))
            .Select(n => ("prop:" + n, Friendly(n)))).ToArray();

    /// <summary>This PC's own sorts, offered nowhere else.</summary>
    public static bool IsThisPcKey(string key) => key is "Drive" or "Space";

    public static string Label(string key) => key == "Drive" ? "Drive letter" : key == "Space" ? "Free space" : All.FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.OrdinalIgnoreCase)).Label ?? key;
    /// <summary>Date, Date modified, Date created and date details such as Date taken.</summary>
    public static bool IsDate(string key) => key is "Date" or "Modified" or "Created" || (key.StartsWith("prop:") && key.Contains("Date", StringComparison.OrdinalIgnoreCase));

    /// <summary>The one rule for the order a newly picked sort starts in, everywhere (menus, hotkeys, column headers, the Hub,
    /// "Set sort for this folder and subfolders"): dates newest first, everything else A→Z / smallest first.</summary>
    public static bool StartDescending(string key) => IsDate(key);

    public static bool IsKnown(string key) => IsThisPcKey(key) || All.Any(f => string.Equals(f.Key, key, StringComparison.OrdinalIgnoreCase));

    public static List<string> DefaultChoices() => new() { "Name", "Date", "Modified", "Type", "Size", "Created" };

    /// <summary>Sort hotkeys; "Ascending"/"Descending" set the order. Picking the current sort again flips it.</summary>
    public static Dictionary<string, string> DefaultHotkeys() => new()
    {
        ["Name"] = "Ctrl+Alt+1", ["Date"] = "Ctrl+Alt+2", ["Modified"] = "Ctrl+Alt+3", ["Type"] = "Ctrl+Alt+4",
        ["Size"] = "Ctrl+Alt+5", ["Created"] = "Ctrl+Alt+6", ["Ascending"] = "Ctrl+Alt+PageUp", ["Descending"] = "Ctrl+Alt+PageDown",
    };

    // "DateTaken" -> "Date taken"
    private static string Friendly(string name) => Regex.Replace(name, "(?<=[a-z])([A-Z])", m => " " + m.Value.ToLowerInvariant());
}
