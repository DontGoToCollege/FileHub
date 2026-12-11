using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using FileHub.Platform;

namespace FileHub.UI.Taskbar;

/// <summary>
/// Volume, network and battery for the taskbar's system icons (Windows 11 draws these itself, they aren't tray
/// icons). Raises <see cref="Changed"/> on the UI thread; glyphs are Segoe Fluent Icons code points.
/// </summary>
public static class SystemStatus
{
    public static event Action? Changed;

    public static string VolumeGlyph { get; private set; } = "";
    public static string VolumeText { get; private set; } = "";
    public static string NetworkGlyph { get; private set; } = "";
    public static string NetworkText { get; private set; } = "";
    public static bool HasBattery { get; private set; }
    public static string BatteryGlyph { get; private set; } = "";
    public static string BatteryText { get; private set; } = "";

    private static Dispatcher? _ui;
    private static IAudioEndpointVolume? _volume;
    private static IMMDeviceEnumerator? _devices;
    private static readonly VolumeCallback _volumeCallback = new();
    private static readonly DeviceCallback _deviceCallback = new();
    private static DispatcherTimer? _batteryTimer;

    public static void Start()
    {
        if (_ui != null) return;
        _ui = Dispatcher.CurrentDispatcher;
        try
        {
            _devices = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;
            _devices.RegisterEndpointNotificationCallback(_deviceCallback);
        }
        catch (Exception e) { Log.Warn("Taskbar volume: " + e.Message); }
        OpenVolume();
        NetworkChange.NetworkAddressChanged += (_, _) => ReadNetworkSoon();
        NetworkChange.NetworkAvailabilityChanged += (_, _) => ReadNetworkSoon();
        ReadNetworkSoon();
        Microsoft.Win32.SystemEvents.PowerModeChanged += (_, _) => _ui.BeginInvoke(ReadBattery);
        _batteryTimer = new DispatcherTimer(TimeSpan.FromSeconds(30), DispatcherPriority.Background, (_, _) => ReadBattery(), _ui);
        ReadBattery();
    }

    // ------------------------------------------------------------------ volume

    private static void OpenVolume()
    {
        try
        {
            if (_volume != null) { try { _volume.UnregisterControlChangeNotify(_volumeCallback); } catch { } Marshal.ReleaseComObject(_volume); _volume = null; }
            if (_devices == null || _devices.GetDefaultAudioEndpoint(0, 1, out var dev) != 0 || dev == null) { ReadVolume(); return; }   // eRender, eMultimedia
            var iid = typeof(IAudioEndpointVolume).GUID;
            dev.Activate(ref iid, 1, IntPtr.Zero, out object o);   // CLSCTX_INPROC_SERVER
            _volume = (IAudioEndpointVolume)o;
            _volume.RegisterControlChangeNotify(_volumeCallback);
            Marshal.ReleaseComObject(dev);
        }
        catch (Exception e) { Log.Warn("Taskbar volume: " + e.Message); _volume = null; }
        ReadVolume();
    }

    private static void ReadVolume()
    {
        if (_volume == null) { VolumeGlyph = ""; VolumeText = "No audio output"; Changed?.Invoke(); return; }
        try
        {
            _volume.GetMasterVolumeLevelScalar(out float level);
            _volume.GetMute(out bool mute);
            int pct = (int)Math.Round(level * 100);
            VolumeGlyph = mute ? "" : pct == 0 ? "" : pct < 34 ? "" : pct < 67 ? "" : "";
            VolumeText = mute ? $"Volume: muted ({pct}%)" : $"Volume: {pct}%";
        }
        catch (Exception e) { Log.Warn("Taskbar volume: " + e.Message); }
        Changed?.Invoke();
    }

    /// <summary>Mouse wheel over the volume icon: +/- 2% a notch, like Windows' flyout slider.</summary>
    public static void NudgeVolume(int notches)
    {
        if (_volume == null) return;
        try
        {
            _volume.GetMasterVolumeLevelScalar(out float level);
            var ctx = Guid.Empty;
            _volume.SetMasterVolumeLevelScalar(Math.Clamp(level + notches * 0.02f, 0f, 1f), ref ctx);
            if (notches > 0) _volume.SetMute(false, ref ctx);
        }
        catch (Exception e) { Log.Warn("Taskbar volume: " + e.Message); }
    }

    public static void ToggleMute()
    {
        if (_volume == null) return;
        try { _volume.GetMute(out bool m); var ctx = Guid.Empty; _volume.SetMute(!m, ref ctx); } catch { }
    }

    // ------------------------------------------------------------------ network

    private static int _readingNetwork;
    private static void ReadNetworkSoon()
    {
        if (Interlocked.Exchange(ref _readingNetwork, 1) == 1) return;
        Task.Run(() =>
        {
            string glyph = "", text = "Not connected";
            try
            {
                Thread.Sleep(300);   // address changes come in bursts
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                    if (n.GetIPProperties().GatewayAddresses.Count == 0) continue;
                    bool wifi = n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
                    // Ethernet wins over Wi-Fi, as in Windows
                    if (!wifi) { glyph = ""; text = "Ethernet: " + n.Name; break; }
                    glyph = ""; text = "Wi-Fi: " + n.Name;
                }
            }
            catch (Exception e) { Log.Warn("Taskbar network: " + e.Message); }
            finally { Interlocked.Exchange(ref _readingNetwork, 0); }
            _ui?.BeginInvoke(() => { NetworkGlyph = glyph; NetworkText = text; Changed?.Invoke(); });
        });
    }

    // ------------------------------------------------------------------ battery

    private static void ReadBattery()
    {
        var p = System.Windows.Forms.SystemInformation.PowerStatus;
        HasBattery = (p.BatteryChargeStatus & System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) == 0 && p.BatteryChargeStatus != System.Windows.Forms.BatteryChargeStatus.Unknown;
        int pct = (int)Math.Round(Math.Clamp(p.BatteryLifePercent, 0f, 1f) * 100);
        bool plugged = p.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        int step = Math.Clamp(pct / 10, 0, 10);
        // Battery0-9 = E850-E859, Battery10 = E83F; BatteryCharging0-8 = E85A-E862, full while plugged = E83E
        BatteryGlyph = plugged ? (step >= 9 ? "" : ((char)(0xE85A + step)).ToString()) : (step == 10 ? "" : ((char)(0xE850 + step)).ToString());
        BatteryText = $"Battery: {pct}%" + (plugged ? (pct >= 100 ? " (plugged in)" : " (charging)") : "");
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ CoreAudio interop (public: COM only calls back through public interfaces)

    [StructLayout(LayoutKind.Sequential)] public struct PropKey { public Guid fmtid; public uint pid; }

    public sealed class VolumeCallback : IAudioEndpointVolumeCallback
    {
        public int OnNotify(IntPtr data) { _ui?.BeginInvoke(ReadVolume); return 0; }
    }

    public sealed class DeviceCallback : IMMNotificationClient
    {
        public int OnDeviceStateChanged(string id, int state) => 0;
        public int OnDeviceAdded(string id) => 0;
        public int OnDeviceRemoved(string id) => 0;
        public int OnDefaultDeviceChanged(int flow, int role, string id) { if (flow == 0 && role == 1) _ui?.BeginInvoke(OpenVolume); return 0; }
        public int OnPropertyValueChanged(string id, PropKey key) => 0;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice? device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback cb);
        [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback cb);
        [PreserveSig] int GetChannelCount(out uint n);
        [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid ctx);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint ch, float db, ref Guid ctx);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint ch, float level, ref Guid ctx);
        [PreserveSig] int GetChannelVolumeLevel(uint ch, out float db);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint ch, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioEndpointVolumeCallback { [PreserveSig] int OnNotify(IntPtr data); }

    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, int state);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, PropKey key);
    }
}
