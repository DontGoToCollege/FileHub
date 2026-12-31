# Run by screen-map.ps1 on the test copy's hidden desktop (UI Automation can't see it from outside):
# for every window that copy shows, a picture ($Out\w<n>.png) and every element's rectangle ($Out\windows.json), in the picture's pixels.
# -Size "title part=1200x780" first resizes that window.
param([Parameter(Mandatory)][int]$AppId, [Parameter(Mandatory)][string]$Out, [string]$Size)
$ErrorActionPreference = 'Stop'
try {
  Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
  Add-Type @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class MapWin {
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  delegate bool Each(IntPtr h, IntPtr p);
  [DllImport("user32.dll")] static extern bool EnumWindows(Each f, IntPtr p);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr c);
  [StructLayout(LayoutKind.Sequential)] public struct PT { public int X, Y; }
  [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref PT p);
  // left, top of the client area inside the window, and its size: --snap draws only that
  public static int[] Client(IntPtr h) { RECT c, w; GetClientRect(h, out c); GetWindowRect(h, out w); var p = new PT(); ClientToScreen(h, ref p); return new[] { p.X - w.L, p.Y - w.T, c.R, c.B }; }
  public static string Title(IntPtr h) { var s = new StringBuilder(256); GetWindowTextW(h, s, 256); return s.ToString(); }
  [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, Each f, IntPtr p);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
  // mpv draws in a child window of its own, which --snap leaves blank
  public static List<int[]> Mpv(IntPtr top) { var l = new List<int[]>(); EnumChildWindows(top, (h, p) => { var s = new StringBuilder(64); GetClassNameW(h, s, 64); if (s.ToString() == "mpv" && IsWindowVisible(h)) { RECT r, o; GetWindowRect(h, out r); GetWindowRect(top, out o); l.Add(new[] { r.L - o.L, r.T - o.T, r.R - r.L, r.B - r.T }); } return true; }, IntPtr.Zero); return l; }
  public static List<IntPtr> Of(int pid) { var l = new List<IntPtr>(); EnumWindows((h, p) => { int id; GetWindowThreadProcessId(h, out id); if (id == pid && IsWindowVisible(h)) l.Add(h); return true; }, IntPtr.Zero); return l; }
}
'@
  [void][MapWin]::SetProcessDpiAwarenessContext([IntPtr](-4))
  [void][IO.Directory]::CreateDirectory($Out)
  if ($Size -match '^(.*)=(\d+)x(\d+)$') {
    foreach ($h in [MapWin]::Of($AppId)) { if ([MapWin]::Title($h) -like "*$($Matches[1])*") { [void][MapWin]::SetWindowPos($h, [IntPtr]::Zero, -20000, 0, [int]$Matches[2], [int]$Matches[3], 0x14) } }   # NOZORDER | NOACTIVATE
    Start-Sleep -Milliseconds 700
  }
  $n = 0
  $all = foreach ($h in [MapWin]::Of($AppId)) {
    $r = New-Object MapWin+RECT; [void][MapWin]::GetWindowRect($h, [ref]$r); $w = $r.R - $r.L; $ht = $r.B - $r.T
    if ($w -lt 40 -or $ht -lt 20) { continue }
    $n++
    $bmp = New-Object Drawing.Bitmap $w, $ht; $g = [Drawing.Graphics]::FromImage($bmp); $dc = $g.GetHdc()
    $ok = [MapWin]::PrintWindow($h, $dc, 2); $g.ReleaseHdc($dc); $g.Dispose()
    $bmp.Save("$Out\w$n.png", [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    $els = @()
    try {
      $cache = New-Object Windows.Automation.CacheRequest
      foreach ($p in 'NameProperty', 'AutomationIdProperty', 'ClassNameProperty', 'ControlTypeProperty', 'BoundingRectangleProperty') { $cache.Add([Windows.Automation.AutomationElement]::$p) }
      $cache.Push()
      $found = [Windows.Automation.AutomationElement]::FromHandle($h).FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition)
      $cache.Pop()
      $els = foreach ($e in $found) {
        $c = $e.Cached; $b = $c.BoundingRectangle
        if ($b.IsEmpty -or [double]::IsInfinity($b.Width) -or $b.Width -lt 1) { continue }
        [pscustomobject]@{ n = $c.Name; id = $c.AutomationId; c = $c.ClassName; t = $c.ControlType.ProgrammaticName -replace '^ControlType\.'
          x = [int]($b.X - $r.L); y = [int]($b.Y - $r.T); w = [int]$b.Width; h = [int]$b.Height }
      }
    } catch { "UIA failed on window ${n}: $_" | Out-File "$Out\error.txt" -Append }
    [pscustomobject]@{ file = "w$n.png"; title = [MapWin]::Title($h); printed = $ok; hwnd = [long]$h; client = @([MapWin]::Client($h)); w = $w; h = $ht; els = @($els); mpv = @([MapWin]::Mpv($h) | ForEach-Object { [pscustomobject]@{ x = $_[0]; y = $_[1]; w = $_[2]; h = $_[3] } }) }
  }
  ConvertTo-Json -InputObject @($all) -Depth 5 -Compress | Out-File "$Out\windows.json" -Encoding utf8
}
catch { "$_`n$($_.ScriptStackTrace)" | Out-File "$Out\error.txt" -Append }
