using System.Globalization;

namespace FileHub.Core.Update;

/// <summary>What the update's own note beside FileHub.exe says: a version is ready, kept for the user to ask for, being tried, or bad.</summary>
internal enum UpdateMark { None, Ready, Held, Trying, Bad }

/// <summary>What a start of FileHub has to do about an update, from the files it finds.</summary>
internal enum UpdateStep { None, Install, Trial, PutBack, CleanUp }

/// <summary>The one line in <c>FileHub.update</c>: "trying 0.3.250 1" (the starts so far) or "bad 0.3.250 0 why".</summary>
internal sealed record UpdateNote(UpdateMark Mark, Version Version, int Starts = 0, string Why = "")
{
    public override string ToString() => $"{Mark.ToString().ToLowerInvariant()} {Version} {Starts} {Why}".TrimEnd();

    /// <summary>The start that was closed on purpose doesn't count.</summary>
    public UpdateNote Closed() => this with { Starts = Math.Max(0, Starts - 1) };

    public static UpdateNote? Parse(string text) =>
        text.Trim().Split(' ', 4) is [var mark, var version, var starts, .. var why] && Enum.TryParse(mark, true, out UpdateMark m) && m != UpdateMark.None
        && UpdatePlan.ToVersion(version) is { } v && int.TryParse(starts, NumberStyles.None, CultureInfo.InvariantCulture, out int n)
            ? new(m, v, n, why.Length > 0 ? why[0] : "") : null;
}

/// <summary>FileHub's updates, plain logic (self-tested): comparing versions, and deciding from the files found what comes next.</summary>
internal static class UpdatePlan
{
    /// <summary>A new version may be started this often without becoming ready before the previous one goes back. More than one:
    /// a power cut during its first start isn't its fault.</summary>
    internal const int Tries = 2;

    /// <summary>"v0.3.250", "0.3.250.0" and "0.3.250+abc" are all 0.3.250; null when it's no version.</summary>
    public static Version? ToVersion(string? text)
    {
        string t = (text ?? "").Trim().TrimStart('v', 'V').Split('+')[0];
        return Version.TryParse(t, out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;
    }

    /// <param name="own">The version of FileHub.exe.</param>
    /// <param name="fresh">The version of the checked new exe beside it, null when there is none.</param>
    /// <param name="previous">The copy of the version before is there.</param>
    /// <param name="watched">The copy that installed it is watching its first start: it judges that, and what's started meanwhile (a
    /// folder opened) doesn't count.</param>
    /// <param name="moving">The data folder is to be moved at this start, which can take longer than a new version gets to be ready.</param>
    public static UpdateStep Decide(Version own, Version? fresh, bool previous, UpdateNote? note, bool watched = false, bool moving = false)
    {
        if (note != null && note.Version == own && previous)
        {
            if (note.Mark == UpdateMark.Bad) return UpdateStep.PutBack;   // stopped between saying so and putting it back
            if (note.Mark == UpdateMark.Trying) return watched && note.Starts > 0 ? UpdateStep.None : note.Starts >= Tries ? UpdateStep.PutBack : UpdateStep.Trial;
        }
        if (note != null && fresh != null && fresh > own && fresh == note.Version)
        {
            if (note.Mark is UpdateMark.Ready or UpdateMark.Trying) return moving ? UpdateStep.None : UpdateStep.Install;   // trying: stopped before the swap
            if (note.Mark == UpdateMark.Held) return UpdateStep.None;
        }
        return fresh != null || previous || note is { Mark: not UpdateMark.Bad } ? UpdateStep.CleanUp : UpdateStep.None;
    }
}
