using System.Runtime.InteropServices;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>Windows Settings pages and Control Panel items for the Classic Start menu's search, like Windows' own Start search.</summary>
public static class SystemSettings
{
    public const string SettingsApp = @"shell:AppsFolder\windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";

    public sealed record Item(AppEntry Entry, string Keywords);

    // name, ms-settings: page, extra words it's found by
    private static readonly (string Name, string Page, string Keywords)[] Pages =
    {
        ("Windows Update", "windowsupdate", "updates patch upgrade check for updates"),
        ("Windows Update advanced options", "windowsupdate-options", "updates active hours restart"),
        ("Update history", "windowsupdate-history", "windows updates installed uninstall updates"),
        ("Windows Insider Program", "windowsinsider", "preview builds"),
        ("Delivery Optimization", "delivery-optimization", "windows update download bandwidth"),
        ("Display", "display", "screen monitor resolution scale brightness hdr refresh rate"),
        ("Night light", "nightlight", "display blue light warm"),
        ("Graphics", "display-advancedgraphics", "gpu display video card"),
        ("Sound", "sound", "audio volume speakers headphones microphone output input"),
        ("Volume mixer", "apps-volume", "sound audio app volume"),
        ("Notifications", "notifications", "alerts do not disturb focus"),
        ("Power & battery", "powersleep", "sleep power screen timeout battery energy"),
        ("Battery saver", "batterysaver", "power energy saver"),
        ("Storage", "storagesense", "disk space drives cleanup storage sense"),
        ("Multitasking", "multitasking", "snap windows alt tab virtual desktops"),
        ("Clipboard", "clipboard", "copy paste history"),
        ("Remote Desktop", "remotedesktop", "rdp remote access"),
        ("Projecting to this PC", "project", "miracast wireless display"),
        ("Troubleshoot", "troubleshoot", "fix problems troubleshooters"),
        ("Recovery", "recovery", "reset this pc restore advanced startup"),
        ("Activation", "activation", "product key license windows edition"),
        ("About", "about", "system pc name rename this pc specifications version device specs"),
        ("For developers", "developers", "developer mode sudo"),
        ("Bluetooth & devices", "bluetooth", "devices pair wireless headphones"),
        ("Printers & scanners", "printers", "printer scanner print"),
        ("Mouse", "mousetouchpad", "pointer cursor scroll buttons"),
        ("Touchpad", "devices-touchpad", "trackpad gestures"),
        ("Pen & Windows Ink", "pen", "stylus"),
        ("Typing", "typing", "autocorrect spelling text suggestions touch keyboard"),
        ("AutoPlay", "autoplay", "removable drives memory card"),
        ("USB", "usb", "usb devices"),
        ("Phone Link", "mobile-devices", "mobile devices phone"),
        ("Network & internet", "network-status", "network internet connection status"),
        ("Wi-Fi", "network-wifi", "wifi wireless network"),
        ("Ethernet", "network-ethernet", "wired network cable ip"),
        ("VPN", "network-vpn", "network vpn"),
        ("Proxy", "network-proxy", "network proxy"),
        ("Mobile hotspot", "network-mobilehotspot", "network share internet"),
        ("Airplane mode", "network-airplanemode", "flight mode wireless"),
        ("Personalization", "personalization", "customize appearance"),
        ("Background", "personalization-background", "wallpaper desktop picture slideshow"),
        ("Colors", "colors", "dark mode light mode accent color theme transparency"),
        ("Themes", "themes", "theme desktop icons"),
        ("Lock screen", "lockscreen", "lock screen picture"),
        ("Start", "personalization-start", "start menu"),
        ("Taskbar", "taskbar", "taskbar icons system tray"),
        ("Fonts", "fonts", "font"),
        ("Installed apps", "appsfeatures", "apps features programs uninstall remove add remove programs"),
        ("Default apps", "defaultapps", "default programs file associations open with browser"),
        ("Optional features", "optionalfeatures", "windows features add feature"),
        ("Startup apps", "startupapps", "startup boot run at sign in"),
        ("Video playback", "videoplayback", "video hdr streaming"),
        ("Your info", "yourinfo", "account profile picture microsoft account"),
        ("Sign-in options", "signinoptions", "password pin windows hello fingerprint face"),
        ("Email & accounts", "emailandaccounts", "accounts email"),
        ("Family & other users", "otherusers", "users accounts family add user"),
        ("Windows Backup", "backup", "backup onedrive"),
        ("Date & time", "dateandtime", "clock time zone"),
        ("Language & region", "regionlanguage", "language region locale format display language"),
        ("Keyboard", "keyboard", "input language keyboard layout"),
        ("Speech", "speech", "voice recognition"),
        ("Game Mode", "gaming-gamemode", "gaming games"),
        ("Game Bar", "gaming-gamebar", "gaming xbox"),
        ("Captures", "gaming-gamedvr", "gaming recording screenshots"),
        ("Accessibility", "easeofaccess", "ease of access"),
        ("Text size", "easeofaccess-display", "accessibility font size bigger text"),
        ("Mouse pointer and touch", "easeofaccess-mousepointer", "accessibility cursor size"),
        ("Narrator", "easeofaccess-narrator", "accessibility screen reader"),
        ("Magnifier", "easeofaccess-magnifier", "accessibility zoom"),
        ("Color filters", "easeofaccess-colorfilter", "accessibility color blind grayscale"),
        ("Accessibility keyboard", "easeofaccess-keyboard", "sticky keys filter keys on-screen keyboard"),
        ("Privacy & security", "privacy", "permissions"),
        ("Windows Security", "windowsdefender", "antivirus defender virus firewall security"),
        ("Find my device", "findmydevice", "lost device location"),
        ("Location", "privacy-location", "privacy gps location services"),
        ("Camera", "privacy-webcam", "privacy webcam"),
        ("Microphone", "privacy-microphone", "privacy mic"),
    };

    private static volatile Item[] _all = Pages.Select(p => new Item(
        new AppEntry { Name = p.Name, Target = "ms-settings:" + p.Page, Detail = "Settings", IconSource = SettingsApp }, p.Keywords)).ToArray();
    private static bool _controlPanelLoaded;

    /// <summary>Settings pages, then Control Panel items once <see cref="LoadControlPanel"/> has run.</summary>
    public static IReadOnlyList<Item> All => _all;

    /// <summary>Adds Control Panel's "All items" (each with its own icon), once. Call on an STA thread (the program scan's).</summary>
    public static void LoadControlPanel()
    {
        if (_controlPanelLoaded) return;
        _controlPanelLoaded = true;
        var items = new List<Item>();
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
        try
        {
            dynamic? folder = shell.NameSpace(@"shell:::{26EE0668-A00A-44D7-9371-BEB064C98683}\0");
            if (folder == null) return;
            foreach (dynamic item in folder.Items())
            {
                string name = item.Name, path = item.Path;   // path: "::{26EE0668-…}\0\::{item}"
                if (name.Length > 0 && path.StartsWith("::"))
                    items.Add(new Item(new AppEntry { Name = name, Target = "shell:" + path, Detail = "Control Panel", IconSource = path }, ""));
            }
        }
        catch (Exception e) { Log.Warn("Control Panel items: " + e.Message); _controlPanelLoaded = false; return; }   // tried again at the next scan
        finally { Marshal.FinalReleaseComObject(shell); }
        _all = _all.Concat(items).ToArray();
    }
}
