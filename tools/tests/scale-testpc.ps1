# Fits any scaling, on a test PC (1920x1080): the published exe at 100, 150 and 175% (200% is only looked at). Extra large icons 6 across
# in a maximized window (5 at 175%), the folder window (its saved place is 2500x1600, off every screen) and the Hub inside the work area, no
# buttons on top of each other at the narrowest window. The scaling is changed live with the DisplayConfig call Settings itself uses.
#   scale-testpc.ps1 [-Exe <FileHub.exe>] [-Shots <folder>] [-Scales 175,200]     one picture per scaling: maximized, narrow / saved place, Hub
# -Guest is the half that runs inside the test PC, on its desktop, one step at a time. It starts nothing: FileHub is started from here.
param([switch]$Guest, [string]$Step, [int]$Percent, [string]$Exe = "$PSScriptRoot\..\..\dist\test\FileHub.exe", [string]$Shots = "$env:TEMP\FileHub-scale", [int[]]$Scales = @(100, 150, 175, 200))
$ErrorActionPreference = 'Stop'

if (!$Guest) {
  Import-Module ('G:', 'C:' | ForEach-Object { "$_\TestPC\TestPC.psm1" } | Where-Object { Test-Path $_ } | Select-Object -First 1) -WarningAction SilentlyContinue
  if (!(Get-Command Enter-TestPC -ErrorAction SilentlyContinue)) { 'CANNOT TEST: no test PC on this computer'; exit 1 }
  if (!(Test-Path -LiteralPath $Exe)) { "CANNOT TEST: no $Exe"; exit 1 }
  $mine = $false
  try { [void](Get-TestVM) } catch { Enter-TestPC 'FileHub scale check'; $mine = $true }
  try {
    & "$PSScriptRoot\on-testpc.ps1" -With scale-testpc.ps1 -Exe $Exe
    Invoke-TestPC { Remove-Item C:\Test\scale.txt, C:\Test\scale-*.png -ErrorAction SilentlyContinue }
    $app = 'C:\Test\FileHub.exe'
    function Invoke-Step([string]$step, [int]$s) {
      Invoke-TestPC { Remove-Item C:\Test\step.done -ErrorAction SilentlyContinue }
      Start-TestApp conhost.exe "--headless powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Test\scale-testpc.ps1 -Guest -Step $step -Percent $s"
      # short calls, asked again when one fails: a long one lost its session in the middle of a run
      $t = [Diagnostics.Stopwatch]::StartNew(); $r = $null
      while (!$r -and $t.Elapsed.TotalSeconds -lt 150) { try { $r = Invoke-TestPC { Get-Content C:\Test\step.done -ErrorAction SilentlyContinue } } catch { }; if (!$r) { Start-Sleep -Milliseconds 500 } }
      if (!$r) { throw "step $step at $s% never finished" }
      "$r"
    }
    $stopped = $null
    try {
      foreach ($s in $Scales) {
        if ((Invoke-Step setup $s) -ne 'go') { if ($s -ne 200) { break }; continue }
        Start-TestApp $app 'C:\Work\pics'
        $next = Invoke-Step window $s
        if ($next -eq 'stop') { break }
        if ($next -eq 'go') { Start-TestApp $app '--hub' }
        [void](Invoke-Step hub $s)
        Start-TestApp $app '--exit'
        Invoke-TestPC { $t = [Diagnostics.Stopwatch]::StartNew(); while ((Get-Process FileHub -ErrorAction SilentlyContinue) -and $t.Elapsed.TotalSeconds -lt 20) { Start-Sleep -Milliseconds 200 }; Stop-Process -Name FileHub -Force -ErrorAction SilentlyContinue }
      }
    }
    catch { $stopped = "$_" }
    $said = @(Invoke-TestPC { Get-Content C:\Test\scale.txt -Encoding UTF8 -ErrorAction SilentlyContinue })
    if ($stopped) { $said += "FAIL $stopped" }
    $said
    [void][IO.Directory]::CreateDirectory($Shots)
    foreach ($n in @(Invoke-TestPC { (Get-ChildItem C:\Test\scale-*.png).Name })) {
      [IO.File]::WriteAllBytes("$Shots\$n", [byte[]](Invoke-TestPC { param($n) , [IO.File]::ReadAllBytes("C:\Test\$n") } $n)); "picture: $Shots\$n" }
  }
  finally { if ($mine) { Exit-TestPC } }
  if ($said -match '^CANNOT TEST') { exit 1 }
  $bad = @($said -match '^FAIL').Count + [int](!($said -match '^ok')); "SCALE: $bad bad"; exit [int]($bad -gt 0)
}

# ------------------------------------------------------------------ inside the test PC, on its desktop
function Say([string]$m) { Add-Content C:\Test\scale.txt $m -Encoding UTF8 }
$next = 'go'
try {
  Add-Type -AssemblyName System.Drawing, UIAutomationClient, UIAutomationTypes
  Add-Type @'
using System; using System.Runtime.InteropServices; using System.Text;
public static class S {
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  delegate bool Each(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr c);
  [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint f, out uint p, out uint m);
  [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint f, ref uint p, byte[] paths, ref uint m, byte[] modes, IntPtr t);
  [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(byte[] p);
  [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(byte[] p);
  [DllImport("user32.dll")] static extern bool EnumWindows(Each e, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int w, int t, uint f);
  [DllImport("user32.dll")] public static extern bool SystemParametersInfo(int a, int p, ref RECT r, int f);
  [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
  [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int n);
  static byte[] Packet(int type, int size) {
    uint np, nm; GetDisplayConfigBufferSizes(2, out np, out nm); var paths = new byte[72 * np]; var modes = new byte[64 * nm];
    if (QueryDisplayConfig(2, ref np, paths, ref nm, modes, IntPtr.Zero) != 0 || np == 0) throw new Exception("no display path");
    var p = new byte[size]; BitConverter.GetBytes(type).CopyTo(p, 0); BitConverter.GetBytes(size).CopyTo(p, 4); Array.Copy(paths, 0, p, 8, 12); return p; }
  // "" when set, else why not
  public static string Scale(int percent) {
    int[] all = { 100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500 };
    var g = Packet(-3, 32); if (DisplayConfigGetDeviceInfo(g) != 0) return "Windows doesn't say which scalings the display takes";
    int min = BitConverter.ToInt32(g, 20), max = BitConverter.ToInt32(g, 28), rel = Array.IndexOf(all, percent) + min;
    if (rel > max) return "the display only offers up to " + all[max - min] + "%";
    var s = Packet(-4, 24); BitConverter.GetBytes(rel).CopyTo(s, 20);
    return DisplayConfigSetDeviceInfo(s) == 0 ? "" : "Windows refused the change"; }
  public static IntPtr Find(int pid, string starts) { IntPtr found = IntPtr.Zero; EnumWindows((h, l) => { int p; GetWindowThreadProcessId(h, out p); var t = new StringBuilder(256); GetWindowTextW(h, t, 256);
    if (p == pid && IsWindowVisible(h) && t.ToString().StartsWith(starts)) { found = h; return false; } return true; }, IntPtr.Zero); return found; }
}
'@
  [void][S]::SetProcessDpiAwarenessContext([IntPtr]-4)
  $s = $Percent; $required = $s -ne 200; $script:last = ''

  function Wait-For([scriptblock]$What, [int]$Seconds = 30) { $t = [Diagnostics.Stopwatch]::StartNew(); while ($t.Elapsed.TotalSeconds -lt $Seconds) { $r = & $What; if ($r) { return $r }; Start-Sleep -Milliseconds 100 } }
  # the window as seen: without the invisible resize border
  function Bounds([IntPtr]$h) { $r = New-Object S+RECT; [void][S]::DwmGetWindowAttribute($h, 9, [ref]$r, 16); $r }
  # what sits in a list that scrolls up and down and is itself on the screen can be reached, also while scrolled out of sight
  function Scrollable([IntPtr]$h, $w) { $in = @{}; $can = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::IsScrollPatternAvailableProperty), $true
    foreach ($p in [Windows.Automation.AutomationElement]::FromHandle($h).FindAll('Descendants', $can)) { try { $r = $p.Current.BoundingRectangle
          if ($p.GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern).Current.VerticallyScrollable -and $r.Top -ge $w.T - 2 -and $r.Bottom -le $w.B + 2) {
            foreach ($x in $p.FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition)) { $in[$x.GetRuntimeId() -join '.'] = $true } } } catch { } }
    $in }
  function Elements([IntPtr]$h, [string[]]$types, $skip = @{}) { foreach ($e in [Windows.Automation.AutomationElement]::FromHandle($h).FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition)) { try { $c = $e.Current
        if (!$c.IsOffscreen -and !$skip[$e.GetRuntimeId() -join '.'] -and $types -contains $c.ControlType.ProgrammaticName.Substring(12) -and $c.BoundingRectangle.Width -gt 1) { $c } } catch { } } }
  function TopRow([IntPtr]$h) { $t = @(Elements $h 'Text' | Where-Object { $_.Name -match '^p\d\d\.png$' }); if (!$t) { return 0 }
    $y = ($t | ForEach-Object { $_.BoundingRectangle.Y } | Measure-Object -Minimum).Minimum; @($t | Where-Object { $_.BoundingRectangle.Y -lt $y + 8 }).Count }
  # the same window and row twice running, a moment apart: it has finished laying out
  function Settle([IntPtr]$h) { [void](Wait-For { Start-Sleep -Milliseconds 700; $r = Bounds $h; $now = "$($r.L) $($r.T) $($r.R) $($r.B) $(TopRow $h)"; $same = $now -eq $script:last; $script:last = $now; $same } 15) }
  function Check($ok, [string]$m) { Say "$(if ($ok) { 'ok  ' } elseif ($required) { 'FAIL' } else { 'note' }) ${s}%: $m" }
  # The window may hang its 8 DIP resize frame off the sides and bottom (the app allows it); no button or box may leave the work area.
  # A maximized window's frame is where Windows puts it, so only the buttons count there.
  function Inside([string]$what, [IntPtr]$h, [switch]$Maximized) { $r = Bounds $h; $w = New-Object S+RECT; [void][S]::SystemParametersInfo(0x30, 0, [ref]$w, 0); $f = 8 * $s / 100 + 2
    $ok = $Maximized -or ($r.L -ge $w.L - $f -and $r.T -ge $w.T - 2 -and $r.R -le $w.R + $f -and $r.B -le $w.B + $f)
    $cut = @(Elements $h 'Button', 'Edit', 'CheckBox' (Scrollable $h $w) | Where-Object { $b = $_.BoundingRectangle; $b.Left -lt $w.L - 2 -or $b.Top -lt $w.T - 2 -or $b.Right -gt $w.R + 2 -or $b.Bottom -gt $w.B + 2 } | ForEach-Object { "$($_.Name)$($_.AutomationId)" })
    Check ($ok -and !$cut) "$what inside the work area: window $($r.L),$($r.T)-$($r.R),$($r.B), work area $($w.L),$($w.T)-$($w.R),$($w.B), controls outside it: $(if ($cut) { $cut -join ', ' } else { 'none' })" }
  # the whole screen into one quarter of the sheet put together at the end
  function Shot([int]$at) { $b = New-Object Drawing.Bitmap ([S]::GetSystemMetrics(0)), ([S]::GetSystemMetrics(1)); $g = [Drawing.Graphics]::FromImage($b); $g.CopyFromScreen(0, 0, 0, 0, $b.Size); $g.Dispose(); $b.Save("C:\Test\q$at.png"); $b.Dispose() }

  if ($Step -eq 'setup') {
    foreach ($d in 'C:\Work\pics', 'C:\Test\FileHub-Data') { [void][IO.Directory]::CreateDirectory($d) }
    if (!(Test-Path C:\Work\pics\p14.png)) { foreach ($i in 1..14) { $b = New-Object Drawing.Bitmap 800, 600; $g = [Drawing.Graphics]::FromImage($b); $g.Clear([Drawing.Color]::FromArgb(40 + 15 * $i, 90, 250 - 15 * $i))
      $g.DrawRectangle((New-Object Drawing.Pen ([Drawing.Color]::White), 8), 4, 4, 792, 592); $g.DrawString("$i", (New-Object Drawing.Font 'Segoe UI', 160), [Drawing.Brushes]::White, 200, 150); $g.Dispose(); $b.Save(('C:\Work\pics\p{0:D2}.png' -f $i)); $b.Dispose() } }
    $why = [S]::Scale($s)
    if ($why) { if ($required) { Say "CANNOT TEST: ${s}%: $why" } else { Say "note ${s}%: not looked at, $why" }; $next = 'skip' }
    else {
      Start-Sleep 3   # Explorer redraws its taskbar, which changes the work area
      '{"Index":{"IndexAllFixedDrives":false,"Roots":["C:\\Work"],"ContentIndexing":false,"MetadataIndexing":false,"ThumbnailCaching":false,"PictureText":false,"GetLibrary":false},"General":{"HubHotkey":"","StartWithWindows":false,"KeepUpToDate":false},"StartMenu":{"ReplaceWinKey":false,"ReplaceWinE":false},"Taskbar":{"Enabled":false},"Explorer":{"OpenFoldersInFileHub":false,"DefaultView":"ExtraLargeIcons","RestoreTabs":false,"LastWindow":{"Left":-4000,"Top":-3000,"Width":2500,"Height":1600,"Maximized":false}}}' | Set-Content C:\Test\FileHub-Data\settings.json -Encoding ascii
    }
  }

  if ($Step -eq 'window') {
    $win = Wait-For { $p = Get-Process FileHub -ErrorAction SilentlyContinue | Select-Object -First 1; if ($p) { $h = [S]::Find($p.Id, 'pics'); if ($h -ne [IntPtr]::Zero) { $h } } } 90
    if (!$win) { Check $false 'no folder window came'; $next = 'skip' }
    else {
      if (!(Wait-For { TopRow $win })) { Check $false 'no pictures in the folder window' }
      Settle $win
      $dpi = [S]::GetDpiForWindow($win)
      if ($dpi -ne 96 * $s / 100) { Say "CANNOT TEST: ${s}%: the scaling didn't take effect (the window is at $dpi dpi)"; $next = 'stop' }
      else {
        Inside 'folder window, saved place 2500x1600 off screen,' $win; Shot 2
        [void][S]::ShowWindow($win, 3); Settle $win
        $n = TopRow $win; $want = if ($s -ge 175) { 5 } else { 6 }
        Check ($n -ge $want) "Extra large icons maximized: $n across (at least $want)"
        Inside 'maximized folder window' $win -Maximized; Shot 0
        [void][S]::ShowWindow($win, 9); [void][S]::SetWindowPos($win, [IntPtr]::Zero, 0, 0, 200, [int](520 * $s / 100), 0x14); Settle $win   # 200 wide: it stops at its smallest
        $r = Bounds $win
        $b = @(Elements $win 'Button', 'Edit', 'ComboBox', 'CheckBox')
        $over = @(for ($i = 0; $i -lt $b.Count; $i++) { for ($j = $i + 1; $j -lt $b.Count; $j++) {
              $p = $b[$i].BoundingRectangle; $q = $b[$j].BoundingRectangle; $x = [Windows.Rect]::Intersect($p, $q)
              if ($x.IsEmpty -or $x.Width -le 2 -or $x.Height -le 2) { continue }
              $pin = $p; $pin.Inflate(2, 2); $qin = $q; $qin.Inflate(2, 2)
              if (!$pin.Contains($q) -and !$qin.Contains($p)) { "'$($b[$i].Name)$($b[$i].AutomationId)' and '$($b[$j].Name)$($b[$j].AutomationId)'" } } })
        $out = @($b | Where-Object { $_.BoundingRectangle.Right -gt $r.R + 2 } | ForEach-Object { "$($_.Name)$($_.AutomationId)" })
        Check ($b.Count -ge 5 -and !$over) "narrow window $($r.R - $r.L) px: $($b.Count) buttons, on top of each other: $(if ($over) { $over -join '; ' } else { 'none' })"
        Check (!$out) "narrow window: buttons past its right edge: $(if ($out) { $out -join ', ' } else { 'none' })"
        Shot 1
      }
    }
  }

  if ($Step -eq 'hub') {
    $id = (Get-Process FileHub -ErrorAction SilentlyContinue | Select-Object -First 1).Id
    if ($id) {
      $hub = Wait-For { $h = [S]::Find($id, 'File Hub'); if ($h -ne [IntPtr]::Zero) { $h } }
      if (!$hub) { Check $false 'the Hub never opened' } else { Settle $hub; Inside 'Hub' $hub; Shot 3 }
    }
    $sheet = New-Object Drawing.Bitmap 1920, 1080; $g = [Drawing.Graphics]::FromImage($sheet); $g.InterpolationMode = 'HighQualityBicubic'
    foreach ($at in 0..3) { if (Test-Path "C:\Test\q$at.png") { $q = [Drawing.Image]::FromFile("C:\Test\q$at.png"); $g.DrawImage($q, ($at % 2) * 960, [Math]::Floor($at / 2) * 540, 960, 540); $q.Dispose(); Remove-Item "C:\Test\q$at.png" } }
    $g.Dispose(); $sheet.Save("C:\Test\scale-$s.png"); $sheet.Dispose()
  }
}
catch { Say "FAIL ${Percent}%: the step $Step stopped: $_ (line $($_.InvocationInfo.ScriptLineNumber))" }
Set-Content C:\Test\step.done $next
