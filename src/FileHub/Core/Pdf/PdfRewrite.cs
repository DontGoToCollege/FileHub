using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace FileHub.Core.Pdf;

/// <summary>
/// Reorders, turns and removes pages by rewriting the page tree, in an update appended to a file PDFium has just written
/// whole (plain objects, an ordinary xref table). PDFium's own page moving drops what a page inherits from the tree (its
/// size, turn and fonts), and its page deleting leaves a removed page's field values in the file; this does neither.
/// The result still needs one full save by PDFium, which throws away everything no longer pointed at.
/// </summary>
internal static partial class PdfRewrite
{
    private static readonly string[] Inherited = { "MediaBox", "CropBox", "Resources", "Rotate" };

    [GeneratedRegex(@"^(\d+)\s+(\d+)\s+R$")] private static partial Regex RefOnly();

    private sealed class Dict : List<(string Key, string Value)>
    {
        public string? Get(string key) => Find(e => e.Key == key).Value;
        public void Set(string key, string value)
        {
            int i = FindIndex(e => e.Key == key);
            if (i >= 0) this[i] = (key, value); else Add((key, value));
        }
        public override string ToString() => "<<" + string.Concat(this.Select(e => $"/{e.Key} {e.Value}\n")) + ">>";
    }

    /// <param name="baseCount">Pages that were the file's own; the ones after were just added, and take no turn or crop
    /// from the tree.</param>
    /// <param name="order">The pages (their places now) that make the new file, in order.</param>
    /// <param name="turns">For each of them, quarter turns to add.</param>
    public static byte[] Arrange(byte[] pdf, int baseCount, IReadOnlyList<int> order, IReadOnlyList<int> turns)
    {
        // one byte is one character throughout, so places in the text are places in the file
        var file = new File_(Encoding.Latin1.GetString(pdf));
        var changed = new SortedDictionary<int, string>();
        int rootNumber = Number(file.Trailer.Get("Root")) ?? throw Bad("no catalogue");
        var catalog = file.Dictionary(rootNumber);
        int treeNumber = Number(catalog.Get("Pages")) ?? throw Bad("no page tree");

        var pages = new List<(int Number, Dict Page, Dictionary<string, string> From)>();
        var seen = new HashSet<int>();
        void Walk(int number, Dictionary<string, string> from)
        {
            if (!seen.Add(number)) throw Bad("the page tree loops");
            var node = file.Dictionary(number);
            if (node.Get("Type") != "/Pages" && node.Get("Kids") == null) { pages.Add((number, node, from)); return; }
            var mine = new Dictionary<string, string>(from);
            foreach (var key in Inherited) if (node.Get(key) is { } v) mine[key] = v;
            foreach (var kid in Refs(file.Resolve(node.Get("Kids") ?? "[]"))) Walk(kid, mine);
        }
        Walk(treeNumber, new());
        if (order.Count == 0 || order.Count != turns.Count || order.Distinct().Count() != order.Count || order.Any(i => i < 0 || i >= pages.Count))
            throw Bad("the pages asked for aren't there");

        for (int p = 0; p < order.Count; p++)
        {
            int at = order[p];
            var (number, page, from) = pages[at];
            foreach (var key in Inherited)
            {
                if (page.Get(key) != null || !from.TryGetValue(key, out var value)) continue;
                if (at >= baseCount)
                {
                    if (key == "Rotate") page.Set(key, "0");
                    else if (key == "CropBox" && page.Get("MediaBox") is { } box) page.Set(key, box);
                    continue;
                }
                // a string's encryption is tied to the object it's in: it can't be copied to another one
                if (file.Trailer.Get("Encrypt") != null && RefOnly().Match(value) is { Success: false } && HasString(value))
                    throw Bad("this protected file's pages can't be rearranged");
                page.Set(key, value);
            }
            if (turns[p] % 4 != 0)
            {
                int now = int.TryParse(file.Resolve(page.Get("Rotate") ?? "0"), out int r) ? r : 0;
                page.Set("Rotate", ((((now / 90 + turns[p]) % 4) + 4) % 4 * 90).ToString());
            }
            page.Set("Parent", $"{treeNumber} 0 R");
            changed[number] = page.ToString();
        }

        var tree = file.Dictionary(treeNumber);
        tree.Set("Kids", "[" + string.Join(" ", order.Select(i => $"{pages[i].Number} 0 R")) + "]");
        tree.Set("Count", order.Count.ToString());
        changed[treeNumber] = tree.ToString();

        // what goes with the removed pages: the pages, their annotations, and the fields that were only on them
        var kept = order.ToHashSet();
        IEnumerable<int> Annots(Dict page) => page.Get("Annots") is { } a ? Refs(file.Resolve(a)) : Enumerable.Empty<int>();
        var stays = order.SelectMany(i => Annots(pages[i].Page)).ToHashSet();
        var goes = new HashSet<int>();
        for (int i = 0; i < pages.Count; i++)
        {
            if (kept.Contains(i)) continue;
            changed[pages[i].Number] = "null";
            foreach (int a in Annots(pages[i].Page))
                if (!stays.Contains(a)) { goes.Add(a); changed[a] = "null"; }
        }

        bool moved = order.Count != pages.Count || order.Where((at, i) => at != i).Any();
        bool catalogChanged = moved && catalog.RemoveAll(e => e.Key == "PageLabels") > 0;   // they count by place
        if (goes.Count > 0 && catalog.Get("AcroForm") is { } formValue)
        {
            int? formNumber = Number(formValue);
            var form = formNumber is { } n ? file.Dictionary(n) : Parse(formValue);
            var gone = new HashSet<int>(goes);
            var walked = new HashSet<int>();
            bool Stays(int field)
            {
                if (!walked.Add(field)) return !gone.Contains(field);
                if (gone.Contains(field)) return false;
                var node = file.Dictionary(field, orEmpty: true);
                if (node.Get("Kids") is not { } k) return true;
                var kids = Refs(file.Resolve(k)).ToList();
                var left = kids.Where(Stays).ToList();
                if (left.Count == 0 && kids.Count > 0) { gone.Add(field); changed[field] = "null"; return false; }
                if (left.Count != kids.Count)
                {
                    node.Set("Kids", "[" + string.Join(" ", left.Select(x => $"{x} 0 R")) + "]");
                    changed[field] = node.ToString();
                }
                return true;
            }
            var fields = Refs(file.Resolve(form.Get("Fields") ?? "[]")).ToList();
            form.Set("Fields", "[" + string.Join(" ", fields.Where(Stays).Select(x => $"{x} 0 R")) + "]");
            if (form.Get("CO") is { } order_)
                form.Set("CO", "[" + string.Join(" ", Refs(file.Resolve(order_)).Where(x => !gone.Contains(x)).Select(x => $"{x} 0 R")) + "]");
            if (formNumber is { } number) changed[number] = form.ToString();
            else { catalog.Set("AcroForm", form.ToString()); catalogChanged = true; }
        }
        if (catalogChanged) changed[rootNumber] = catalog.ToString();
        return Append(pdf, file, changed);
    }

    private static byte[] Append(byte[] pdf, File_ file, SortedDictionary<int, string> changed)
    {
        var add = new StringBuilder("\n");
        var at = new Dictionary<int, int>();
        foreach (var (number, body) in changed)
        {
            if (!file.Offsets.TryGetValue(number, out var was)) continue;
            at[number] = pdf.Length + add.Length;
            add.Append(number).Append(' ').Append(was.Generation).Append(" obj\n").Append(body).Append("\nendobj\n");
        }
        int xref = pdf.Length + add.Length;
        add.Append("xref\n");
        foreach (var (number, offset) in at.OrderBy(a => a.Key))
            add.Append($"{number} 1\n{offset:D10} {file.Offsets[number].Generation:D5} n \n");
        var trailer = new Dict();
        foreach (var key in new[] { "Size", "Root", "Info", "Encrypt", "ID" })
            if (file.Trailer.Get(key) is { } value) trailer.Set(key, value);
        trailer.Set("Prev", file.Start.ToString());
        add.Append("trailer\n").Append(trailer).Append($"\nstartxref\n{xref}\n%%EOF\n");
        return [.. pdf, .. Encoding.Latin1.GetBytes(add.ToString())];
    }

    private static InvalidDataException Bad(string why) => new("Its pages can't be changed: " + why);
    private static int? Number(string? value) => value != null && RefOnly().Match(value) is { Success: true } m ? int.Parse(m.Groups[1].Value) : null;
    /// <summary>The objects an array points at itself: not those mentioned inside a dictionary written in it.</summary>
    private static List<int> Refs(string array)
    {
        var found = new List<int>();
        if (!array.StartsWith('[')) return found;
        for (int i = 1; ;)
        {
            Skip(array, ref i);
            if (i >= array.Length || array[i] == ']') return found;
            if (Number(Value(array, ref i)) is { } n) found.Add(n);
        }
    }

    // ------------------------------------------------------------------ reading

    private sealed partial class File_
    {
        public readonly string Text;
        public readonly Dictionary<int, (int Offset, int Generation)> Offsets = new();
        public readonly Dict Trailer;
        public readonly int Start;

        public File_(string text)
        {
            Text = text;
            int tail = text.LastIndexOf("startxref", StringComparison.Ordinal);
            if (tail < 0) throw Bad("no index");
            int i = tail + 9;
            Start = int.Parse(Word(text, ref i));
            Dict? newest = null;
            var done = new HashSet<int>();
            for (int at = Start; at >= 0 && done.Add(at);)
            {
                int p = at;
                if (Word(text, ref p) != "xref") throw Bad("its index is of another kind");
                while (true)
                {
                    string word = Word(text, ref p);
                    if (word == "trailer") break;
                    int first = int.Parse(word), count = int.Parse(Word(text, ref p));
                    for (int n = first; n < first + count; n++)
                    {
                        int offset = int.Parse(Word(text, ref p)), generation = int.Parse(Word(text, ref p));
                        if (Word(text, ref p) == "n") Offsets.TryAdd(n, (offset, generation));   // the newest section was read first
                    }
                }
                Skip(text, ref p);
                var trailer = Parse(Value(text, ref p));
                newest ??= trailer;
                at = int.TryParse(trailer.Get("Prev"), out int prev) ? prev : -1;
            }
            Trailer = newest ?? throw Bad("no trailer");
        }

        private string Body(int number)
        {
            if (!Offsets.TryGetValue(number, out var o)) return "null";
            int i = o.Offset;
            Word(Text, ref i); Word(Text, ref i);
            if (Word(Text, ref i) != "obj") throw Bad("a broken object");
            Skip(Text, ref i);
            return Value(Text, ref i);
        }

        public Dict Dictionary(int number, bool orEmpty = false)
        {
            var body = Body(number);
            if (body.StartsWith("<<", StringComparison.Ordinal)) return Parse(body);
            return orEmpty ? new Dict() : throw Bad("an object is missing");
        }

        /// <summary>What a value stands for: itself, or the object it points at.</summary>
        public string Resolve(string value) => Number(value) is { } n ? Body(n) : value;
    }

    private static Dict Parse(string dictionary)
    {
        var result = new Dict();
        int i = 2;
        while (true)
        {
            Skip(dictionary, ref i);
            if (i >= dictionary.Length || dictionary[i] != '/') return result;
            string key = Word(dictionary, ref i)[1..];
            Skip(dictionary, ref i);
            result.Add((key, Value(dictionary, ref i)));
        }
    }

    private static bool Delimits(char c) => c is '(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '/' or '%';
    private static bool Space(char c) => c is '\0' or '\t' or '\n' or '\f' or '\r' or ' ';

    private static void Skip(string s, ref int i)
    {
        while (i < s.Length)
        {
            if (Space(s[i])) i++;
            else if (s[i] == '%') while (i < s.Length && s[i] is not ('\n' or '\r')) i++;
            else return;
        }
    }

    /// <summary>The next name, number or keyword.</summary>
    private static string Word(string s, ref int i)
    {
        Skip(s, ref i);
        int from = i;
        if (i < s.Length && s[i] == '/') i++;
        while (i < s.Length && !Space(s[i]) && !Delimits(s[i])) i++;
        return s[from..i];
    }

    /// <summary>One whole value from <paramref name="i"/> on, as written ("n g R" is one).</summary>
    private static string Value(string s, ref int i)
    {
        Skip(s, ref i);
        int from = i;
        End(s, ref i, 0);
        return s[from..i];
    }

    private static void End(string s, ref int i, int depth)
    {
        if (depth > 100 || i >= s.Length) throw Bad("a broken object");
        char c = s[i];
        bool dictionary = c == '<' && i + 1 < s.Length && s[i + 1] == '<';
        if (dictionary || c == '[')
        {
            i += dictionary ? 2 : 1;
            while (true)
            {
                Skip(s, ref i);
                if (i >= s.Length) throw Bad("a broken object");
                if (dictionary && s[i] == '>') { i += 2; return; }
                if (!dictionary && s[i] == ']') { i++; return; }
                End(s, ref i, depth + 1);
            }
        }
        if (c == '(')
        {
            int open = 0;
            for (; i < s.Length; i++)
            {
                if (s[i] == '\\') { i++; continue; }
                if (s[i] == '(') open++;
                else if (s[i] == ')' && --open == 0) { i++; return; }
            }
            throw Bad("a broken string");
        }
        if (c == '<') { while (i < s.Length && s[i] != '>') i++; i++; return; }
        string word = Word(s, ref i);
        if (word.Length == 0) throw Bad("a broken object");
        if (!word.All(char.IsAsciiDigit)) return;
        int after = i;
        if (Word(s, ref i) is { Length: > 0 } g && g.All(char.IsAsciiDigit) && Word(s, ref i) == "R") return;
        i = after;
    }

    private static bool HasString(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '(') return true;
            if (value[i] != '<') continue;
            if (i + 1 < value.Length && value[i + 1] == '<') i++; else return true;
        }
        return false;
    }
}
