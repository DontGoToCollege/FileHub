using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using FileHub.Core.Settings;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>
/// FileHub's own copies of the decoders it needs, so every file type gets a thumbnail without anything installed in Windows
/// (Windows' thumbnailer can't do MPEG-2 without a Store extension, or PDFs without Acrobat). They live in
/// <c>FileHub-Library</c> beside the exe (FILEHUB_LIBRARY overrides it), one folder per piece, each downloaded from its
/// project's GitHub releases and checked against the SHA-256 GitHub publishes for it. Hub → Dependencies shows them.
/// </summary>
public static class Library
{
    public sealed record Piece(string Id, string Name, string UsedFor, string Repo, Regex Asset, string[] Keep, string Main)
    {
        public string Folder => Path.Combine(Dir, Id);
        /// <summary>The file FileHub runs or loads, when this piece is in the library.</summary>
        public string? MainPath => File.Exists(Path.Combine(Folder, Main)) ? Path.Combine(Folder, Main) : null;
        public bool Installed => MainPath != null;
        /// <summary>The release file it came from, e.g. "ffmpeg-n9.1-latest-win64-lgpl-shared-9.1.zip".</summary>
        public string? Version => File.Exists(Path.Combine(Folder, "version.txt")) ? File.ReadAllText(Path.Combine(Folder, "version.txt")).Trim() : null;
        /// <summary>Windows' own copies of these are put beside it (runtime DLLs Microsoft allows app-local).</summary>
        public string[] FromSystem { get; init; } = Array.Empty<string>();
        /// <summary>Run on the unpacked folder before it replaces the old one: null = passed, else why not.</summary>
        public Func<string, string?>? SelfTest { get; init; }
    }

    public static string Dir { get; } = Environment.GetEnvironmentVariable("FILEHUB_LIBRARY") is { Length: > 0 } o ? o : Path.Combine(AppContext.BaseDirectory, "FileHub-Library");

    public static readonly Piece FFmpeg = new("ffmpeg", "FFmpeg", "Thumbnails of every video (MPEG-2 DVD rips, HEVC, AV1…) and of pictures Windows can't open (HEIC, AVIF…)",
        "BtbN/FFmpeg-Builds", new(@"^ffmpeg-n(\d+)\.(\d+)-latest-win64-lgpl-shared-\1\.\2\.zip$"),
        new[] { "ffmpeg.exe", "ffprobe.exe", ".dll" }, "ffmpeg.exe");

    public static readonly Piece Pdfium = new("pdfium", "PDFium", "Thumbnails of PDFs (the first page), without Acrobat or another PDF reader installed",
        "bblanchon/pdfium-binaries", new(@"^pdfium-win-x64\.tgz$"), new[] { "pdfium.dll" }, "pdfium.dll");

    public static readonly Piece SevenZip = new("7zip", "7-Zip", "Opening .7z, .rar, .tar, .iso and .cab files like folders in FileHub Explorer",
        "ip7z/7zip", new(@"^7z(\d+)-x64\.msi$"), new[] { "7z.exe", "7z.dll" }, "7z.exe");

    // mpv's own stable msvc build: LuaJIT (uosc), libplacebo/D3D11 (HDR), libass; it needs the VC++ runtime (media viewer plan, section 5)
    public static readonly Piece Mpv = new("mpv", "mpv", "Playing videos and animated pictures in FileHub's viewer, with subtitles, audio tracks and HDR",
        "mpv-player/mpv", new(@"^mpv-v(\d+)\.(\d+)\.(\d+)-x86_64-pc-windows-msvc\.zip$"), new[] { "mpv.exe", ".dll" }, "mpv.exe")
    {
        FromSystem = new[] { "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll" },
        SelfTest = Shell.Mpv.SelfTest,
    };

    public static readonly Piece[] All = { FFmpeg, Pdfium, SevenZip, Mpv };

    /// <summary>Raised (on any thread) when a piece is added, removed or its download moves on.</summary>
    public static event Action? Changed;

    /// <summary>Per piece while it downloads: "Downloading 45%"; gone when done.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Busy = new();

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(15) };
    static Library() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("FileHub");

    /// <summary>Gets every missing piece (startup, when "Get missing ones by themselves" is on). Errors are logged.</summary>
    public static async Task GetMissingAsync()
    {
        foreach (var p in All.Where(p => !p.Installed)) await GetAsync(p);
    }

    /// <summary>Downloads the newest release of <paramref name="p"/>, checks it, and swaps it in; true when it worked.</summary>
    public static async Task<bool> GetAsync(Piece p)
    {
        if (!Busy.TryAdd(p.Id, "Looking for the newest version…")) return false;
        Changed?.Invoke();
        string temp = Path.Combine(Dir, p.Id + ".download"), staging = Path.Combine(Dir, p.Id + ".new");
        try
        {
            Directory.CreateDirectory(Dir);
            // newest release first; an older one when the newest lacks the file (BtbN rebuilds its release daily, uploading for a while)
            using var doc = JsonDocument.Parse(await Http.GetStringAsync($"https://api.github.com/repos/{p.Repo}/releases?per_page=5"));
            var asset = doc.RootElement.EnumerateArray()
                .Where(r => !r.GetProperty("prerelease").GetBoolean() && !r.GetProperty("draft").GetBoolean())
                // the highest version among the files the pattern matches (FFmpeg's release carries several)
                .Select(r => r.GetProperty("assets").EnumerateArray()
                    .Select(a => (a, m: p.Asset.Match(a.GetProperty("name").GetString() ?? "")))
                    .Where(x => x.m.Success)
                    .OrderByDescending(x => x.m.Groups.Count > 1 && int.TryParse(x.m.Groups[1].Value, out int v) ? v : 0)
                    .ThenByDescending(x => x.m.Groups.Count > 2 && int.TryParse(x.m.Groups[2].Value, out int v) ? v : 0)
                    .Select(x => x.a).FirstOrDefault())
                .FirstOrDefault(a => a.ValueKind != JsonValueKind.Undefined);
            if (asset.ValueKind == JsonValueKind.Undefined) throw new InvalidOperationException($"no file matching {p.Asset} in {p.Repo}'s 5 newest releases");
            string name = asset.GetProperty("name").GetString()!, url = asset.GetProperty("browser_download_url").GetString()!;
            // never install what can't be checked
            string digest = asset.TryGetProperty("digest", out var d) && d.GetString() is { } s && s.StartsWith("sha256:") ? s[7..] : throw new InvalidOperationException("GitHub gave no SHA-256 for " + name);

            using (var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? 0, got = 0;
                await using var from = await resp.Content.ReadAsStreamAsync();
                await using var to = File.Create(temp);
                var buf = new byte[1 << 20]; int n, shown = -1;
                while ((n = await from.ReadAsync(buf)) > 0)
                {
                    await to.WriteAsync(buf.AsMemory(0, n)); got += n;
                    int pct = total > 0 ? (int)(got * 100 / total) : 0;
                    if (pct != shown) { shown = pct; Busy[p.Id] = $"Downloading {pct}% of {total / 1048576.0:F0} MB"; Changed?.Invoke(); }
                }
            }
            Busy[p.Id] = "Checking…"; Changed?.Invoke();
            string hash;
            await using (var f = File.OpenRead(temp)) hash = Convert.ToHexString(await SHA256.HashDataAsync(f));
            if (!hash.Equals(digest, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"{name} didn't match GitHub's SHA-256: not installed");

            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            Directory.CreateDirectory(staging);
            Extract(temp, name, staging, p.Keep);
            File.WriteAllText(Path.Combine(staging, "version.txt"), name);
            if (!File.Exists(Path.Combine(staging, p.Main))) throw new InvalidOperationException($"{name} has no {p.Main}");
            foreach (var dll in p.FromSystem)
                if (File.Exists(Path.Combine(Environment.SystemDirectory, dll))) File.Copy(Path.Combine(Environment.SystemDirectory, dll), Path.Combine(staging, dll), true);
            // a new build that fails its self-test never replaces the one that works
            if (p.SelfTest != null)
            {
                Busy[p.Id] = "Testing…"; Changed?.Invoke();
                if (p.SelfTest(staging) is { } why) throw new InvalidOperationException($"{name} failed its self-test, kept the copy you had: {why}");
            }
            // swap in: a running ffmpeg keeps its folder busy only for the moment it runs
            for (int i = 0; ; i++)
            {
                try { if (Directory.Exists(p.Folder)) Directory.Delete(p.Folder, true); break; }
                catch (IOException) when (i < 20) { await Task.Delay(500); }
            }
            Directory.Move(staging, p.Folder);
            Log.Info($"Library: {p.Name} installed from {name}");
            return true;
        }
        catch (Exception ex) { Log.Warn($"Library: getting {p.Name} failed: {ex.Message}"); return false; }
        finally
        {
            try { File.Delete(temp); } catch { }
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
            Busy.TryRemove(p.Id, out _);
            Changed?.Invoke();
        }
    }

    /// <summary>Copies the files whose names end with one of <paramref name="keep"/> out of a .zip or .tgz, flat.</summary>
    private static void Extract(string archive, string name, string into, string[] keep)
    {
        bool Wanted(string entry) { string f = Path.GetFileName(entry); return f.Length > 0 && keep.Any(k => f.EndsWith(k, StringComparison.OrdinalIgnoreCase)); }
        if (name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
        {
            // an administrative install only unpacks the package's files into a folder: nothing is installed or registered
            string unpacked = into + ".msi";
            var psi = new System.Diagnostics.ProcessStartInfo("msiexec.exe", $"/a \"{archive}\" /qn TARGETDIR=\"{unpacked}\"") { UseShellExecute = false, CreateNoWindow = true };
            using (var msi = System.Diagnostics.Process.Start(psi)!)
                if (!msi.WaitForExit(120_000) || msi.ExitCode != 0) throw new InvalidOperationException($"unpacking {name} failed (msiexec {(msi.HasExited ? msi.ExitCode : -1)})");
            try { foreach (var f in Directory.EnumerateFiles(unpacked, "*", SearchOption.AllDirectories).Where(Wanted)) File.Copy(f, Path.Combine(into, Path.GetFileName(f)), true); }
            finally { try { Directory.Delete(unpacked, true); } catch { } }
            return;
        }
        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var z = ZipFile.OpenRead(archive);
            foreach (var e in z.Entries.Where(e => Wanted(e.FullName))) e.ExtractToFile(Path.Combine(into, Path.GetFileName(e.FullName)), true);
            return;
        }
        using var gz = new GZipStream(File.OpenRead(archive), CompressionMode.Decompress);
        using var tar = new TarReader(gz);
        while (tar.GetNextEntry() is { } e)
            if (e.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile && Wanted(e.Name)) e.ExtractToFile(Path.Combine(into, Path.GetFileName(e.Name)), true);
    }

    public static void Remove(Piece p)
    {
        try { if (Directory.Exists(p.Folder)) Directory.Delete(p.Folder, true); Log.Info($"Library: {p.Name} removed"); }
        catch (Exception ex) { Log.Warn($"Library: removing {p.Name} failed: {ex.Message}"); }
        Changed?.Invoke();
    }
}
