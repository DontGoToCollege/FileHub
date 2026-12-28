/// <summary>The plain logic of the strip under Windows' Open and Save windows: which programs it leaves alone, what the window's breadcrumb says, where the strip goes and which folders it offers. Self-tested, touches no disk.</summary>
namespace FileHub.Core.Shell;

/// <summary>A rectangle in screen pixels.</summary>
public readonly record struct ScreenBox(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
}

public static class OpenSaveText
{
    /// <summary>Is this program on the list of ones to leave alone? Lines may be "photoshop", "Photoshop.exe" or a full path.</summary>
    public static bool LeftAlone(string program, IEnumerable<string> list)
    {
        string name = Bare(program);
        return list.Any(l => Bare(l) is { Length: > 0 } n && n.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    private static string Bare(string s)
    {
        s = s.Trim().Trim('"');
        s = s[(s.LastIndexOfAny(['\\', '/']) + 1)..];
        return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s;
    }

    /// <summary>Is one of <paramref name="wanted"/> above <paramref name="from"/> and below <paramref name="stop"/>? The
    /// z-order can change under the walk and send it round for good, so it gives up (no: the next look tries again).</summary>
    public static bool Above(IntPtr from, IntPtr stop, Func<IntPtr, IntPtr> up, ICollection<IntPtr> wanted, int steps = 5000)
    {
        for (var w = up(from); w != IntPtr.Zero && w != stop && steps-- > 0; w = up(w))
            if (wanted.Contains(w)) return true;
        return false;
    }

    /// <summary>The breadcrumb's text without Windows' "Address: " (in whatever language).</summary>
    public static string Crumb(string text) => text.IndexOf(": ", StringComparison.Ordinal) is var i and >= 0 ? text[(i + 2)..] : text;

    /// <summary>Does the breadcrumb show one of these names? <paramref name="names"/>: the folder's path and Windows' own name for it.</summary>
    public static bool Shows(string breadcrumb, IEnumerable<string> names)
    {
        string shown = Crumb(breadcrumb).TrimEnd('\\');
        return shown.Length > 0 && names.Any(n => shown.Equals(n.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsPath(string s) => s.Length >= 3 && char.IsAsciiLetter(s[0]) && s[1] == ':' && s[2] == '\\' || s.Length > 2 && s.StartsWith(@"\\", StringComparison.Ordinal);

    /// <summary>A folder a Windows window can be sent to: on a drive or a share, not inside a zip, a phone or a FileHub place.</summary>
    public static bool Offerable(string path) => IsPath(path) && !path.Contains(".zip\\", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    public static string Label(string path)
    {
        string p = path.TrimEnd('\\');
        int at = p.LastIndexOf('\\');
        return at < 0 || p.StartsWith(@"\\", StringComparison.Ordinal) && at <= 1 ? path : p[(at + 1)..];
    }

    /// <summary>Newest first, once each, at most <paramref name="max"/>.</summary>
    public static void Remember(List<string> recent, string path, int max = 12)
    {
        if (!Offerable(path)) return;
        recent.RemoveAll(p => p.Equals(path, StringComparison.OrdinalIgnoreCase));
        recent.Insert(0, path);
        if (recent.Count > max) recent.RemoveRange(max, recent.Count - max);
    }

    /// <summary>The folders the strip offers: those open in FileHub, then favourites, then recent; each once.</summary>
    public static List<(string Path, string Group)> Folders(IEnumerable<string> open, IEnumerable<string> favourites, IEnumerable<string> recent)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return open.Select(p => (p, "Open in FileHub")).Concat(favourites.Select(p => (p, "Favourites"))).Concat(recent.Select(p => (p, "Recent")))
            .Where(f => Offerable(f.p) && seen.Add(f.p.TrimEnd('\\'))).Select(f => (Path: f.p, Group: f.Item2)).ToList();
    }

    /// <summary>
    /// Where the strip goes: under the window; above it when the screen ends first; else (a window filling the screen) over
    /// the left of its title bar, clear of the caption buttons. <paramref name="list"/> is the opened list's height: it goes
    /// further down or up as far as the screen allows, and may then cover part of the window (Over).
    /// </summary>
    public static (ScreenBox Box, bool Over) Place(ScreenBox window, ScreenBox work, int row, int list, int captionButtons)
    {
        int height = Math.Min(row + list, work.Height);
        bool below = window.Bottom + row <= work.Bottom, above = !below && window.Top - row >= work.Top;
        int width = Math.Min(window.Width, work.Width);
        if (!below && !above) width = Math.Max(Math.Min(width, 320), width - captionButtons);
        int left = Math.Clamp(window.Left, work.Left, work.Right - width);
        int top = below ? window.Bottom : above ? window.Top - row - list : window.Top;
        top = Math.Clamp(top, work.Top, work.Bottom - height);
        var box = new ScreenBox(left, top, width, height);
        bool over = top < window.Bottom && box.Bottom > window.Top && left < window.Right && box.Right > window.Left;
        return (box, over);
    }
}
