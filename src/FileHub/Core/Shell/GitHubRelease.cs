using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace FileHub.Core.Shell;

/// <summary>
/// Files from a project's GitHub releases: the list of releases, and one download checked against the SHA-256 GitHub publishes
/// for it. Used for the library's decoders (<see cref="Library"/>) and FileHub's own updates. The requests say nothing about
/// the user or the PC.
/// </summary>
internal static class GitHubRelease
{
    /// <summary>With nothing coming for this long, the connection is dead (a download itself may take as long as it likes).</summary>
    internal static TimeSpan Stalled = TimeSpan.FromSeconds(60);
    private static readonly HttpClient Http = new() { Timeout = Stalled };   // until the answer begins, or for the whole list
    static GitHubRelease() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("FileHub");

    /// <summary>The newest releases, newest first, without drafts and previews.</summary>
    public static async Task<List<JsonElement>> NewestAsync(string repo, string api = "https://api.github.com")
    {
        using var doc = JsonDocument.Parse(await Http.GetStringAsync($"{api}/repos/{repo}/releases?per_page=5"));
        return doc.RootElement.EnumerateArray()
            .Where(r => !r.GetProperty("prerelease").GetBoolean() && !r.GetProperty("draft").GetBoolean())
            .Select(r => r.Clone()).ToList();
    }

    /// <summary>Downloads a release's file to <paramref name="to"/>, and throws unless it is what GitHub's SHA-256 says. What's left
    /// in <paramref name="to"/> after a throw is the caller's to delete.</summary>
    public static async Task DownloadAsync(JsonElement asset, string to, Action<string> progress)
    {
        string name = asset.GetProperty("name").GetString()!, url = asset.GetProperty("browser_download_url").GetString()!;
        // never install what can't be checked
        string digest = asset.TryGetProperty("digest", out var d) && d.GetString() is { } s && s.StartsWith("sha256:") ? s[7..] : throw new InvalidOperationException("GitHub gave no SHA-256 for " + name);

        using (var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? 0, got = 0;
            await using var from = await resp.Content.ReadAsStreamAsync();
            await using var file = File.Create(to);
            var buf = new byte[1 << 20]; int n, shown = -1;
            while ((n = await Next()) > 0)
            {
                await file.WriteAsync(buf.AsMemory(0, n)); got += n;
                int pct = total > 0 ? (int)(got * 100 / total) : 0;
                if (pct != shown) { shown = pct; progress($"Downloading {pct}% of {total / 1048576.0:F0} MB"); }
            }
            async Task<int> Next()
            {
                using var stall = new CancellationTokenSource(Stalled);
                try { return await from.ReadAsync(buf, stall.Token); }
                catch (OperationCanceledException) { throw new TimeoutException("the download stopped coming"); }
            }
        }
        progress("Checking…");
        string hash;
        await using (var f = File.OpenRead(to)) hash = Convert.ToHexString(await SHA256.HashDataAsync(f));
        if (!hash.Equals(digest, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"{name} didn't match GitHub's SHA-256: not installed");
    }
}
