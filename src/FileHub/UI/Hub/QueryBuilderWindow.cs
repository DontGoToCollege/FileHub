using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FileHub.UI.Common;

namespace FileHub.UI.Hub;

/// <summary>
/// Hub → Search → Query builder: pick what you're looking for in plain words (Name contains…, Size is bigger than…), in
/// groups ("stages") that must all match or any one match. It writes FileHub's own search syntax into the search box as
/// you go, so the results behind it update live and the text it shows teaches the syntax.
/// </summary>
public sealed class QueryBuilderWindow : Window
{
    // ---------------------------------------------------------------- the model (kept by the Search page between openings)

    public sealed class Condition
    {
        public string Field = "name";
        public int Op;
        public string A = "", B = "";
        public string Unit = "MB", Unit2 = "MB";
        public DateTime? D1, D2;
    }

    public sealed class Group
    {
        public bool Any;
        public List<Condition> Conditions = new() { new Condition() };
    }

    public sealed class State
    {
        public bool Any;
        public List<Group> Groups = new() { new Group() };
        public string Built = "";
    }

    private enum Editor { Text, None, Number, Size, SizeRange, Date, DateRange, LastN, Choice, Folder }

    private sealed record Op(string Label, Editor Editor, string Hint = "", (string Label, string Value)[]? Choices = null);
    private sealed record Field(string Id, string Label, Op[] Ops);

    private static readonly (string, string)[] Kinds =
    {
        ("Pictures", "picture"), ("Videos", "video"), ("Audio", "audio"), ("Documents", "document"), ("Code", "code"),
        ("Archives (zip, rar…)", "archive"), ("Programs", "executable"), ("Folders", "folder"), ("Files (not folders)", "file"),
    };
    private static readonly (string, string)[] SizeGroups =
    {
        ("empty (0 bytes)", "empty"), ("tiny (under 10 KB)", "tiny"), ("small (10-100 KB)", "small"), ("medium (100 KB-1 MB)", "medium"),
        ("large (1-16 MB)", "large"), ("huge (16-128 MB)", "huge"), ("gigantic (over 128 MB)", "gigantic"),
    };
    private static readonly (string, string)[] Periods =
    {
        ("today", "today"), ("yesterday", "yesterday"), ("this week", "thisweek"), ("last week", "lastweek"), ("this month", "thismonth"),
        ("last month", "lastmonth"), ("this year", "thisyear"), ("last year", "lastyear"),
    };
    private static readonly (string, string)[] Attributes =
    {
        ("hidden", "h"), ("a system file", "s"), ("read-only", "r"), ("compressed", "c"), ("encrypted", "e"), ("a link or junction", "l"),
    };
    private static readonly string[] SizeUnits = { "bytes", "KB", "MB", "GB" };
    private static readonly string[] TimeUnits = { "days", "weeks", "months", "years" };

    private static Op[] DateOps() => new Op[]
    {
        new("is", Editor.Choice, Choices: Periods), new("is in the last", Editor.LastN), new("is after", Editor.Date), new("is before", Editor.Date),
        new("is between", Editor.DateRange), new("is on", Editor.Date),
    };

    private static Op[] PixelOps() => new Op[] { new("is more than", Editor.Number, "pixels"), new("is less than", Editor.Number, "pixels"), new("is exactly", Editor.Number, "pixels"), new("is between", Editor.SizeRange) };
    private static readonly string[] LengthUnits = { "minutes", "seconds", "hours" };

    private static readonly Field[] Fields =
    {
        new("name", "Name", new Op[] { new("contains", Editor.Text, "report"), new("doesn't contain", Editor.Text, "draft"), new("starts with", Editor.Text, "IMG_"),
            new("ends with", Editor.Text, "_final"), new("is exactly", Editor.Text, "notes.txt"), new("matches pattern (* = anything, ? = one letter)", Editor.Text, "IMG_????.jpg") }),
        new("kind", "Kind", new Op[] { new("is", Editor.Choice, Choices: Kinds), new("is not", Editor.Choice, Choices: Kinds) }),
        new("ext", "Extension", new Op[] { new("is one of", Editor.Text, "jpg, png, gif"), new("is not one of", Editor.Text, "tmp, log") }),
        new("size", "Size", new Op[] { new("is bigger than", Editor.Size), new("is smaller than", Editor.Size), new("is between", Editor.SizeRange), new("is", Editor.Choice, Choices: SizeGroups) }),
        new("dm", "Date modified", DateOps()),
        new("dc", "Date created", DateOps()),
        new("folder", "Folder", new Op[] { new("is inside (with its subfolders)", Editor.Folder), new("is directly inside", Editor.Folder), new("is not inside", Editor.Folder) }),
        new("path", "Full path", new Op[] { new("contains", Editor.Text, "projects\\src"), new("doesn't contain", Editor.Text, "node_modules") }),
        new("content", "Text inside the file", new Op[] { new("contains", Editor.Text, "quarterly revenue"), new("doesn't contain", Editor.Text, "confidential") }),
        new("meta", "Details (camera, artist, title, author, tags…)", new Op[] { new("contain", Editor.Text, "Canon") }),
        new("artist", "Artist", new Op[] { new("contains", Editor.Text, "queen") }),
        new("album", "Album", new Op[] { new("contains", Editor.Text, "greatest hits") }),
        new("genre", "Genre", new Op[] { new("contains", Editor.Text, "rock") }),
        new("title", "Title", new Op[] { new("contains", Editor.Text, "intro") }),
        new("author", "Author", new Op[] { new("contains", Editor.Text, "smith") }),
        new("camera", "Camera (maker or model)", new Op[] { new("contains", Editor.Text, "canon") }),
        new("width", "Width (pixels)", PixelOps()),
        new("height", "Height (pixels)", PixelOps()),
        new("duration", "Length (audio, video)", new Op[] { new("is longer than", Editor.Size), new("is shorter than", Editor.Size), new("is between", Editor.SizeRange) }),
        new("bitrate", "Bitrate", new Op[] { new("is higher than", Editor.Number, "kbps"), new("is lower than", Editor.Number, "kbps") }),
        new("taken", "Date taken (photos)", DateOps()),
        new("year", "Release year", new Op[] { new("is", Editor.Number, ""), new("is after", Editor.Number, ""), new("is before", Editor.Number, "") }),
        new("location", "Photo location", new Op[] { new("is known", Editor.None), new("is near (latitude,longitude,radius)", Editor.Text, "43.65,-79.38,5km") }),
        new("attrib", "Attribute", new Op[] { new("is", Editor.Choice, Choices: Attributes), new("is not", Editor.Choice, Choices: Attributes) }),
        new("len", "Name length", new Op[] { new("is longer than", Editor.Number, "characters"), new("is shorter than", Editor.Number, "characters") }),
    };

    // ---------------------------------------------------------------- turning the model into search text

    /// <summary>The search text for the state ("" while nothing is filled in).</summary>
    public static string Build(State s)
    {
        var groups = s.Groups.Select(g => (g, parts: g.Conditions.Select(Term).Where(t => t.Length > 0).ToList())).Where(x => x.parts.Count > 0).ToList();
        var texts = groups.Select(x =>
        {
            string joined = string.Join(x.g.Any ? " | " : " ", x.parts);
            // "|" splits the whole search where it isn't in brackets, so an any-group always gets them; an all-group only next to others
            return x.parts.Count > 1 && (x.g.Any || groups.Count > 1) ? "(" + joined + ")" : joined;
        }).ToList();
        return string.Join(s.Any ? " | " : " ", texts);
    }

    private static string Q(string v)
    {
        v = v.Trim().Replace("\"", "");
        return v.IndexOfAny(new[] { ' ', '\t', '|', '(', ')', '!', ':', ';' }) >= 0 ? "\"" + v + "\"" : v;
    }

    private static string Num(string v) => double.TryParse(v.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out double d) && d >= 0 ? d.ToString(CultureInfo.InvariantCulture) : "";
    private static string Unit(string u) => u == "bytes" ? "b" : u.ToLowerInvariant();
    private static string Day(DateTime? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";

    private static string Term(Condition c)
    {
        string a = c.A.Trim();
        switch (c.Field)
        {
            case "name":
                if (a.Length == 0) return "";
                return c.Op switch
                {
                    0 => Q(a),
                    1 => "!" + Q(a),
                    2 => "startwith:" + Q(a),
                    3 => "endwith:" + Q(a),
                    4 => "regex:\"^" + Regex.Escape(a.Replace("\"", "")) + "$\"",
                    _ => "wfn:" + Q(a),
                };
            case "kind": return a.Length == 0 ? "" : (c.Op == 1 ? "!" : "") + "type:" + a;
            case "ext":
            {
                var exts = a.Split(new[] { ',', ';', ' ', '|' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.TrimStart('*', '.')).Where(x => x.Length > 0).ToList();
                return exts.Count == 0 ? "" : (c.Op == 1 ? "!" : "") + "ext:" + string.Join(";", exts);
            }
            case "size":
            {
                if (c.Op == 3) return a.Length == 0 ? "" : "size:" + a;
                string n1 = Num(a);
                if (n1.Length == 0) return "";
                if (c.Op == 0) return "size:>" + n1 + Unit(c.Unit);
                if (c.Op == 1) return "size:<" + n1 + Unit(c.Unit);
                string n2 = Num(c.B);
                return n2.Length == 0 ? "" : "size:" + n1 + Unit(c.Unit) + ".." + n2 + Unit(c.Unit2);
            }
            case "dm": case "dc": case "taken":
            {
                string k = c.Field + ":";
                return c.Op switch
                {
                    0 => a.Length == 0 ? "" : k + a,
                    1 => Num(a) is { Length: > 0 } n && !n.Contains('.') && n != "0" ? k + "last" + n + c.Unit : "",
                    2 => c.D1 == null ? "" : k + ">" + Day(c.D1),
                    3 => c.D1 == null ? "" : k + "<" + Day(c.D1),
                    4 => c.D1 == null || c.D2 == null ? "" : k + Day(c.D1 <= c.D2 ? c.D1 : c.D2) + ".." + Day(c.D1 <= c.D2 ? c.D2 : c.D1),
                    _ => c.D1 == null ? "" : k + Day(c.D1),
                };
            }
            case "folder":
            {
                if (a.Length == 0) return "";
                string p = "\"" + a.Replace("\"", "").TrimEnd('\\') + (a.TrimEnd('\\').EndsWith(':') ? "\\" : "") + "\"";
                return c.Op switch { 0 => "infolder:" + p, 1 => "parent:" + p, _ => "!infolder:" + p };
            }
            case "path": return a.Length == 0 ? "" : (c.Op == 1 ? "!" : "") + "path:" + Q(a);
            case "content": return a.Length == 0 ? "" : (c.Op == 1 ? "!" : "") + "content:" + Q(a);
            case "meta": return a.Length == 0 ? "" : "meta:" + Q(a);
            case "artist": case "album": case "genre": case "title": case "author": case "camera":
                return a.Length == 0 ? "" : c.Field + ":" + Q(a);
            case "width": case "height":
            {
                string n1 = Num(a), n2 = Num(c.B);
                if (n1.Length == 0) return "";
                return c.Op switch { 0 => c.Field + ":>" + n1, 1 => c.Field + ":<" + n1, 2 => c.Field + ":" + n1, _ => n2.Length == 0 ? "" : c.Field + ":" + n1 + ".." + n2 };
            }
            case "duration":
            {
                static string U(string unit) => unit == "hours" ? "h" : unit == "seconds" ? "s" : "m";
                string n1 = Num(a), n2 = Num(c.B);
                if (n1.Length == 0) return "";
                return c.Op switch { 0 => "duration:>" + n1 + U(c.Unit), 1 => "duration:<" + n1 + U(c.Unit), _ => n2.Length == 0 ? "" : "duration:" + n1 + U(c.Unit) + ".." + n2 + U(c.Unit2) };
            }
            case "bitrate": return Num(a) is { Length: > 0 } kbps ? "bitrate:" + (c.Op == 0 ? ">" : "<") + kbps : "";
            case "year": return a.Length == 4 && Num(a).Length > 0 ? "year:" + (c.Op == 1 ? ">" : c.Op == 2 ? "<" : "") + a : "";
            case "location": return c.Op == 0 ? "has:location" : a.Length == 0 ? "" : "near:" + a.Replace(" ", "").Replace("\"", "");
            case "attrib": return a.Length == 0 ? "" : (c.Op == 1 ? "!" : "") + "attrib:" + a;
            case "len":
            {
                string n = Num(a);
                return n.Length == 0 || n.Contains('.') ? "" : "len:" + (c.Op == 0 ? ">" : "<") + n;
            }
        }
        return "";
    }

    /// <summary>--test --query-selftest: every field and condition with a sample value, built and run through the real search.</summary>
    public static void SelfTest()
    {
        var day = DateTime.Today.AddDays(-7);
        var samples = new List<Condition>();
        foreach (var f in Fields)
            for (int op = 0; op < f.Ops.Length; op++)
            {
                var o = f.Ops[op];
                samples.Add(new Condition
                {
                    Field = f.Id, Op = op, D1 = day, D2 = DateTime.Today, Unit = o.Editor == Editor.LastN ? "days" : "MB", Unit2 = "GB",
                    A = o.Editor switch
                    {
                        Editor.Choice => o.Choices![0].Value, Editor.Folder => Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                        Editor.Text => f.Id == "ext" ? "jpg, .png" : f.Id == "location" ? "43.65,-79.38,5km" : "re port", _ => f.Id == "year" ? "2024" : "3",
                    },
                    B = "2",
                });
            }
        // the default empty line in each new Group/State builds to nothing, so the collection initialisers below only add
        var opts = new FileHub.Core.Search.SearchOptions { MaxResults = 1 };
        void Run(string label, State st)
        {
            string q = Build(st);
            try
            {
                var r = App.Search.Search(q, opts, CancellationToken.None);
                FileHub.Platform.Log.Info($"Query selftest {label}: {q}  →  {r.TotalMatches:N0} matches{(r.Error != null ? "  ERROR " + r.Error : "")}");
            }
            catch (Exception ex) { FileHub.Platform.Log.Warn($"Query selftest {label}: {q}  →  FAILED {ex.Message}"); }
        }
        foreach (var c in samples) Run(c.Field + "/" + c.Op, new State { Groups = { new Group { Conditions = { c } } } });
        var g1 = new Group { Conditions = { new Condition { Field = "kind", A = "video" }, new Condition { Field = "size", A = "100", Unit = "MB" } } };
        var g2 = new Group { Any = true, Conditions = { new Condition { Field = "ext", A = "mkv" }, new Condition { Field = "ext", A = "mp4" } } };
        Run("stages-all", new State { Groups = { g1, g2 } });
        Run("stages-any", new State { Any = true, Groups = { g1, g2 } });
    }

    // ---------------------------------------------------------------- the window

    private readonly State _state;
    private readonly Action<string> _apply;
    private readonly StackPanel _groups = new();
    private readonly ComboBox _topAny = new() { MinWidth = 150, Margin = new Thickness(6, 0, 6, 0) };
    private readonly TextBox _built = new() { IsReadOnly = true, FontFamily = new FontFamily("Cascadia Mono, Consolas"), TextWrapping = TextWrapping.Wrap, Padding = new Thickness(6, 4, 6, 4) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly StackPanel _topRow = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };

    public QueryBuilderWindow(State state, Action<string> apply)
    {
        _state = state; _apply = apply;
        Title = "Query builder";
        Width = 860; Height = 600; MinWidth = 640; MinHeight = 360;
        ShowInTaskbar = false;
        FontFamily = (FontFamily)Application.Current.FindResource("UIFont"); FontSize = 13;
        SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");

        var intro = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10),
            Text = "Pick what you're looking for, one line at a time; the results update as you go. Put lines in a group to say " +
                   "\"all of these\" or \"any of these\", and add more groups for a search in stages (for example: big videos, " +
                   "and also in one of two folders).",
        };
        intro.SetResourceReference(StyleProperty, "Secondary");

        _topAny.Items.Add("every group"); _topAny.Items.Add("any one group");
        _topAny.SelectedIndex = state.Any ? 1 : 0;
        _topAny.SelectionChanged += (_, _) => { _state.Any = _topAny.SelectedIndex == 1; Changed(); };
        _topRow.Children.Add(new TextBlock { Text = "Show items that match", VerticalAlignment = VerticalAlignment.Center });
        _topRow.Children.Add(_topAny);

        var addGroup = new Button { Content = "+ Add a group (another stage)", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        addGroup.Click += (_, _) => { _state.Groups.Add(new Group()); Render(); Changed(); };

        var body = new StackPanel { Margin = new Thickness(16, 14, 16, 8) };
        body.Children.Add(intro); body.Children.Add(_topRow); body.Children.Add(_groups); body.Children.Add(addGroup);

        var builtLabel = new TextBlock { Text = "Search text it makes (you can also type this in the search box yourself):", Margin = new Thickness(0, 0, 0, 4) };
        builtLabel.SetResourceReference(StyleProperty, "Caption");
        var startOver = new Button { Content = "Start over", MinWidth = 90 };
        startOver.Click += (_, _) => { _state.Groups.Clear(); _state.Groups.Add(new Group()); _state.Any = false; _topAny.SelectedIndex = 0; Render(); Changed(); };
        var close = new Button { Content = "Done", MinWidth = 90, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        close.Click += (_, _) => Close();
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { Close(); e.Handled = true; } };   // IsCancel only works for ShowDialog
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(startOver); buttons.Children.Add(close);
        var footer = new StackPanel { Margin = new Thickness(16, 8, 16, 14) };
        footer.Children.Add(builtLabel); footer.Children.Add(_built); footer.Children.Add(_status); footer.Children.Add(buttons);
        var footerBorder = new Border { Child = footer, BorderThickness = new Thickness(0, 1, 0, 0) };
        footerBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        var root = new DockPanel();
        DockPanel.SetDock(footerBorder, Dock.Bottom);
        root.Children.Add(footerBorder);
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
        Loaded += (_, _) => ThemeManager.ApplyToWindow(this);
        ScreenFit.Attach(this);
        Render();
        _built.Text = Build(_state);
    }

    /// <summary>The Search page's status line (match count, or why the search failed).</summary>
    public void ShowStatus(string text) => _status.Text = text;

    private void Changed()
    {
        string q = Build(_state);
        _built.Text = q;
        _state.Built = q;
        _apply(q);
    }

    private void Render()
    {
        _topRow.Visibility = _state.Groups.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _groups.Children.Clear();
        for (int i = 0; i < _state.Groups.Count; i++) _groups.Children.Add(GroupCard(_state.Groups[i], i));
    }

    private FrameworkElement GroupCard(Group g, int index)
    {
        var any = new ComboBox { MinWidth = 120, Margin = new Thickness(6, 0, 6, 0) };
        any.Items.Add("all"); any.Items.Add("any");
        any.SelectedIndex = g.Any ? 1 : 0;
        any.SelectionChanged += (_, _) => { g.Any = any.SelectedIndex == 1; Changed(); };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        if (_state.Groups.Count > 1)
        {
            var remove = new Button { Content = "Remove group", Padding = new Thickness(8, 2, 8, 2) };
            remove.Click += (_, _) => { _state.Groups.Remove(g); Render(); Changed(); };
            DockPanel.SetDock(remove, Dock.Right);
            head.Children.Add(remove);
        }
        var title = new StackPanel { Orientation = Orientation.Horizontal };
        title.Children.Add(new TextBlock { Text = _state.Groups.Count > 1 ? $"Group {index + 1}: items that match" : "Find items that match", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold });
        title.Children.Add(any);
        title.Children.Add(new TextBlock { Text = "of these:", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold });
        head.Children.Add(title);

        var panel = new StackPanel();
        panel.Children.Add(head);
        foreach (var c in g.Conditions) panel.Children.Add(ConditionRow(g, c));
        var add = new Button { Content = "+ Add a line", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        add.Click += (_, _) => { g.Conditions.Add(new Condition()); Render(); };
        panel.Children.Add(add);
        var card = new Border { Child = panel, Margin = new Thickness(0, 0, 0, 10) };
        card.SetResourceReference(StyleProperty, "Card");
        return card;
    }

    private FrameworkElement ConditionRow(Group g, Condition c)
    {
        var field = Fields.First(f => f.Id == c.Field);
        var fieldBox = new ComboBox { Width = 190, Margin = new Thickness(0, 0, 6, 0) };
        foreach (var f in Fields) fieldBox.Items.Add(f.Label);
        fieldBox.SelectedIndex = Array.IndexOf(Fields, field);
        var opBox = new ComboBox { Width = 200, Margin = new Thickness(0, 0, 6, 0) };
        foreach (var o in field.Ops) opBox.Items.Add(o.Label);
        opBox.SelectedIndex = Math.Clamp(c.Op, 0, field.Ops.Length - 1);
        c.Op = opBox.SelectedIndex;

        var remove = new Button { Content = "\uE711", FontSize = 10, Width = 30, ToolTip = "Remove this line", Margin = new Thickness(6, 0, 0, 0) };
        remove.SetResourceReference(StyleProperty, "IconButton");
        remove.Click += (_, _) => { g.Conditions.Remove(c); if (g.Conditions.Count == 0) g.Conditions.Add(new Condition()); Render(); Changed(); };

        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(fieldBox, Dock.Left); DockPanel.SetDock(opBox, Dock.Left); DockPanel.SetDock(remove, Dock.Right);
        row.Children.Add(fieldBox); row.Children.Add(opBox); row.Children.Add(remove);
        row.Children.Add(ValueEditor(field.Ops[c.Op], c));

        fieldBox.SelectionChanged += (_, _) =>
        {
            c.Field = Fields[fieldBox.SelectedIndex].Id; c.Op = 0; c.A = c.B = ""; c.D1 = c.D2 = null; c.Unit = c.Unit2 = "MB";
            if (c.Field is "dm" or "dc" or "taken") c.Unit = "days";
            Render(); Changed();
        };
        opBox.SelectionChanged += (_, _) =>
        {
            var before = field.Ops[c.Op].Editor;
            c.Op = opBox.SelectedIndex;
            if (field.Ops[c.Op].Editor != before) { c.A = c.B = ""; c.D1 = c.D2 = null; if (c.Field is "dm" or "dc" or "taken") c.Unit = "days"; }
            Render(); Changed();
        };
        return row;
    }

    private FrameworkElement ValueEditor(Op op, Condition c)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        TextBox Text(string value, Action<string> set, double width, string hint)
        {
            var t = new TextBox { Text = value, Width = width, ToolTip = hint.Length > 0 ? "For example: " + hint : null, VerticalContentAlignment = VerticalAlignment.Center };
            t.TextChanged += (_, _) => { set(t.Text); Changed(); };
            return t;
        }
        ComboBox Pick(string[] items, string value, Action<string> set)
        {
            var b = new ComboBox { MinWidth = 80, Margin = new Thickness(6, 0, 0, 0) };
            foreach (var i in items) b.Items.Add(i);
            b.SelectedItem = items.Contains(value) ? value : items[0];
            set((string)b.SelectedItem);
            b.SelectionChanged += (_, _) => { set((string)b.SelectedItem); Changed(); };
            return b;
        }
        TextBlock Label(string s) => new() { Text = s, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
        DatePicker Date(DateTime? value, Action<DateTime?> set)
        {
            var d = new DatePicker { SelectedDate = value, Width = 140 };
            d.SelectedDateChanged += (_, _) => { set(d.SelectedDate); Changed(); };
            return d;
        }

        switch (op.Editor)
        {
            case Editor.Text:
            {
                var t = Text(c.A, v => c.A = v, double.NaN, op.Hint);
                t.MinWidth = 180;
                return t;
            }
            case Editor.Number:
                panel.Children.Add(Text(c.A, v => c.A = v, 80, ""));
                panel.Children.Add(Label(op.Hint));
                break;
            case Editor.Size:
                panel.Children.Add(Text(c.A, v => c.A = v, 80, "5"));
                panel.Children.Add(Pick(c.Field == "duration" ? LengthUnits : SizeUnits, c.Unit, v => c.Unit = v));
                break;
            case Editor.SizeRange:   // also width, height (no units) and length
            {
                var units = c.Field == "size" ? SizeUnits : c.Field == "duration" ? LengthUnits : null;
                panel.Children.Add(Text(c.A, v => c.A = v, 70, ""));
                if (units != null) panel.Children.Add(Pick(units, c.Unit, v => c.Unit = v));
                panel.Children.Add(Label("and"));
                panel.Children.Add(Text(c.B, v => c.B = v, 70, ""));
                if (units != null) panel.Children.Add(Pick(units, c.Unit2, v => c.Unit2 = v));
                break;
            }
            case Editor.Date:
                panel.Children.Add(Date(c.D1, v => c.D1 = v));
                break;
            case Editor.DateRange:
                panel.Children.Add(Date(c.D1, v => c.D1 = v));
                panel.Children.Add(Label("and"));
                panel.Children.Add(Date(c.D2, v => c.D2 = v));
                break;
            case Editor.LastN:
                panel.Children.Add(Text(c.A, v => c.A = v, 70, "30"));
                if (!TimeUnits.Contains(c.Unit)) c.Unit = "days";
                panel.Children.Add(Pick(TimeUnits, c.Unit, v => c.Unit = v));
                break;
            case Editor.Choice:
            {
                var b = new ComboBox { MinWidth = 200 };
                foreach (var (label, _) in op.Choices!) b.Items.Add(label);
                int i = Array.FindIndex(op.Choices!, x => x.Value == c.A);
                b.SelectedIndex = i >= 0 ? i : 0;
                c.A = op.Choices![b.SelectedIndex].Value;
                b.SelectionChanged += (_, _) => { c.A = op.Choices![b.SelectedIndex].Value; Changed(); };
                panel.Children.Add(b);
                break;
            }
            case Editor.Folder:
            {
                var dock = new DockPanel();
                var browse = new Button { Content = "Browse…", Margin = new Thickness(6, 0, 0, 0) };
                var t = Text(c.A, v => c.A = v, double.NaN, "C:\\Users\\Public\\Pictures");
                t.MinWidth = 160;
                browse.Click += (_, _) =>
                {
                    var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Pick the folder" };
                    if (dlg.ShowDialog(this) == true) t.Text = dlg.FolderName;
                };
                DockPanel.SetDock(browse, Dock.Right);
                dock.Children.Add(browse); dock.Children.Add(t);
                return dock;
            }
        }
        return panel;
    }
}
