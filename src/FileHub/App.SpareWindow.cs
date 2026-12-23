using System.Diagnostics;
using System.Windows.Interop;
using System.Windows.Threading;
using FileHub.Core.Settings;
using FileHub.Platform;
using FileHub.UI.Explorer;

namespace FileHub;

/// <summary>One hidden Explorer window kept ready, so opening a folder only fills and shows it (building one took 0.2-0.5 s when FileHub had been idle or just started).</summary>
public partial class App
{
    private ExplorerWindow? _spare;
    private string _spareDrives = "";   // the drive letters when it was built (its navigation pane lists them)
    private static string DriveLetters => string.Concat(Environment.GetLogicalDrives());
    private DispatcherTimer? _spareTimer;

    /// <summary>From the first idle moment on. Whatever a window reads while it's built (settings, drives, monitors) makes a new spare when it changes.</summary>
    private void KeepSpare()
    {
        _spareTimer = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.ApplicationIdle, (_, _) => { _spareTimer!.Stop(); BuildSpare(); }, Dispatcher);
        AppSettings.Saved += NewSpare;
        Core.Shell.WpdService.DevicesChanged += _ => NewSpare();
        Core.Shell.Tags.Changed += NewSpare;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => NewSpare();
    }

    private void NewSpare()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(NewSpare); return; }
        if (_exiting || _spareTimer == null) return;
        TakeSpare(tabsToRestore: false)?.Close();
    }

    /// <summary>The spare, if there is one, and a new one is built once FileHub has been quiet for 3 s.</summary>
    private ExplorerWindow? TakeSpare(bool tabsToRestore)
    {
        if (_spareTimer != null) { _spareTimer.Stop(); _spareTimer.Start(); }
        if (tabsToRestore || _spare is not { } w) return null;
        _spare = null;
        if (_spareDrives == DriveLetters) return w;
        w.Close();
        return null;
    }

    private void BuildSpare()
    {
        if (_exiting || _spare != null) return;
        Native.FullSpeed(true);
        var sw = Stopwatch.StartNew();
        try
        {
            _spareDrives = DriveLetters;
            var w = new ExplorerWindow(spare: true);
            new WindowInteropHelper(w).EnsureHandle();
            // laid out by hand: WPF does nothing for a hidden window, and the first layout is most of the cost
            w.Root.Measure(new System.Windows.Size(w.Width, w.Height)); w.Root.Arrange(new System.Windows.Rect(0, 0, w.Width, w.Height));
            _spare = w;
            if (TestMode) Log.Info($"Spare window built in {sw.ElapsedMilliseconds} ms ({w.Root.ActualWidth:0}x{w.Root.ActualHeight:0}, loaded {w.IsLoaded})");
        }
        catch (Exception ex) { Log.Warn("Spare window: " + ex.Message); }
        finally { Native.FullSpeed(false); }
    }
}
