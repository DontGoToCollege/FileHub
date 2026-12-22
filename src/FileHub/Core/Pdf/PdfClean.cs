using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Windows;

namespace FileHub.Core.Pdf;

/// <summary>An area to redact: points of the page as the file shows it.</summary>
public sealed record PdfRedaction(int Page, Rect Area);

/// <summary>A cleaned copy to make: with areas, a redacted one (and what to leave out of it); without, a smaller one.</summary>
public sealed record PdfCleanRequest(IReadOnlyList<PdfRedaction> Areas)
{
    public bool RemoveComments { get; init; } = true;
    public bool RemoveAttachments { get; init; } = true;
    public bool RemoveDetails { get; init; } = true;
    public bool ShrinkPictures { get; init; }
}

/// <summary>Bytes is null when it wasn't made (Error says why, or it's "" and there was nothing to gain). Searched: the
/// redacted words looked for in the new file; Left: the ones still in it, and where.</summary>
public sealed record PdfCleanResult(byte[]? Bytes, string[] Searched, string[] Left, string[] Notes, string Error);

/// <summary>Redaction and size reduction as plain logic: which words to look for afterwards, and undoing the stream
/// filters a text could hide behind.</summary>
internal static partial class PdfClean
{
    private const int MaxTerms = 500;
    private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
    { "the", "and", "for", "are", "was", "not", "but", "you", "all", "any", "can", "has", "had", "her", "his", "its", "our", "out", "who", "with", "this", "that", "from", "have",
      "see", "use", "may", "will", "one", "two", "your", "they", "their", "them", "which", "when", "then", "than", "been", "were", "other", "also", "such", "only", "into", "each", "must", "does" };

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    public static string OneLine(string s) => Spaces().Replace(s, " ").Trim();

    /// <summary>What to look for, from the text that was under the boxes: each run whole, and each of its words.</summary>
    public static string[] Terms(IEnumerable<string> runs)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var run in runs.Select(OneLine))
        {
            if (found.Count >= MaxTerms) break;
            if (run.Length >= 3 && run.Contains(' ')) found.Add(run);
            foreach (var word in run.Split(' '))
            {
                var w = word.Trim('.', ',', ';', ':', '!', '?', '"', '\'', '(', ')', '[', ']', '-', '–', '—', '“', '”', '‘', '’');
                if (w.Length >= 3 && !Common.Contains(w)) found.Add(w);
            }
        }
        // the ones most likely to matter first: whole runs, then anything with a number in it, then long words
        return found.OrderByDescending(t => t.Contains(' ')).ThenByDescending(t => t.Any(char.IsDigit)).ThenByDescending(t => t.Length).ToArray();
    }

    /// <summary>A stream's bytes with its filters undone; null for one that can't be. Picture filters are left as they are.</summary>
    public static byte[]? Decode(IReadOnlyList<string> filters, byte[] data)
    {
        try
        {
            foreach (var f in filters)
            {
                switch (f)
                {
                    case "/FlateDecode" or "/Fl":
                    {
                        var all = new MemoryStream();
                        using (var z = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress))
                        {
                            var block = new byte[1 << 16];
                            for (int got; (got = z.Read(block)) > 0;)
                            {
                                all.Write(block, 0, got);
                                if (all.Length > 1L << 29) return null;   // a bomb
                            }
                        }
                        data = all.ToArray();
                        break;
                    }
                    case "/ASCIIHexDecode" or "/AHx":
                    {
                        var hex = new string(data.TakeWhile(b => b != '>').Select(b => (char)b).Where(c => !char.IsWhiteSpace(c)).ToArray());
                        data = Convert.FromHexString(hex.Length % 2 == 0 ? hex : hex + "0");
                        break;
                    }
                    case "/ASCII85Decode" or "/A85": data = Ascii85(data); break;
                    case "/DCTDecode" or "/DCT" or "/JPXDecode" or "/CCITTFaxDecode" or "/CCF" or "/JBIG2Decode": return data;
                    default: return null;
                }
            }
            return data;
        }
        catch (Exception e) when (e is InvalidDataException or FormatException) { return null; }
    }

    private static byte[] Ascii85(byte[] data)
    {
        var o = new MemoryStream();
        uint value = 0;
        int n = 0;
        foreach (byte b in data)
        {
            if (b == '~') break;
            if (b == 'z' && n == 0) { o.Write(new byte[4]); continue; }
            if (b is <= 32) continue;
            if (b is < (byte)'!' or > (byte)'u') throw new FormatException("not ASCII85");
            value = unchecked(value * 85 + (uint)(b - '!'));
            if (++n < 5) continue;
            for (int s = 24; s >= 0; s -= 8) o.WriteByte((byte)(value >> s));
            value = 0; n = 0;
        }
        if (n > 1)
        {
            for (int i = n; i < 5; i++) value = unchecked(value * 85 + 84);
            for (int i = 0; i < n - 1; i++) o.WriteByte((byte)(value >> (24 - 8 * i)));
        }
        return o.ToArray();
    }

    public static byte[] Deflate(byte[] data)
    {
        var o = new MemoryStream();
        using (var z = new ZLibStream(o, CompressionLevel.SmallestSize, true)) z.Write(data);
        return o.ToArray();
    }

    /// <summary>A rendered page (BGRA) as the picture that replaces it: grey when nothing has colour, each row kept as the
    /// difference from the one above (the PNG "Up" predictor), deflated.</summary>
    public static unsafe (byte[] Data, bool Grey) PagePicture(byte* bgra, int width, int height)
    {
        bool grey = true;
        for (long i = 0, n = (long)width * height * 4; i < n && grey; i += 4) grey = bgra[i] == bgra[i + 1] && bgra[i] == bgra[i + 2];
        int colors = grey ? 1 : 3, row = width * colors;
        var o = new MemoryStream();
        using (var z = new ZLibStream(o, CompressionLevel.Optimal, true))
        {
            var above = new byte[row];
            var line = new byte[row];
            var coded = new byte[row + 1];
            coded[0] = 2;   // Up
            for (int y = 0; y < height; y++)
            {
                byte* p = bgra + (long)y * width * 4;
                for (int x = 0, at = 0; x < width; x++, p += 4)
                {
                    if (grey) line[at++] = p[0];
                    else { line[at++] = p[2]; line[at++] = p[1]; line[at++] = p[0]; }
                }
                for (int i = 0; i < row; i++) coded[i + 1] = (byte)(line[i] - above[i]);
                z.Write(coded);
                (above, line) = (line, above);
            }
        }
        return (o.ToArray(), grey);
    }
}
