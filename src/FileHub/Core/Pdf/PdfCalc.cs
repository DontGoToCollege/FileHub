using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FileHub.Core.Pdf;

/// <summary>The form scripts FileHub runs itself (totals, number formats) as plain logic. A field's number format (AFNumber_Format). Separators: 0 "1,234.56", 1 "1234.56", 2 "1.234,56", 3 "1234,56".
/// Negatives: 0 minus, 1 red (shown as minus), 2 and 3 in brackets.</summary>
public sealed record PdfNumberFormat(int Decimals, int Separators, int Negative, string Currency, bool Before);

/// <summary>A total field (AFSimple_Calculate): SUM, PRD, AVG, MIN or MAX over the named fields.</summary>
public sealed record PdfSum(string Kind, string[] Fields);

/// <summary>
/// The standard Acrobat form scripts FileHub does itself, since its PDFium runs no JavaScript: totals and number formats.
/// Only a script that is exactly one of these calls counts; anything else is "a script FileHub doesn't run".
/// </summary>
public static partial class PdfCalc
{
    [GeneratedRegex(@"^\s*AFSimple_Calculate\s*\(\s*""(SUM|PRD|AVG|MIN|MAX)""\s*,\s*(?:(?:new\s+Array\s*\(|\[)\s*((?:""(?:[^""\\]|\\.)*""\s*,?\s*)*)[\)\]]|""((?:[^""\\]|\\.)*)"")\s*\)\s*;?\s*$")]
    private static partial Regex SumCall();
    [GeneratedRegex(@"""((?:[^""\\]|\\.)*)""")]
    private static partial Regex Quoted();
    [GeneratedRegex(@"^\s*AFNumber_Format\s*\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*,\s*\d+\s*,\s*""((?:[^""\\]|\\.)*)""\s*,\s*(true|false)\s*\)\s*;?\s*$")]
    private static partial Regex FormatCall();
    [GeneratedRegex(@"^\s*AFNumber_Keystroke\s*\([^;{}]*\)\s*;?\s*$")]
    private static partial Regex KeystrokeCall();

    public static PdfSum? Sum(string script)
    {
        var m = SumCall().Match(script);
        if (!m.Success) return null;
        var names = m.Groups[3].Success ? Unescape(m.Groups[3].Value).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            : Quoted().Matches(m.Groups[2].Value).Select(q => Unescape(q.Groups[1].Value)).ToArray();
        return new(m.Groups[1].Value, names);
    }

    public static PdfNumberFormat? NumberFormat(string script)
    {
        var m = FormatCall().Match(script);
        if (!m.Success || !int.TryParse(m.Groups[1].Value, out int decimals) || decimals > 10) return null;
        return new(decimals, int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) & 3, int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) & 3,
            Unescape(m.Groups[4].Value), m.Groups[5].Value == "true");
    }

    public static bool IsNumberKeystroke(string script) => KeystrokeCall().IsMatch(script);

    private static string Unescape(string s)
    {
        if (!s.Contains('\\')) return s;
        var text = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\' || i + 1 >= s.Length) { text.Append(s[i]); continue; }
            if (s[++i] == 'u' && i + 4 < s.Length && int.TryParse(s.AsSpan(i + 1, 4), NumberStyles.HexNumber, null, out int code)) { text.Append((char)code); i += 4; }
            else text.Append(s[i]);
        }
        return text.ToString();
    }

    /// <summary>What someone typed (or a field holds) as a number. <paramref name="format"/> says which character is the
    /// decimal point; without one, commas in groups of three are thousands, else a comma is the point.</summary>
    public static decimal? Parse(string text, PdfNumberFormat? format = null)
    {
        string s = text.Trim();
        if (format is { Currency.Length: > 0 }) s = s.Replace(format.Currency.Trim(), "");
        s = s.Replace("$", "").Replace("€", "").Replace("£", "").Replace("%", "").Replace(" ", "").Replace("\u00A0", "");
        bool negative = s.Length > 2 && s[0] == '(' && s[^1] == ')';
        if (negative) s = s[1..^1];
        if (s.Length == 0) return null;
        if (format != null) s = format.Separators >= 2 ? s.Replace(".", "").Replace(',', '.') : s.Replace(",", "");
        else if (Regex.IsMatch(s, @"^-?\d{1,3}(,\d{3})+(\.\d*)?$")) s = s.Replace(",", "");
        else if (!s.Contains('.')) s = s.Replace(',', '.');
        if (!decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)) return null;
        return negative ? -value : value;
    }

    /// <summary>The number as a field keeps it: plain, with a point.</summary>
    public static string Raw(decimal value) => value.ToString("0.############################", CultureInfo.InvariantCulture);

    public static string Format(decimal value, PdfNumberFormat f)
    {
        decimal rounded = Math.Round(value, f.Decimals, MidpointRounding.AwayFromZero);
        var numbers = (NumberFormatInfo)NumberFormatInfo.InvariantInfo.Clone();
        numbers.NumberDecimalSeparator = f.Separators >= 2 ? "," : ".";
        numbers.NumberGroupSeparator = f.Separators == 0 ? "," : f.Separators == 2 ? "." : "";
        string text = Math.Abs(rounded).ToString("N" + f.Decimals, numbers);
        text = f.Before ? f.Currency + text : text + f.Currency;
        return rounded >= 0 ? text : f.Negative >= 2 ? "(" + text + ")" : "-" + text;
    }

    /// <summary>The total of the values (an empty one counts as 0, as in Acrobat); null when every one is empty.</summary>
    public static decimal? Calculate(string kind, IReadOnlyList<string> values)
    {
        if (values.All(string.IsNullOrWhiteSpace)) return null;
        var numbers = values.Select(v => Parse(v) ?? 0).ToList();
        try
        {
            return kind switch
            {
                "SUM" => numbers.Sum(),
                "PRD" => numbers.Aggregate(1m, (a, b) => a * b),
                "AVG" => Math.Round(numbers.Sum() / numbers.Count, 10),
                "MIN" => numbers.Min(),
                _ => numbers.Max(),
            };
        }
        catch (OverflowException) { return null; }
    }

    /// <summary>Whether a field name is one a total names: itself, or a child of it ("row" takes "row.0").</summary>
    public static bool Names(string named, string field) => field == named || field.Length > named.Length && field[named.Length] == '.' && field.StartsWith(named, StringComparison.Ordinal);
}
