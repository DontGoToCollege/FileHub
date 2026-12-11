using System.IO;
using System.Text.Json;
using System.Windows.Media;
using FileHub.Platform;

namespace FileHub.Core.Settings;

/// <summary>From Springboard: a Classic Start menu theme. Colours are #AARRGGBB or #RRGGBB. Your own themes are
/// JSON files in FileHub-Data\Themes (Springboard's own theme files can be copied in as they are).</summary>
public sealed class StartTheme
{
    public string Name { get; set; } = "";
    /// <summary>Menu background; its alpha is the transparency.</summary>
    public string Background { get; set; } = "#F01F1F1F";
    /// <summary>The program list on the left.</summary>
    public string Panel { get; set; } = "#FF2B2B2B";
    public string Foreground { get; set; } = "#FFFFFFFF";
    public string Accent { get; set; } = "#FF3A96DD";
    public string Hover { get; set; } = "#40FFFFFF";
    /// <summary>Blur what's behind the menu (looks best with a see-through background and square corners).</summary>
    public bool Blur { get; set; }
    public double CornerRadius { get; set; } = 8;
    public bool BuiltIn => BuiltIns.Any(b => b.Name == Name);

    public static string Dir => Path.Combine(Paths.DataDir, "Themes");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static readonly StartTheme[] BuiltIns =
    {
        new() { Name = "Dark" },
        new() { Name = "Light", Background = "#F8F3F3F3", Panel = "#FFFFFFFF", Foreground = "#FF1B1B1B", Accent = "#FF005FB8", Hover = "#20000000" },
        new() { Name = "Glass", Background = "#902B4A6F", Panel = "#E6FFFFFF", Foreground = "#FFFFFFFF", Accent = "#FF4CC2FF", Hover = "#40FFFFFF", Blur = true, CornerRadius = 0 },
        new() { Name = "Midnight", Background = "#F0101A2C", Panel = "#FF16233A", Foreground = "#FFE6EDF7", Accent = "#FF7AA2F7", Hover = "#307AA2F7" },
    };

    public static List<StartTheme> All()
    {
        var list = BuiltIns.ToList();
        if (Directory.Exists(Dir))
            foreach (var f in Directory.GetFiles(Dir, "*.json"))
            {
                try
                {
                    var t = JsonSerializer.Deserialize<StartTheme>(File.ReadAllText(f));
                    if (t != null && !string.IsNullOrWhiteSpace(t.Name) && !t.BuiltIn) list.Add(t);
                }
                catch (Exception e) { Log.Warn($"Theme {Path.GetFileName(f)} skipped: {e.Message}"); }
            }
        return list;
    }

    public static StartTheme Find(string name) => All().FirstOrDefault(t => t.Name == name) ?? BuiltIns[0];

    private static string FileFor(string name) => Path.Combine(Dir, string.Concat(name.Split(Path.GetInvalidFileNameChars())) + ".json");

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(FileFor(Name), JsonSerializer.Serialize(this, Json));
    }

    public void Delete() { if (File.Exists(FileFor(Name))) File.Delete(FileFor(Name)); }

    public override string ToString() => Name;   // what screen readers (and UI Automation) announce in theme lists

    public StartTheme Copy(string name) => new() { Name = name, Background = Background, Panel = Panel, Foreground = Foreground, Accent = Accent, Hover = Hover, Blur = Blur, CornerRadius = CornerRadius };

    /// <summary>A frozen brush from a colour string; null if it isn't one.</summary>
    public static SolidColorBrush? Brush(string colour)
    {
        try { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour)); b.Freeze(); return b; }
        catch { return null; }
    }
}
