using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using FileHub.Core.Search;
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.Core.Indexing;

/// <summary>Which files the content index reads, and what it reads out of them: text, web pages, Office documents, PDFs and archives' file names.</summary>
public sealed partial class ContentIndexer
{
    // ------------------------------------------------------------------ which files

    /// <summary>No: leave it alone. Listed: its type is on the user's list. Sniffed: an unknown type, read if it looks like
    /// text (and only outside <see cref="InSkippedPlace"/> folders).</summary>
    internal enum Reading { No, Listed, Sniffed }

    // never sniffed: the types FileHub reads by default (one the user took off the list stays off) and known binary ones
    private static readonly HashSet<string> NeverSniffed = new(new IndexSettings().ContentExtensions
        .Concat(new[] { "picture", "video", "audio", "archive", "executable", "font" }.SelectMany(g => FileTypes.Groups[g]))
        .Concat(("doc xls ppt docm xlsm pptm odt ods odp epub mobi one pages numbers key xps oxps vsdx pub msg pst ost " +
                 "db db3 sqlite sqlite3 mdb accdb dbf mdf ldf sdf edb fhdb idx pak bin dat cache tmp bak etl evtx dmp mdmp " +
                 "vhd vhdx avhdx vmdk vdi qcow2 vmem vmrs img dmg esd swm ffu " +
                 "dll sys ocx cpl drv efi mui cat msu msp mst so dylib lib obj o a pdb ilk pch class jar war pyc pyd node wasm nupkg whl vsix crx xpi apk ipa " +
                 "ai indd blend fbx glb stl 3ds max psb xcf kra lrcat pfx p12 cer crt der gpg pgp kdbx torrent parquet npy npz pkl h5 onnx gguf safetensors ckpt pt").Split(' ')),
        StringComparer.OrdinalIgnoreCase);

    private const FileAttributes OnlineOnly = FileAttributes.Offline | (FileAttributes)0x400000;   // 0x400000: recall on data access

    private static bool IsArchive(ReadOnlySpan<char> ext) => ext.Equals("zip", StringComparison.OrdinalIgnoreCase) || ext.Equals("cbz", StringComparison.OrdinalIgnoreCase)
        || ext.Equals("7z", StringComparison.OrdinalIgnoreCase) || ext.Equals("rar", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The one answer to "do we read this file's contents?", for the full pass and for live changes. Cheap (nothing is
    /// allocated): the full pass asks it millions of times. The size limit is on the text read, not on the file.
    /// </summary>
    internal static Reading WhatToRead(HashSet<string> listed, ReadOnlySpan<char> ext, long size, FileAttributes attributes, long maxBytes)
    {
        bool isListed = listed.GetAlternateLookup<ReadOnlySpan<char>>().Contains(ext);
        if (!isListed && (size == 0 || NeverSniffed.GetAlternateLookup<ReadOnlySpan<char>>().Contains(ext))) return Reading.No;
        // a cloud file that isn't on this PC would be downloaded: not for a big one, an archive or an unknown type
        if ((attributes & OnlineOnly) != 0 && (!isListed || size > maxBytes || IsArchive(ext))) return Reading.No;
        if (size > maxBytes && size > Pdfium.MaxFile && ext.Equals("pdf", StringComparison.OrdinalIgnoreCase)) return Reading.No;
        return isListed ? Reading.Listed : Reading.Sniffed;
    }

    /// <summary>Windows, program and code-library folders and app data (.git too): unknown types aren't read there. The same
    /// rule as thumbnails made ahead of time.</summary>
    internal static bool InSkippedPlace(string path) => SearchEngine.PlaceTier(path) >= 2;

    // ------------------------------------------------------------------ extraction

    private static readonly Regex TagStrip = new("<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex WsCollapse = new(@"[ \t\r\f\v]+", RegexOptions.Compiled);

    private const int MaxText = 2_000_000;   // characters kept per file

    /// <summary>
    /// The file's text for the content index; null when a later pass should try again (in use, gone, or PDFium / 7-Zip
    /// isn't installed yet). <paramref name="ext"/> "" = an unknown type, read only if it looks like text.
    /// </summary>
    public static string? ExtractText(string path, string ext, long maxBytes)
    {
        int cap = (int)Math.Min(maxBytes, MaxText);
        try
        {
            switch (ext.ToLowerInvariant())
            {
                case "docx": return OfficeText(path, DocxPart(), cap);
                case "xlsx": return OfficeText(path, XlsxPart(), cap);
                case "pptx": return OfficeText(path, PptxPart(), cap);
                case "pdf": return Pdfium.Text(path, maxBytes) is { } pdf ? Clean(pdf) : null;
                case "zip": case "cbz": return ZipNames(path, cap);
                case "7z": case "rar": return Library.SevenZip.MainPath is { } exe && Library.SevenZip.Installed ? SevenZipNames(exe, path, cap, 30_000) : null;
                case "html": case "htm": return Clean(TagStrip.Replace(ReadText(path, maxBytes), " "));
                case "": return Clean(ReadText(path, maxBytes, sniff: true));
                default: return Clean(ReadText(path, maxBytes));
            }
        }
        // gone since the scan, or held open by another program (an .xlsx open in Excel): store nothing, so a later pass reads it
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException
            || ex is IOException { HResult: unchecked((int)0x80070020) or unchecked((int)0x80070021) }) { return null; }
        catch (UnauthorizedAccessException) when (ext.Length == 0) { return string.Empty; }   // many system files: not worth a warning each
        catch (Exception ex) { Log.Warn("Extract failed for " + path + ": " + ex.Message); return string.Empty; }
    }

    /// <summary>Opened so other programs can still save, rename or delete the file meanwhile.</summary>
    private static FileStream Shared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);

    /// <summary>Held by another program, gone, or a cloud file that isn't on this PC: having no details now means nothing.</summary>
    private static bool NotReadableNow(string path)
    {
        try { if ((File.GetAttributes(path) & OnlineOnly) != 0) return true; using var f = Shared(path); return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>The first <paramref name="maxBytes"/> of a text file ("" when it isn't text); never reads more than that.</summary>
    internal static string ReadText(string path, long maxBytes, bool sniff = false)
    {
        using var fs = Shared(path);
        long length = fs.Length;
        var head = new byte[Math.Min(8192, length)];
        int n = fs.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        if (!LooksLikeText(head.AsSpan(0, n), sniff)) return string.Empty;
        var data = new byte[Math.Min(Math.Min(length, maxBytes), 256L << 20)];
        int have = Math.Min(n, data.Length);
        head.AsSpan(0, have).CopyTo(data);
        have += fs.ReadAtLeast(data.AsSpan(have), data.Length - have, throwOnEndOfStream: false);
        using var reader = new StreamReader(new MemoryStream(data, 0, have), Encoding.UTF8, true);
        string text = reader.ReadToEnd();
        // cut in the middle of a character: the decoder leaves a replacement mark there
        return have < length ? text.TrimEnd('\uFFFD') : text;
    }

    /// <summary>No NUL bytes (except UTF-16/32 with its mark); an unknown type must also have next to no control bytes.</summary>
    internal static bool LooksLikeText(ReadOnlySpan<byte> head, bool strict)
    {
        if (head.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || head.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return true;
        if (head.Contains((byte)0)) return false;
        if (!strict) return true;
        int controls = 0;
        foreach (byte b in head) if (b < 32 && b is not (9 or 10 or 11 or 12 or 13 or 27)) controls++;
        return controls <= head.Length / 100;
    }

    [GeneratedRegex(@"^word/(document|header\d*|footer\d*|footnotes|endnotes|comments)\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex DocxPart();
    [GeneratedRegex(@"^xl/(workbook|sharedStrings|comments\d*|comments/[^/]+|threadedComments/[^/]+|worksheets/[^/]+)\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex XlsxPart();
    [GeneratedRegex(@"^ppt/(slides/slide\d+|notesSlides/notesSlide\d+|comments/[^/]+)\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex PptxPart();

    // zip bombs: no more than this is unpacked from one part, or (by their declared sizes) from one document
    private const long MaxPartChars = 64 << 20, MaxDocumentBytes = 256 << 20;

    private static string OfficeText(string path, Regex parts, int cap)
    {
        using var zip = new ZipArchive(Shared(path));
        var sb = new StringBuilder();
        long unpacked = 0;
        // a workbook's sheets (mostly numbers) last, so names, shared strings and comments are in before the cap
        foreach (var entry in zip.Entries.Where(e => parts.IsMatch(e.FullName)).OrderBy(e => e.FullName.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase)))
        {
            if (sb.Length >= cap || (unpacked += entry.Length) > MaxDocumentBytes) break;
            bool sheet = entry.FullName.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase);
            try
            {
                using var s = entry.Open();
                XmlText(s, sb, cap, inlineOnly: sheet, sheetNames: entry.FullName.Equals("xl/workbook.xml", StringComparison.OrdinalIgnoreCase));
            }
            catch (XmlException) { }   // a damaged or oversized part: what was read of it stays
            sb.Append('\n');
        }
        return Clean(sb.Length > cap ? sb.ToString(0, cap) : sb.ToString());
    }

    /// <summary>Appends a part's text until <paramref name="sb"/> holds <paramref name="cap"/> characters. A word is often split
    /// over several formatting runs, so what is in "t" elements joins with nothing between; paragraphs, breaks, tabs, cells,
    /// string items and comments separate words, and so does any other element's text.
    /// <paramref name="inlineOnly"/>: a worksheet, where only inline strings are words (the rest is numbers and indexes).
    /// <paramref name="sheetNames"/>: the workbook, where only the sheets' names are.</summary>
    private static void XmlText(Stream s, StringBuilder sb, int cap, bool inlineOnly, bool sheetNames)
    {
        // whitespace is kept for a run that is only a space (PowerPoint doesn't mark those)
        using var reader = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, MaxCharactersInDocument = MaxPartChars });
        var chunk = new char[4096];
        bool inline = false, run = false;
        void Break() { if (sb.Length > 0 && sb[^1] != '\n') sb.Append('\n'); }
        static bool Separates(string name) => name is "p" or "br" or "cr" or "tab" or "tc" or "si" or "is" or "comment" or "threadedComment" or "rPh";
        while (sb.Length < cap && reader.Read())
        {
            bool wanted = !sheetNames && (!inlineOnly || inline);
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    run = reader.LocalName == "t" && !reader.IsEmptyElement;
                    if (reader.LocalName == "is" && !reader.IsEmptyElement) inline = true;
                    if (Separates(reader.LocalName)) Break();
                    if (sheetNames && reader.LocalName == "sheet" && reader.GetAttribute("name") is { } name) { sb.Append(name); Break(); }
                    break;
                case XmlNodeType.EndElement:
                    run = false;
                    if (reader.LocalName == "is") inline = false;
                    if (Separates(reader.LocalName)) Break();
                    break;
                case XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace when run && wanted:
                    sb.Append(reader.Value);
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA when wanted:
                    if (!run) Break();
                    // in pieces: one enormous text node is never held whole
                    for (int n; sb.Length < cap && (n = reader.ReadValueChunk(chunk, 0, chunk.Length)) > 0;) sb.Append(chunk, 0, n);
                    if (!run) Break();
                    break;
            }
        }
    }

    /// <summary>The names of what a zip holds, from its directory alone (nothing is unpacked).</summary>
    private static string ZipNames(string path, int cap)
    {
        using var zip = new ZipArchive(Shared(path));
        var sb = new StringBuilder();
        foreach (var e in zip.Entries)
        {
            if (sb.Length >= cap) break;
            sb.Append(e.FullName).Append('\n');
        }
        return Clean(sb.ToString());
    }

    /// <summary>The names in a 7z or rar, listed by the library's 7z.exe with no window; "" when it can't (password,
    /// damage) or takes longer than <paramref name="timeoutMs"/>, when it is killed.</summary>
    private static string SevenZipNames(string exe, string path, int cap, int timeoutMs)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "l", "-slt", "-ba", "-sccUTF-8", "-p-", "--", path }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();   // a password prompt reads nothing and fails instead of waiting
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }   // already over
        p.BeginErrorReadLine();
        bool late = false;
        using var deadline = new Timer(_ => { late = true; try { p.Kill(); } catch { } }, null, timeoutMs, Timeout.Infinite);
        var sb = new StringBuilder();
        while (sb.Length < cap && p.StandardOutput.ReadLine() is { } line)
            if (line.StartsWith("Path = ")) sb.Append(line, 7, line.Length - 7).Append('\n');
        if (sb.Length >= cap) { try { p.Kill(); } catch { } return Clean(sb.ToString()); }
        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return string.Empty; }
        return late || p.ExitCode > 1 ? string.Empty : Clean(sb.ToString());
    }

    private static string Clean(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        text = WsCollapse.Replace(text, " ");
        if (text.Length <= MaxText) return text;
        return text[..(char.IsHighSurrogate(text[MaxText - 1]) ? MaxText - 1 : MaxText)];
    }
}
