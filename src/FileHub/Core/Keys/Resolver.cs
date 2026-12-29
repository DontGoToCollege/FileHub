namespace FileHub.Core.Keys;

/// <summary>Which actions a key can reach from a stack of places. Pure: gestures are FormatGesture's text.</summary>
public static class Resolver
{
    private static bool Has(string gesture, string mod) => gesture.StartsWith(mod + "+", StringComparison.Ordinal) || gesture.Contains("+" + mod + "+", StringComparison.Ordinal);
    private static string KeyOf(string gesture) => gesture.EndsWith("++", StringComparison.Ordinal) ? "+" : gesture[(gesture.LastIndexOf('+') + 1)..];
    private static bool IsFunctionKey(string key) => key.Length is 2 or 3 && key[0] == 'F' && int.TryParse(key.AsSpan(1), out int n) && n is >= 1 and <= 24;

    /// <summary>A key that types: bare or with Shift (not F keys and the browser and launch keys), or AltGr (Ctrl+Alt).</summary>
    public static bool IsText(string gesture)
    {
        if (Has(gesture, "Ctrl") && Has(gesture, "Alt")) return true;
        if (Has(gesture, "Ctrl") || Has(gesture, "Alt") || Has(gesture, "Win")) return false;
        var key = KeyOf(gesture);
        return !IsFunctionKey(key) && !key.StartsWith("Browser", StringComparison.Ordinal) && !key.StartsWith("Launch", StringComparison.Ordinal);
    }

    /// <summary>In a typing place, a key that stays the typing's: the actions outside it don't get it.</summary>
    private static bool Blocked(Place typing, KeyAction a, string gesture)
    {
        if (IsText(gesture)) return true;
        if (!typing.Box) return false;
        // the box's own editing keys, and no file is ever undone from a text box
        return gesture is "Ctrl+C" or "Ctrl+X" or "Ctrl+V" or "Ctrl+A" or "Ctrl+Z" or "Ctrl+Y" or "Ctrl+Shift+Z" || a.Id is "undo" or "undo2" or "redo"
            || a.Id.StartsWith("sort.", StringComparison.Ordinal) && !Has(gesture, "Ctrl") && !Has(gesture, "Alt") && !Has(gesture, "Win");
    }

    /// <summary>The keys that call a source of an action: a fixed one, or both keys bound to a shortcut id.</summary>
    private static IEnumerable<string> Bound(string source, Func<string, string> keyOf)
    {
        if (source == "*") yield break;
        if (source.StartsWith('=')) { yield return source.IndexOf('>') is var at && at > 0 ? source[1..at] : source[1..]; yield break; }
        yield return keyOf(source);
        if (!source.EndsWith("~2", StringComparison.Ordinal)) yield return keyOf(source + "~2");
    }

    /// <summary>
    /// The actions the key reaches, innermost place first, each with the gesture that matched: the dispatcher runs them until
    /// one takes it. The walk stops after a wall. <paramref name="alt"/>: the gesture with a numpad digit as a top-row one.
    /// </summary>
    public static IEnumerable<(KeyAction Action, string Gesture)> Resolve(IReadOnlyList<string> stack, string gesture, string? alt,
        IEnumerable<KeyAction> actions, Func<string, string> keyOf)
    {
        Place? typing = null;
        foreach (var id in stack)
        {
            var place = Places.Find(id);
            foreach (var a in actions)
            {
                if (a.Place != id) continue;
                bool any = false, exact = false, other = false;
                string? told = null, toldAlt = null;   // a moved fixed key: what the surface is told instead
                foreach (var source in a.Keys.Split(','))
                {
                    if (source == "*") { any = true; continue; }
                    int moved = source.IndexOf('>');
                    foreach (var bound in Bound(source, keyOf))
                    {
                        if (string.Equals(bound, gesture, StringComparison.OrdinalIgnoreCase)) { exact = true; if (moved > 0) told = source[(moved + 1)..]; }
                        if (alt != null && string.Equals(bound, alt, StringComparison.OrdinalIgnoreCase)) { other = true; if (moved > 0) toldAlt = source[(moved + 1)..]; }
                    }
                }
                if ((any || exact) && (typing == null || typing.Id == id || !Blocked(typing, a, gesture))) yield return (a, told ?? gesture);
                if (alt != null && alt != gesture && (any || !exact && other) && (typing == null || typing.Id == id || !Blocked(typing, a, alt))) yield return (a, toldAlt ?? alt);
            }
            if (place.Typing) typing ??= place;
            if (place.Wall) yield break;
        }
    }

    /// <summary>Held down, does the action go again? Seek, volume, stepping, zoom, frames, scrolling and the arrow keys do;
    /// Esc, delete and paste never.</summary>
    public static bool Repeats(KeyAction a, string gesture)
    {
        var key = KeyOf(gesture);
        if (key == "Esc" || a.Id.EndsWith("delete", StringComparison.Ordinal) || a.Id == "paste") return false;
        return a.Repeats || key is "Left" or "Right" or "Up" or "Down" or "PageUp" or "PageDown";
    }

    /// <summary>Is the key one that some action of these places is bound to (not a surface that just looks at every key)?</summary>
    public static bool Binds(IReadOnlyList<string> stack, string gesture, IEnumerable<KeyAction> actions, Func<string, string> keyOf) =>
        Resolve(stack, gesture, null, actions, keyOf).Any(h => h.Action.Keys.Split(',').Any(s => Bound(s, keyOf).Contains(gesture, StringComparer.OrdinalIgnoreCase)));

    /// <summary>Should the keyboard hook take the key from other programs while these places have the keys? Never a bare
    /// letter, F1-F24 always, in a text box all of FileHub's; else only what means something here.</summary>
    public static bool Takes(IReadOnlyList<string> stack, string gesture, IEnumerable<KeyAction> actions, Func<string, string> keyOf)
    {
        if (gesture.Length == 1 && char.IsLetter(gesture[0])) return false;
        if (IsFunctionKey(KeyOf(gesture)) || stack.Any(id => Places.Find(id).Box)) return true;
        return Binds(stack.Append("app").ToArray(), gesture, actions, keyOf);
    }
}
