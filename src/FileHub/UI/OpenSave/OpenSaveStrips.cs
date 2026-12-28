/// <summary>One strip per Open or Save window on screen: made when the watcher finds one, gone when it closes. The Hub's switch turns the whole thing on and off.</summary>
using FileHub.Core.Settings;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.UI.OpenSave;

internal static class OpenSaveStrips
{
    private static readonly Dictionary<IntPtr, OpenSaveStrip> Strips = new();
    private static OpenSaveWatcher? _watcher;

    public static void Set(bool on)
    {
        var ui = System.Windows.Application.Current.Dispatcher;
        // programs put on the list to leave alone lose their strip; every other settings change leaves them be
        int had = Strips.Count;
        foreach (var (hwnd, s) in Strips.Where(x => !on || OpenSaveText.LeftAlone(x.Value.Program, AppSettings.Current.General.OpenSaveSkip)).ToList())
        {
            Strips.Remove(hwnd);
            s.Close();
        }
        if (Strips.Count != had) App.RefreshHotkeys();
        if (on == (_watcher != null)) return;
        if (!on) { _watcher!.Stop(); _watcher = null; return; }
        OpenSaveWatcher? mine = null;
        mine = _watcher = new OpenSaveWatcher(
            (info, state) => ui.BeginInvoke(() => { if (mine == _watcher) Changed(info, state); }),
            hwnd => ui.BeginInvoke(() => { if (mine == _watcher && Strips.Remove(hwnd, out var s)) { Log.Info("Open/Save window closed"); s.Close(); App.RefreshHotkeys(); } }));
    }

    /// <summary>Is there a strip for the "focus" key to reach?</summary>
    public static bool Any => Strips.Count > 0;

    /// <summary>The strip that has the keys, or null.</summary>
    public static OpenSaveStrip? Keyed => All().FirstOrDefault(s => s.HasKeys);

    /// <summary>The strip under the window in front, while it shows.</summary>
    public static OpenSaveStrip? Under(IntPtr front) => Strips.GetValueOrDefault(front) is { IsVisible: true } s ? s : OpenSaveStrip.Test;   // a test's strip has no window

    private static IEnumerable<OpenSaveStrip> All() => OpenSaveStrip.Test is { } t ? Strips.Values.Append(t) : Strips.Values;

    private static void Changed(DialogInfo info, DialogState state)
    {
        if (!Strips.TryGetValue(info.Hwnd, out var strip))
        {
            if (!state.Visible || OpenSaveText.LeftAlone(info.Program, AppSettings.Current.General.OpenSaveSkip)) return;
            Strips[info.Hwnd] = strip = new OpenSaveStrip(info);
            Log.Info($"{info.Kind} window of {info.Program}: strip shown");
            App.RefreshHotkeys();
        }
        strip.Follow(state);
    }
}
