using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace FileHub.Core.Pdf;

/// <summary>
/// A new file written from nothing, holding only what is reached from the pages, so whatever isn't reached isn't in it.
/// For redaction (Clean) the catalogue, pages, annotations and resources are cut down to what draws; the search then looks
/// through every object and every unpacked stream of a written file. The input is a file PDFium has just written whole.
/// </summary>
internal static partial class PdfRewrite
{
    /// <summary>A page replaced by a picture of itself: its size in points, the picture's in pixels, and its data.</summary>
    public sealed record Flat(double Width, double Height, int Cols, int Rows, bool Grey, byte[] Data);

    public sealed class Rules
    {
        /// <summary>Redaction: everything that isn't needed to draw the pages is left out.</summary>
        public bool Clean;
        public bool RemoveComments, RemoveAttachments, RemoveDetails;
        public Dictionary<int, Flat> Pictures = new();                    // by page
        public string[] Words = Array.Empty<string>();                   // a link that holds one goes
        /// <summary>A smaller version of a JPEG picture: (data, width, height), or null to leave it. Given the stream, whether
        /// it is greyscale.</summary>
        public Func<byte[], bool, (byte[] Data, int Width, int Height)?>? Shrink;
    }

    // entries that describe a thing rather than draw it: a redacted copy has none of them
    private static readonly HashSet<string> Never = new()
    { "Metadata", "PieceInfo", "Thumb", "StructParent", "StructParents", "StructTreeRoot", "AF", "Alternates", "OPI", "AA", "ActualText", "Alt", "LastModified", "JS" };
    private static readonly string[] PageKeys = { "Type", "MediaBox", "CropBox", "BleedBox", "TrimBox", "ArtBox", "Rotate", "Resources", "Contents", "Group", "UserUnit" };
    private static readonly string[] LinkKeys = { "Type", "Subtype", "Rect", "Border", "BS", "C", "H", "F", "QuadPoints", "A", "Dest" };

    [GeneratedRegex(@"/([^\s\x00/\[\]<>(){}%]*)\s*Do(?![A-Za-z0-9])")] private static partial Regex Drawn();
    [GeneratedRegex(@"/([^\s\x00/\[\]<>(){}%]*)\s*(?:scn|SCN)(?![A-Za-z0-9])")] private static partial Regex Patterned();
    [GeneratedRegex(@"/([^\s\x00/\[\]<>(){}%]*)")] private static partial Regex Named();
    [GeneratedRegex(@"#([0-9A-Fa-f]{2})")] private static partial Regex Escaped();

    private static string Plain(string name) => Escaped().Replace(name, m => ((char)Convert.ToByte(m.Groups[1].Value, 16)).ToString());

    private static List<string> Items(string array)
    {
        var found = new List<string>();
        if (!array.StartsWith('[')) return found;
        for (int i = 1; ;)
        {
            Skip(array, ref i);
            if (i >= array.Length || array[i] == ']') return found;
            found.Add(Value(array, ref i));
        }
    }

    private sealed partial class File_
    {
        public string BodyOf(int number) => Body(number);

        /// <summary>The bytes of the object's stream as stored; null when it isn't a stream.</summary>
        public byte[]? StreamOf(int number)
        {
            if (!Offsets.TryGetValue(number, out var o)) return null;
            int i = o.Offset;
            Word(Text, ref i); Word(Text, ref i); Word(Text, ref i);
            var body = Value(Text, ref i);
            if (!body.StartsWith("<<", StringComparison.Ordinal) || Word(Text, ref i) != "stream") return null;
            if (i < Text.Length && Text[i] == '\r') i++;
            if (i < Text.Length && Text[i] == '\n') i++;
            if (!int.TryParse(Resolve(Parse(body).Get("Length") ?? ""), out int length) || length < 0 || i + (long)length > Text.Length) throw Bad("a broken stream");
            return Encoding.Latin1.GetBytes(Text.Substring(i, length));
        }

        public List<string> Filters(Dict d)
        {
            var value = Resolve(d.Get("Filter") ?? "");
            if (value.Length == 0 || value == "null") return new();
            return value.StartsWith('[') ? Items(value).Select(v => Plain(Resolve(v))).ToList() : new() { Plain(value) };
        }

        /// <summary>A stream's content as text (one byte, one character); null when it can't be unpacked.</summary>
        public string? Unpacked(int number)
        {
            var raw = StreamOf(number);
            if (raw == null) return null;
            var d = Dictionary(number);
            var parms = d.Get("DecodeParms") is { } p ? Resolve(p) : "";
            if (parms.Contains("/Predictor", StringComparison.Ordinal) && d.Get("Subtype") != "/Image") return null;
            return PdfClean.Decode(Filters(d), raw) is { } data ? Encoding.Latin1.GetString(data) : null;
        }
    }

    // ------------------------------------------------------------------ writing

    public static byte[] Copy(byte[] pdf, Rules rules)
    {
        var file = new File_(Encoding.Latin1.GetString(pdf));
        if (file.Trailer.Get("Encrypt") != null) throw new InvalidDataException("This file is protected");
        int rootNumber = Number(file.Trailer.Get("Root")) ?? throw new InvalidDataException("The file has no catalogue");
        var done = new SortedDictionary<int, (string Body, byte[]? Stream)>();
        var queued = new HashSet<int>();
        var queue = new Queue<int>();
        int next = file.Offsets.Keys.Max() + 1;

        string Reach(string value)
        {
            if (Number(value) is not { } n) return value;
            if (!file.Offsets.ContainsKey(n)) return "null";
            if (queued.Add(n)) queue.Enqueue(n);
            return value;
        }
        string Map(string value, int depth = 0)
        {
            if (depth > 100) throw new InvalidDataException("The file is nested too deeply");
            if (value.StartsWith("<<", StringComparison.Ordinal)) return MapDict(Parse(value), depth).ToString();
            if (value.StartsWith('[')) return "[" + string.Join(" ", Items(value).Select(v => Map(v, depth + 1))) + "]";
            return Reach(value);
        }
        Dict MapDict(Dict d, int depth = 0)
        {
            var result = new Dict();
            foreach (var (key, value) in d)
                if (!rules.Clean || !Never.Contains(Plain(key)) && !(rules.RemoveAttachments && key is "FS" or "EF")) result.Add((key, Map(value, depth + 1)));
            return result;
        }

        string? info = rules.Clean && rules.RemoveDetails ? null : file.Trailer.Get("Info");
        if (!rules.Clean) Reach($"{rootNumber} 0 R");
        else
        {
            var catalog = file.Dictionary(rootNumber);
            int treeNumber = Number(catalog.Get("Pages")) ?? throw new InvalidDataException("The file has no page tree");
            var pages = new List<(int Number, Dictionary<string, string> From)>();
            var seen = new HashSet<int>();
            void Walk(int number, Dictionary<string, string> from)
            {
                if (!seen.Add(number)) throw new InvalidDataException("The page tree loops");
                queued.Add(number);
                var node = file.Dictionary(number);
                if (node.Get("Type") != "/Pages" && node.Get("Kids") == null) { pages.Add((number, from)); return; }
                var mine = new Dictionary<string, string>(from);
                foreach (var key in Inherited) if (node.Get(key) is { } v) mine[key] = v;
                done[number] = ("null", null);
                foreach (var kid in Refs(file.Resolve(node.Get("Kids") ?? "[]"))) Walk(kid, mine);
            }
            queued.Add(rootNumber);
            Walk(treeNumber, new());

            for (int i = 0; i < pages.Count; i++)
            {
                var (number, from) = pages[i];
                var page = new Dict();
                if (rules.Pictures.TryGetValue(i, out var flat))
                {
                    int image = next++, content = next++;
                    string w = flat.Width.ToString("0.###", CultureInfo.InvariantCulture), h = flat.Height.ToString("0.###", CultureInfo.InvariantCulture);
                    page.Set("Type", "/Page");
                    page.Set("MediaBox", $"[0 0 {w} {h}]");
                    page.Set("Resources", $"<</XObject <</Im0 {image} 0 R>>>>");
                    page.Set("Contents", $"{content} 0 R");
                    var picture = $"<</Type /XObject /Subtype /Image /Width {flat.Cols} /Height {flat.Rows} /ColorSpace /{(flat.Grey ? "DeviceGray" : "DeviceRGB")} /BitsPerComponent 8 " +
                                  $"/Filter /FlateDecode /DecodeParms <</Predictor 15 /Colors {(flat.Grey ? 1 : 3)} /BitsPerComponent 8 /Columns {flat.Cols}>> /Length {flat.Data.Length}>>";
                    done[image] = (picture, flat.Data);
                    var draw = Encoding.ASCII.GetBytes($"q {w} 0 0 {h} 0 0 cm /Im0 Do Q");
                    done[content] = ($"<</Length {draw.Length}>>", draw);
                }
                else
                {
                    var was = file.Dictionary(number);
                    foreach (var key in Inherited) if (was.Get(key) == null && from.TryGetValue(key, out var inherited)) was.Set(key, inherited);
                    var keep = new Dict();
                    foreach (var key in PageKeys) if (was.Get(key) is { } v) keep.Set(key, v);
                    var streams = was.Get("Contents") is { } c ? (file.Resolve(c).StartsWith('[') ? Refs(file.Resolve(c)) : new List<int> { Number(c) ?? 0 }) : new List<int>();
                    var says = new StringBuilder();
                    foreach (int s in streams.Where(file.Offsets.ContainsKey))
                        says.Append(file.Unpacked(s) ?? throw new InvalidDataException($"Page {i + 1} is packed in a way that can't be checked")).Append('\n');
                    if (keep.Get("Resources") is { } r) keep.Set("Resources", Prune(file, r, says.ToString()).ToString());
                    page = MapDict(keep);
                    var annots = Annots(file, was, rules, Map);
                    if (annots.Count > 0) page.Set("Annots", "[" + string.Join(" ", annots.Select(Reach)) + "]");
                }
                page.Set("Parent", $"{treeNumber} 0 R");
                done[number] = (page.ToString(), null);
            }

            var tree = new Dict();
            tree.Set("Type", "/Pages");
            tree.Set("Kids", "[" + string.Join(" ", pages.Select(p => $"{p.Number} 0 R")) + "]");
            tree.Set("Count", pages.Count.ToString());
            done[treeNumber] = (tree.ToString(), null);

            var root = new Dict();
            root.Set("Type", "/Catalog");
            root.Set("Pages", $"{treeNumber} 0 R");
            // which layers are hidden: without it a viewer would show what the page didn't
            if (catalog.Get("OCProperties") is { } layers) root.Set("OCProperties", Map(layers));
            if (!rules.RemoveAttachments && catalog.Get("Names") is { } names && file.Resolve(names) is var n && n.StartsWith("<<", StringComparison.Ordinal)
                && Parse(n).Get("EmbeddedFiles") is { } files)
                root.Set("Names", $"<</EmbeddedFiles {Map(files)}>>");
            done[rootNumber] = (root.ToString(), null);
        }
        if (info != null) Reach(info);

        while (queue.TryDequeue(out int number))
        {
            if (done.ContainsKey(number)) continue;
            var body = file.BodyOf(number);
            if (!body.StartsWith("<<", StringComparison.Ordinal)) { done[number] = (Map(body), null); continue; }
            var d = Parse(body);
            var stream = file.StreamOf(number);
            string type = file.Resolve(d.Get("Type") ?? ""), subtype = file.Resolve(d.Get("Subtype") ?? "");
            if (rules.Clean)
            {
                if (type is "/Page" or "/Pages" or "/Catalog" or "/StructTreeRoot" or "/StructElem" or "/Metadata" or "/Outlines" or "/Sig" || subtype == "/Widget"
                    || rules.RemoveAttachments && type is "/Filespec" or "/EmbeddedFile") { done[number] = ("null", null); continue; }
                if (d.Get("Resources") is { } r && (stream != null && (subtype == "/Form" || d.Get("PatternType") != null) || subtype == "/Type3"))
                    d.Set("Resources", Prune(file, r, subtype == "/Type3" ? Glyphs(file, d) : file.Unpacked(number) ?? throw new InvalidDataException("Part of a page is packed in a way that can't be checked")).ToString());
            }
            if (stream != null)
            {
                var filters = file.Filters(d);
                if (!rules.Clean && filters.Count == 0 && stream.Length > 100 && subtype != "/XML")
                {
                    var packed = PdfClean.Deflate(stream);
                    if (packed.Length + 20 < stream.Length) { stream = packed; d.Set("Filter", "/FlateDecode"); d.RemoveAll(e => e.Key == "DecodeParms"); }
                }
                if (rules.Shrink != null && subtype == "/Image" && filters is ["/DCTDecode"] && Shrinkable(file, d) is { } grey && rules.Shrink(stream, grey) is { } small)
                {
                    stream = small.Data;
                    d.Set("Width", small.Width.ToString());
                    d.Set("Height", small.Height.ToString());
                }
                d.Set("Length", stream.Length.ToString());
            }
            done[number] = (MapDict(d).ToString(), stream);
        }

        var header = Encoding.Latin1.GetString(pdf, 0, Math.Min(8, pdf.Length));
        var output = new MemoryStream();
        void Write(string text) => output.Write(Encoding.Latin1.GetBytes(text));
        Write((header.StartsWith("%PDF-", StringComparison.Ordinal) ? header : "%PDF-1.7") + "\n%âãÏÓ\n");
        var at = new SortedDictionary<int, (long Offset, int Generation)>();
        foreach (var (number, (body, stream)) in done)
        {
            int generation = file.Offsets.TryGetValue(number, out var was) ? was.Generation : 0;
            at[number] = (output.Length, generation);
            Write($"{number} {generation} obj\n{body}\n");
            if (stream != null) { Write("stream\n"); output.Write(stream); Write("\nendstream\n"); }
            Write("endobj\n");
        }
        long xref = output.Length;
        Write("xref\n0 1\n0000000000 65535 f \n");
        var numbers = at.Keys.ToList();
        for (int i = 0; i < numbers.Count;)
        {
            int j = i + 1;
            while (j < numbers.Count && numbers[j] == numbers[j - 1] + 1) j++;
            Write($"{numbers[i]} {j - i}\n");
            for (; i < j; i++) Write($"{at[numbers[i]].Offset:D10} {at[numbers[i]].Generation:D5} n \n");
        }
        var trailer = new Dict();
        trailer.Set("Size", (numbers[^1] + 1).ToString());
        trailer.Set("Root", $"{rootNumber} 0 R");
        if (info != null) trailer.Set("Info", info);
        Write($"trailer\n{trailer}\nstartxref\n{xref}\n%%EOF\n");
        return output.ToArray();
    }

    /// <summary>A page's annotations in a redacted copy: links (with nothing but where they go), and the comments if asked.</summary>
    private static List<string> Annots(File_ file, Dict page, Rules rules, Func<string, int, string> map)
    {
        var keep = new List<string>();
        if (page.Get("Annots") is not { } list) return keep;
        foreach (var item in Items(file.Resolve(list)))
        {
            if (Number(item) is not { } number || !file.Offsets.ContainsKey(number)) continue;
            var a = file.Dictionary(number, orEmpty: true);
            string subtype = file.Resolve(a.Get("Subtype") ?? "");
            if (subtype != "/Link")
            {
                // a comment is copied whole (its popup and replies point at it)
                if (!(rules.RemoveComments || subtype is "/Widget" or "" || rules.RemoveAttachments && subtype == "/FileAttachment")) keep.Add(item);
                continue;
            }
            var action = a.Get("A") is { } raw ? file.Resolve(raw) : null;
            if (action != null && (!action.StartsWith("<<", StringComparison.Ordinal) || Parse(action).Get("S") is not ("/URI" or "/GoTo"))) a.RemoveAll(e => e.Key == "A");
            else if (action != null)
            {
                var parsed = Parse(action);
                parsed.RemoveAll(e => e.Key == "Next");
                if (parsed.Get("URI") is { } uri && Holds(Text(file.Resolve(uri)), rules.Words)) continue;
                a.Set("A", parsed.ToString());
            }
            // a link is written here, with nothing but where it goes
            var mapped = new Dict();
            foreach (var (key, value) in a) if (LinkKeys.Contains(key)) mapped.Add((key, map(value, 1)));
            keep.Add(mapped.ToString());
        }
        return keep;
    }

    private static string Glyphs(File_ file, Dict font)
    {
        var procs = font.Get("CharProcs") is { } c ? file.Resolve(c) : "";
        if (!procs.StartsWith("<<", StringComparison.Ordinal)) return "";
        return string.Join("\n", Parse(procs).Select(p => Number(p.Value) is { } n ? file.Unpacked(n) ?? "" : ""));
    }

    /// <summary>The resources cut down to the names the content uses. Pictures and form blocks, which hold what was on a
    /// page, must be drawn by it: a list shared between pages otherwise brings every other page's along.</summary>
    private static Dict Prune(File_ file, string resources, string content)
    {
        var value = file.Resolve(resources);
        var result = new Dict();
        if (!value.StartsWith("<<", StringComparison.Ordinal)) return result;
        var all = Parse(value);
        Dict Category(string name) => all.Get(name) is { } v && file.Resolve(v) is var d && d.StartsWith("<<", StringComparison.Ordinal) ? Parse(d) : new Dict();
        static HashSet<string> Uses(Regex how, string text) => how.Matches(text).Select(m => Plain(m.Groups[1].Value)).ToHashSet();
        var text = new StringBuilder(content);
        var looked = new HashSet<int>();
        for (bool grew = true; grew;)
        {
            // a block, pattern or drawn font without a list of its own uses this one
            grew = false;
            string now = text.ToString();
            foreach (var (category, how) in new[] { ("XObject", Drawn()), ("Pattern", Patterned()), ("Font", Named()) })
            {
                var used = Uses(how, now);
                foreach (var (key, v) in Category(category))
                {
                    if (!used.Contains(Plain(key)) || Number(v) is not { } n || !looked.Add(n) || !file.Offsets.ContainsKey(n)) continue;
                    var d = file.Dictionary(n, orEmpty: true);
                    if (d.Get("Resources") != null) continue;
                    string? more = d.Get("Subtype") == "/Type3" ? Glyphs(file, d) : d.Get("Subtype") == "/Form" || d.Get("PatternType") != null ? file.Unpacked(n) : null;
                    if (more is { Length: > 0 }) { text.Append('\n').Append(more); grew = true; }
                }
            }
        }
        string whole = text.ToString();
        var named = Uses(Named(), whole);
        foreach (var (category, entry) in all)
        {
            if (category == "ProcSet") { result.Add((category, file.Resolve(entry))); continue; }
            if (category is not ("XObject" or "Pattern" or "Font" or "Shading" or "ExtGState" or "ColorSpace" or "Properties")) continue;
            var use = category == "XObject" ? Uses(Drawn(), whole) : category == "Pattern" ? Uses(Patterned(), whole) : named;
            var kept = Category(category);
            kept.RemoveAll(e => !use.Contains(Plain(e.Key)));
            if (kept.Count > 0) result.Add((category, kept.ToString()));
        }
        return result;
    }

    /// <summary>Whether a JPEG picture can be re-made without changing anything else about it: true when grey.</summary>
    private static bool? Shrinkable(File_ file, Dict d)
    {
        if (new[] { "SMask", "Mask", "Decode", "ImageMask", "Matte", "DecodeParms", "SMaskInData" }.Any(k => d.Get(k) != null)) return null;
        if (file.Resolve(d.Get("BitsPerComponent") ?? "") != "8") return null;
        var space = file.Resolve(d.Get("ColorSpace") ?? "");
        if (space == "/DeviceRGB") return false;
        if (space == "/DeviceGray") return true;
        var items = Items(space);
        if (items is not ["/ICCBased", var profile] || Number(profile) is not { } n) return null;
        return file.Dictionary(n, orEmpty: true).Get("N") switch { "3" => false, "1" => true, _ => null };
    }

    // ------------------------------------------------------------------ looking for words

    private static bool Holds(string text, IReadOnlyList<string> words) => words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>What a PDF string says: a literal or hex one, UTF-16 when it starts with the mark.</summary>
    private static string Text(string value)
    {
        var bytes = new List<byte>();
        if (value.Length >= 2 && value[0] == '(')
        {
            for (int i = 1; i < value.Length - 1; i++)
            {
                char c = value[i];
                if (c != '\\' || i + 1 >= value.Length - 1) { bytes.Add((byte)c); continue; }
                c = value[++i];
                if (c is >= '0' and <= '7')
                {
                    int code = c - '0';
                    for (int k = 0; k < 2 && i + 1 < value.Length - 1 && value[i + 1] is >= '0' and <= '7'; k++) code = code * 8 + value[++i] - '0';
                    bytes.Add((byte)code);
                }
                else if (c is '\r' or '\n') { if (c == '\r' && value[i + 1] == '\n') i++; }
                else bytes.Add((byte)(c switch { 'n' => '\n', 'r' => '\r', 't' => '\t', 'b' => '\b', 'f' => '\f', _ => c }));
            }
        }
        else if (value.Length >= 2 && value[0] == '<')
        {
            var hex = new string(value.Where(Uri.IsHexDigit).ToArray());
            bytes.AddRange(Convert.FromHexString(hex.Length % 2 == 0 ? hex : hex + "0"));
        }
        else return value;
        var all = bytes.ToArray();
        return all.Length >= 2 && all[0] == 0xFE && all[1] == 0xFF ? Encoding.BigEndianUnicode.GetString(all, 2, all.Length - 2) : Encoding.Latin1.GetString(all);
    }

    /// <summary>Every string written in a piece of PDF (a dictionary, or a page's content).</summary>
    private static IEnumerable<string> Strings(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            int end = i;
            if (c == '(')
            {
                for (int open = 0; end < s.Length; end++)
                {
                    if (s[end] == '\\') end++;
                    else if (s[end] == '(') open++;
                    else if (s[end] == ')' && --open == 0) break;
                }
            }
            else if (c == '<' && i + 1 < s.Length && s[i + 1] == '<') { i++; continue; }
            else if (c == '<')
            {
                end = i + 1;
                while (end < s.Length && (Uri.IsHexDigit(s[end]) || Space(s[end]))) end++;
                if (end >= s.Length || s[end] != '>') continue;
            }
            else continue;
            if (end >= s.Length) yield break;
            yield return Text(s[i..(end + 1)]);
            i = end;
        }
    }

    /// <summary>The words found anywhere in the file: in any object's strings and names, and in any stream unpacked, as
    /// bytes, UTF-8, UTF-16 or the strings of its content joined. Unread: streams that couldn't be unpacked.</summary>
    public static (HashSet<string> Found, int Unread) Find(byte[] pdf, IReadOnlyList<string> words)
    {
        var file = new File_(Encoding.Latin1.GetString(pdf));
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int unread = 0;
        void Look(string text, IReadOnlyList<string> among)
        {
            foreach (var w in among)
                if (!found.Contains(w) && text.Contains(w, StringComparison.OrdinalIgnoreCase)) found.Add(w);
        }
        var longer = words.Where(w => w.Length >= 6).ToArray();   // short ones turn up in any picture's bytes by chance
        foreach (var number in file.Offsets.Keys.ToList())
        {
            var body = file.BodyOf(number);
            Look(Plain(body), words);
            foreach (var s in Strings(body)) Look(s, words);
            var raw = file.StreamOf(number);
            if (raw == null) continue;
            var d = file.Dictionary(number);
            var data = PdfClean.Decode(file.Filters(d), raw);
            if (data == null) { unread++; data = raw; }
            bool picture = d.Get("Subtype") == "/Image" || d.Get("Length1") != null;   // or a font program
            var among = picture ? longer : words;
            var latin = Encoding.Latin1.GetString(data);
            Look(latin, among);
            Look(Encoding.UTF8.GetString(data), among);
            Look(Encoding.BigEndianUnicode.GetString(data), among);
            if (data.Length > 1) Look(Encoding.BigEndianUnicode.GetString(data, 1, data.Length - 1), among);
            if (!picture) Look(string.Concat(Strings(latin)), words);
        }
        foreach (var s in Strings(file.Trailer.ToString())) Look(s, words);
        return (found, unread);
    }
}
