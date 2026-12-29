using System.IO;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.Core.Shell;

namespace FileHub.Core.Keys;

/// <summary>
/// The menu entries Hub → Shortcuts lists for a key of their own (General.MenuKeys): FileHub's submenus and entries with no
/// action, the owner's favourites and custom items, and any other entry that was given a key from a menu.
/// </summary>
public static class MenuCatalog
{
    public sealed record Entry(string Place, string Key, string Label);

    public const string CopySend = "menu.copysend", Convert = "menu.convert", Views = "menu.views", Items = "menu.items", Other = "menu.other";

    /// <summary>The name an entry's key is saved under: its id; an entry of a list ("#fav") also by what it says.</summary>
    public static string KeyFor(string id, string label) => id.StartsWith('#') && !id.Contains('.') ? $"{id}:{label}" : id;

    public static List<Entry> All(AppSettings s)
    {
        var list = new List<Entry>();
        void Add(string place, string key, string label) => list.Add(new(place, key, label));
        void Each(string place, string prefix, string pairs)
        {
            foreach (var p in pairs.Split('|')) { var at = p.Split('='); Add(place, prefix + at[0], at[1]); }
        }

        Each(CopySend, "", "copysend=Copy/Send|copyto=Copy|sendto=Send|fav.choose=Choose folder…|fav.add=Add this folder to favourites|fav.addself=Add the program to favourites|fav.addprogram=Add program…|fav.remove=Remove from favourites");
        foreach (var f in s.ContextMenu.FavoriteFolders)
        {
            Add(CopySend, "#copy:" + f, "Copy to " + f);
            Add(CopySend, "#move:" + f, "Send (move) to " + f);
        }
        foreach (var p in s.ContextMenu.FavoritePrograms) Add(CopySend, "#send:" + p, "Send to " + Path.GetFileNameWithoutExtension(p));
        foreach (var f in s.ContextMenu.FavoriteFolders.Concat(s.ContextMenu.FavoritePrograms)) Add(CopySend, "#unfav:" + f, "Remove from favourites: " + f);

        Add(Convert, "convertto", "Convert to");
        foreach (var f in ConvertPlan.Formats)
        {
            Add(Convert, "#convert:" + f.Name, f.Name);
            if (f.Kind == "audio") Add(Convert, $"#convert:{f.Name}, sound only", f.Name + ", sound only (from a video)");
        }

        Each(Views, "", "view=View|viewtree=Set view for this folder and subfolders|sortby=Sort by|sorttree=Set sort for this folder and subfolders|sortasc=Sort ascending|sortdesc=Sort descending|sortadvanced=Advanced sort…|sortname=Reset sort to Name (A to Z)|sorttreecurrent=Set sort: this sort|more=Sort by: More…|sortoptions=Sort options|groupby=Group by|grouptree=Set group for this folder and subfolders");
        Each(Views, "tree.view", "1=Set view: Extra large icons|2=Set view: Large icons|3=Set view: Medium icons|4=Set view: Small icons|5=Set view: List|6=Set view: Details");
        foreach (var field in SortFields.DefaultHotkeys().Keys.Union(s.Explorer.SortHotkeys.Keys).Where(f => f is not ("Ascending" or "Descending")))
        {
            Add(Views, "#sort." + field, "Sort by " + SortFields.Label(field).ToLowerInvariant());
            Add(Views, "#treesort." + field, "Set sort: " + SortFields.Label(field).ToLowerInvariant());
        }
        foreach (var (key, label) in new[] { ("", "(None)") }.Concat(UI.Common.FileGroups.All))
        {
            Add(Views, "#group." + key, "Group by " + label);
            Add(Views, "#treegroup." + key, "Set group: " + label);
        }

        Each(Items, "", "newfile=New: Text Document|compress.7z=Compress to 7z|compress.lock=Compress with a password|colourtag=Colour tag");
        foreach (var (name, _) in Tags.Colors) Add(Items, "#tag:" + name, "Colour tag: " + name);
        Each(Items, "", "notag=No tag|showeverythingwithatag=Show everything with a tag");
        foreach (var item in s.ContextMenu.Items) Add(Items, "#custom:" + item.Label, item.Label);

        Each(Other, "", "contextmenu=Context menu…|showmoreoptions=Show more options|crop=Crop (file list)|zipextract=Extract|findduplicates=Find duplicates…|spacemap=Space map|checksums=Checksums…|mergepdfs=Merge PDFs…|importdevice=Import from this phone…|savedevice=Save to folder… (phone)|devicemore=Show more options (phone)|restore=Restore (Recycle Bin)|restoreall=Restore all|emptybin=Empty Recycle Bin|columns=Columns|showhiddenitems=Show hidden items|showfileextensions=Show file extensions|subtitles=Subtitles (video)|audiotrack=Audio track (video)|speed=Speed (video)|slideshow=Slideshow|timeperpicture=Time per picture");

        // whatever else was given a key from a menu (Windows' own entries, tracks, an entry of another area)
        foreach (var key in s.General.MenuKeys.Keys.Except(list.Select(e => e.Key)).Order(StringComparer.OrdinalIgnoreCase).ToList())
        {
            int at = key.IndexOf(':');
            Add(Other, key, key.StartsWith("win:", StringComparison.Ordinal) ? "Windows: " + key[4..] : key.StartsWith('#') && at > 0 ? key[(at + 1)..] : key);
        }
        return list.DistinctBy(e => e.Key).ToList();
    }
}
