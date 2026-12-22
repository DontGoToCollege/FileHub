namespace FileHub.Core.Pdf;

/// <summary>The page manager as plain logic: what a page of the new file is made from, moving several at once, and how a
/// split is read.</summary>
public sealed record PdfPagePicture(byte[] Data, int RawWidth, int RawHeight, double Width, double Height);

/// <summary>One page of the file being put together. Source: which input file (0 the one opened), or -1 for a blank or
/// picture page of W × H points. Page: its number there. Turn: quarter turns clockwise added to what it has.</summary>
public sealed record PdfPageItem(int Source, int Page, int Turn = 0, float W = 612, float H = 792, PdfPagePicture? Picture = null);

public static class PdfPages
{
    /// <summary>The picked places taken out and put back together, in their own order, before what was at
    /// <paramref name="at"/> (0 … Count).</summary>
    public static List<T> Move<T>(IReadOnlyList<T> list, IReadOnlyCollection<int> picked, int at)
    {
        var take = picked.ToHashSet();
        at = Math.Clamp(at, 0, list.Count);
        var result = new List<T>(list.Count);
        for (int i = 0; i < at; i++) if (!take.Contains(i)) result.Add(list[i]);
        for (int i = 0; i < list.Count; i++) if (take.Contains(i)) result.Add(list[i]);
        for (int i = at; i < list.Count; i++) if (!take.Contains(i)) result.Add(list[i]);
        return result;
    }

    /// <summary>"2" is a file every two pages; "1-3, 4-8" (or "1; 2-") a file for each part. Null when it can't be read,
    /// or would only make the whole file again.</summary>
    public static List<int[]>? Split(string text, int count)
    {
        text = text.Trim();
        if (int.TryParse(text, out int every))
            return every >= 1 && every < count
                ? Enumerable.Range(0, (count + every - 1) / every).Select(f => Enumerable.Range(f * every, Math.Min(every, count - f * every)).ToArray()).ToList()
                : null;
        var parts = new List<int[]>();
        foreach (var part in text.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (PdfPrint.ParsePages(part, count) is not { Length: > 0 } pages) return null;
            parts.Add(pages);
        }
        return parts.Count > 0 ? parts : null;
    }
}
