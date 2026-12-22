using System.Windows;
using System.Windows.Controls;

namespace FileHub.UI.Hub;

public partial class HelpPage : UserControl
{
    private static readonly (string Example, string Meaning)[] Rows =
    {
        ("report budget", "names containing both words"),
        ("\"exact phrase\"", "phrase with spaces"),
        ("jpg|png", "OR: either word"),
        ("!temp", "NOT: names without the word"),
        ("(a|b) c", "grouping"),
        ("*.mp4   IMG_????.jpg", "wildcards match the whole name"),
        ("ext:jpg;png;gif", "extensions"),
        ("type:picture|video|audio|document|code|archive|executable|folder|file", "type groups (folder: / file: also work)"),
        ("size:>10mb   size:1mb..5mb", "size filters"),
        ("size:empty|tiny|small|medium|large|huge|gigantic", "size groups"),
        ("dm:today   dm:thisweek   dm:last30days", "date modified (dc: = date created)"),
        ("dm:2024-05   dm:>2024-01-01", "date modified in a month / after a date"),
        ("path:projects\\src", "match text in the full path (a \\ in a term does this too)"),
        ("infolder:\"C:\\Users\\me\\Documents\"", "inside a folder tree"),
        ("parent:C:\\Temp", "directly inside a folder"),
        ("regex:^IMG_\\d{4}\\.jpg$", "regular expression (or turn on the .* toggle)"),
        ("startwith:draft", "prefix"),
        ("endwith:_final", "suffix"),
        ("case:README", "case-sensitive"),
        ("ww:log", "whole word"),
        ("content:\"quarterly revenue\"", "full-text search inside indexed documents, PDFs included"),
        ("meta:canon   meta:\"Taylor\"", "extracted properties (camera, artist, title, author, tags…)"),
        ("artist:queen   album:\"night at\"   genre:rock   title:intro   author:smith", "file details: word starts, any case or accents; quotes make a phrase of whole words"),
        ("camera:canon   camera:\"iphone 12\"", "camera maker or model"),
        ("width:>3000   height:1080   width:1920..3840", "picture or video size in pixels"),
        ("duration:>1h   duration:3m..5m   duration:>90s", "length of audio and video"),
        ("bitrate:>256   bitrate:>8mbps", "bitrate (kbps unless it says mbps)"),
        ("taken:2024   taken:lastmonth   year:1980..1989", "date a photo was taken (same forms as dm:) / release year"),
        ("near:43.65,-79.38   near:43.65,-79.38,5km", "photos taken near a place (latitude,longitude; 1 km unless a radius is given: m, km, mi)"),
        ("has:location", "photos that say where they were taken"),
        ("tag:red   tag:any", "colour tags you set in FileHub Explorer (right-click → Colour tag)"),
        ("attrib:h   attrib:rs", "attributes (h s r a c e l)"),
        ("empty:", "empty files"),
        ("len:>60", "name length"),
        ("type:video size:>1gb dm:thisyear !sample", "combine anything"),
    };

    public HelpPage()
    {
        InitializeComponent();
        foreach (var (example, meaning) in Rows)
        {
            int row = Examples.RowDefinitions.Count;
            Examples.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var code = new TextBlock { Text = example, Style = (Style)Resources["Code"], TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 16, 3) };
            var text = new TextBlock { Text = meaning, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3) };
            Grid.SetRow(code, row); Grid.SetRow(text, row); Grid.SetColumn(text, 1);
            Examples.Children.Add(code); Examples.Children.Add(text);
        }
    }
}
