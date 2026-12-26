using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace FileHub.Core.Shell;

/// <summary>What an archive says without its password, or with a wrong one.</summary>
internal sealed class ZipPasswordException() : IOException("It's protected with a password.");

/// <summary>
/// Archives with passwords. 7-Zip from the library does all the cryptography and gets the password through its standard input, never
/// on its command line, which other programs can read. A password that worked is kept in memory until FileHub closes, and nowhere else.
/// </summary>
internal static partial class ZipPassword
{
    public const string Needs7Zip = "it's protected with a password, which needs 7-Zip (Hub → Dependencies)";

    private static readonly ConcurrentDictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase);
    public static string? Of(string archive) => Known.GetValueOrDefault(archive);
    public static void Remember(string archive, string password) => Known[archive] = password;
    public static void Forget(string archive) => Known.TryRemove(archive, out _);

    /// <summary>For 7z.exe's command line: without a password "-p-" makes a locked archive fail at once instead of asking.</summary>
    public static string Switch(string? password) => password == null ? "-p- " : "";

    /// <summary>Does the work with the password known for this archive. When it needs one, or that one is wrong, <paramref name="ask"/> (told whether the last
    /// answer was wrong) is asked until it works; null from it cancels. Without <paramref name="ask"/> nothing is ever asked: background work.</summary>
    public static T With<T>(string archive, Func<bool, string?>? ask, Func<string?, T> work)
    {
        string? password = Of(archive);
        for (bool wrong = false; ; wrong = true)
        {
            try
            {
                T done = work(password);
                if (password != null) Remember(archive, password);
                return done;
            }
            catch (ZipPasswordException) when (ask != null) { }
            password = ask(wrong) ?? throw new OperationCanceledException();
        }
    }

    /// <summary>The password that opens these entries of a .zip, tried on the smallest of them.</summary>
    public static string For(string zip, IReadOnlyList<ZipArchiveEntry> locked, Func<bool, string?>? ask)
    {
        var one = locked.Where(e => e.Length > 0).MinBy(e => e.Length) ?? locked[0];
        return With(zip, ask, password =>
        {
            if (password == null) throw new ZipPasswordException();
            using var run = new Unpacking(zip, new[] { one }, password);
            var buffer = new byte[64 * 1024];
            long got = 0;
            for (int n; got < 8 << 20 && (n = run.Output.Read(buffer)) > 0;) got += n;   // a wrong one fails long before that
            if (got < 8 << 20) run.ThrowIfBad();
            return password;
        });
    }

    [GeneratedRegex(@"^ERROR: Wrong password : |Wrong password\?", RegexOptions.Multiline)] private static partial Regex Wrong();

    /// <summary>What a failed 7z.exe said, as an exception.</summary>
    public static IOException Failed(string errors, int exit) => Wrong().IsMatch(errors) ? new ZipPasswordException()
        : new IOException("7-Zip: " + (errors.Trim() is { Length: > 0 } e ? e.Split('\n').Last().Trim() : "error " + exit));

    /// <summary>Why a new archive can't have this password, or null.</summary>
    public static string? Refused(string password, string again, string ext)
    {
        if (password.Length == 0) return "Type a password.";
        if (password != again) return "The two passwords aren't the same.";
        if (ext != ".zip") return null;
        if (password.Any(c => c is < ' ' or > '~')) return "A .zip only takes plain letters, digits and signs in its password, no é or ü. Leave those out, or make a .7z.";
        return password.Length > 99 ? "A .zip's password can have 99 characters at most." : null;
    }

    /// <summary>Throws when something in the .zip is protected: a file put in would have no password, among others that do.</summary>
    public static void RefuseEdit(string zip)
    {
        using var z = ZipFile.OpenRead(zip);
        if (z.Entries.Any(e => e.IsEncrypted)) throw new InvalidDataException("it's protected with a password, so it can't be changed from inside. Extract it, change the files and compress them again");
    }

    /// <summary>An entry's name as 7-Zip should look for it: "?" (any character) for what a list of names can't carry, and for letters of old zips that .NET couldn't read.</summary>
    internal static string Pattern(string name)
    {
        var c = name.Replace('/', '\\').ToCharArray();
        for (int i = 0; i < c.Length; i++) if (c[i] is '\uFFFD' or '"' or < ' ' || (i == 0 || i == c.Length - 1) && char.IsWhiteSpace(c[i])) c[i] = '?';
        return new string(c);
    }

    internal static bool Fits(string pattern, string name) => pattern.Length == name.Length && !pattern.Where((p, i) => p != '?' && p != name[i]).Any();

    /// <summary>One run of 7-Zip that gives the unpacked bytes of entries of a .zip, one after another in the zip's order.</summary>
    internal sealed class Unpacking : IDisposable
    {
        private readonly Process _p;
        private readonly Task<string> _said;
        private readonly List<string> _names;
        private readonly string _list = Path.Combine(Path.GetTempPath(), "FileHub-7z-" + Guid.NewGuid().ToString("N")[..8] + ".in");

        public Stream Output => _p.StandardOutput.BaseStream;

        /// <param name="entries">in the zip's order</param>
        public Unpacking(string zip, IEnumerable<ZipArchiveEntry> entries, string password)
        {
            _names = entries.Select(e => Pattern(e.FullName)).ToList();
            File.WriteAllLines(_list, _names);
            try
            {
                // -bso2 -bb1: names each entry on the error stream as it comes
                _p = Start($"x -so -bso2 -bb1 -y -ssc -scsUTF-8 -sccUTF-8 \"{zip}\" \"@{_list}\"", password);
                _said = _p.StandardError.ReadToEndAsync();
            }
            catch { File.Delete(_list); throw; }
        }

        /// <summary>To be asked when all of the output has been read: 7-Zip found nothing wrong, and gave exactly the entries asked for, in that order.</summary>
        public bool Sound()
        {
            if (Output.ReadByte() >= 0) return false;
            _p.WaitForExit();
            var given = _said.Result.Split('\n').Where(l => l.StartsWith("- ")).Select(l => l[2..].TrimEnd('\r')).ToList();
            return _p.ExitCode == 0 && given.Count == _names.Count && !given.Where((g, i) => !Fits(_names[i], g)).Any();
        }

        public void ThrowIfBad() { _p.WaitForExit(); if (_p.ExitCode > 1) throw Failed(_said.Result, _p.ExitCode); }

        public void Dispose()
        {
            try { if (!_p.HasExited) { _p.Kill(); _p.WaitForExit(5000); } } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }   // it ended meanwhile
            _p.Dispose();
            try { File.Delete(_list); } catch (IOException) { }
        }
    }

    /// <summary>Starts 7z.exe without a window and hands it the password. The arguments need "-sccUTF-8", or its accents get lost.</summary>
    public static Process Start(string args, string? password)
    {
        var utf8 = new UTF8Encoding(false);
        var p = Process.Start(new ProcessStartInfo(Library.SevenZip.MainPath ?? throw new InvalidOperationException("7-Zip isn't in FileHub's library (Hub → Dependencies)"), args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = utf8, StandardErrorEncoding = utf8, StandardInputEncoding = utf8,
        })!;
        MpvPlayer.KeepInJob(p.Handle);   // ends with FileHub, however that ends
        try { if (password != null) p.StandardInput.Write(password + "\n"); p.StandardInput.Close(); }   // closed: a question for a password reads nothing and fails instead of waiting
        catch (IOException) { }   // it ended without asking
        return p;
    }
}
