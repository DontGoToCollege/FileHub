# Runs INSIDE the test PC, on its desktop: writes down, as it happens, whether Windows' own taskbar and FileHub's are on screen and which windows
# FileHub opens, until C:\Test\bars.stop is there. Lines in C:\Test\bars.txt: "<ms> bars windows=1 filehub=0" and "<ms> opened <title>".
# With a title, x, y, width and height it moves that window there instead.
Add-Type @'
using System; using System.Collections.Generic; using System.Diagnostics; using System.Runtime.InteropServices; using System.Text;
public static class Bars {
  delegate bool Each(IntPtr h, IntPtr l);
  [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
  [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] static extern bool EnumWindows(Each e, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int w, int t, uint f);
  static bool OnScreen(IntPtr h) { RECT r; return IsWindowVisible(h) && GetWindowRect(h, out r) && r.R > 0 && r.B > 0 && r.L < GetSystemMetrics(0) && r.T < GetSystemMetrics(1) && r.R - r.L > 20 && r.B - r.T > 20; }
  static Dictionary<int, string> names = new Dictionary<int, string>();
  static string Name(int pid) { string n; if (!names.TryGetValue(pid, out n)) { try { n = Process.GetProcessById(pid).ProcessName; } catch { n = ""; } names[pid] = n; } return n; }
  static string Text(IntPtr h) { var t = new StringBuilder(256); GetWindowTextW(h, t, 256); return t.ToString(); }
  static HashSet<IntPtr> shown = new HashSet<IntPtr>();
  public static string Look(List<string> opened) {
    int windows = 0, filehub = 0; var now = new HashSet<IntPtr>();
    EnumWindows((h, l) => { if (!OnScreen(h)) return true; int pid; GetWindowThreadProcessId(h, out pid); var p = Name(pid); if (p != "FileHub" && p != "explorer") return true;
      var c = new StringBuilder(64); GetClassNameW(h, c, 64); var t = Text(h);
      if (p == "explorer") { if (c.ToString() == "Shell_TrayWnd") windows++; }
      else if (t == "FileHub taskbar") filehub++;
      else if (t.Length > 0) { now.Add(h); if (!shown.Contains(h)) opened.Add(t); }
      return true; }, IntPtr.Zero);
    shown = now; return "windows=" + windows + " filehub=" + filehub; }
  public static void Place(string title, int x, int y, int w, int t) { EnumWindows((h, l) => { if (IsWindowVisible(h) && Text(h) == title) SetWindowPos(h, IntPtr.Zero, x, y, w, t, 0x54); return true; }, IntPtr.Zero); }
  public static void Aware() { SetProcessDPIAware(); }
}
'@
[Bars]::Aware()
if ($args.Count) { [Bars]::Place($args[0], $args[1], $args[2], $args[3], $args[4]); return }
Remove-Item C:\Test\bars.txt, C:\Test\bars.stop -ErrorAction SilentlyContinue
$clock = [Diagnostics.Stopwatch]::StartNew(); $was = ''
while (!(Test-Path C:\Test\bars.stop) -and $clock.Elapsed.TotalMinutes -lt 20) {
  $opened = New-Object Collections.Generic.List[string]; $now = [Bars]::Look($opened); $ms = $clock.ElapsedMilliseconds
  if ($now -ne $was) { [IO.File]::AppendAllText('C:\Test\bars.txt', "$ms bars $now`r`n"); $was = $now }
  foreach ($o in $opened) { [IO.File]::AppendAllText('C:\Test\bars.txt', "$ms opened $o`r`n") }
  Start-Sleep -Milliseconds 15
}
