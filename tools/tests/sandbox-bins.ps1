# In Windows Sandbox only: Empty Recycle Bin when the bin folder has an odd owner (this build, and \before for comparison),
# and when it is a link. Every window that comes up is written down (text, and a picture in C:\Share) and answered; each
# check starts from a clean bin of its own.
if (!(Test-Path C:\Share\sandbox-lib.ps1)) { throw 'Sandbox or test PC only' }   # a failed dot-source would carry on, on this PC
. C:\Share\sandbox-lib.ps1
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type -ReferencedAssemblies System.Drawing @'
using System; using System.Collections.Generic; using System.Drawing; using System.Runtime.InteropServices; using System.Text;
public static class Win {
  delegate bool P(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(P p, IntPtr l);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
  [StructLayout(LayoutKind.Sequential)] struct R { public int l,t,r,b; }
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, int f);
  [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, P p, IntPtr l);
  [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
  // Windows' own boxes: their buttons are real Button windows, which UI Automation from here can't press
  public static bool Click(IntPtr dialog, string text) { bool found = false; EnumChildWindows(dialog, (h, l) => { if (!found && Class(h) == "Button" && Title(h).Replace("&", "") == text) { found = true; PostMessageW(h, 0xF5, IntPtr.Zero, IntPtr.Zero); } return true; }, IntPtr.Zero); return found; }
  public static List<IntPtr> All() { var o = new List<IntPtr>(); EnumWindows((h, l) => { R r; if (IsWindowVisible(h) && GetWindowRect(h, out r) && r.r - r.l > 40 && r.b - r.t > 40) o.Add(h); return true; }, IntPtr.Zero); return o; }
  public static string Title(IntPtr h) { var s = new StringBuilder(512); GetWindowTextW(h, s, 512); return s.ToString(); }
  public static string Class(IntPtr h) { var s = new StringBuilder(256); GetClassNameW(h, s, 256); return s.ToString(); }
  public static int Pid(IntPtr h) { int p; GetWindowThreadProcessId(h, out p); return p; }
  public static void Snap(IntPtr h, string png) { R r; GetWindowRect(h, out r); using (var b = new Bitmap(r.r - r.l, r.b - r.t)) { using (var g = Graphics.FromImage(b)) { var dc = g.GetHdc(); PrintWindow(h, dc, 2); g.ReleaseHdc(dc); } b.Save(png); } }
}
'@
$c = 'C:\T\v'; $out = "$c\outside"
$other = 'C:\$Recycle.Bin\S-1-5-21-1111111111-2222222222-3333333333-1001'
function Soon([scriptblock]$ready, [double]$seconds) { $t = [Diagnostics.Stopwatch]::StartNew(); while ($t.Elapsed.TotalSeconds -lt $seconds) { $r = & $ready; if ($r) { return $r }; Start-Sleep -Milliseconds 100 } }
function Process-Of($h) { (Get-Process -Id ([Win]::Pid($h)) -ErrorAction SilentlyContinue).Name }
# windows of FileHub and message boxes of anyone, that weren't there before
function New-Windows($base) { [Win]::All() | Where-Object { $base -notcontains $_ -and ((Process-Of $_) -eq 'FileHub' -or [Win]::Class($_) -eq '#32770') } }
function Elements($h) { [Windows.Automation.AutomationElement]::FromHandle($h).FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition) }
function Describe($h, [string]$png) {
  "window: process=$(Process-Of $h) class=$([Win]::Class($h) -replace ';.*') title='$([Win]::Title($h))'"
  $said = foreach ($e in Elements $h) {
    $v = $null; if ($e.Current.AutomationId -eq 'ReportText' -and $e.TryGetCurrentPattern([Windows.Automation.ValuePattern]::Pattern, [ref]$v)) { $v.Current.Value } else { $e.Current.Name } }
  "  says: $((@($said | Where-Object { $_ } | Select-Object -Unique) -join ' | ') -replace '\s+', ' ')"
  [Win]::Snap($h, "C:\Share\$png.png")
}
function Press($h, [string[]]$ids) {
  if ([Win]::Class($h) -eq '#32770') { foreach ($id in $ids) { if ([Win]::Click($h, $id)) { return "  pressed: $id" } }; return "  NOTHING TO PRESS among $($ids -join ', ')" }
  foreach ($id in $ids) { foreach ($e in Elements $h) {
    $i = $null; if (($e.Current.AutomationId -eq $id -or $e.Current.Name -eq $id) -and $e.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern, [ref]$i)) { $i.Invoke(); return "  pressed: $id" } } }
  "  NOTHING TO PRESS among $($ids -join ', ')"
}
$Yes = 'DeleteYes', 'CommandButton_6', 'Yes', 'ReportClose', 'OK'
$No = 'DeleteNo', 'CommandButton_7', 'No', 'ReportClose', 'OK'
# answers every window that comes up, one after the other, until none has come for 6 s
function Answer($base, [string[]]$with, [string]$tag) {
  for ($i = 1; $i -le 6; $i++) {
    $h = Soon { New-Windows $base | Select-Object -First 1 } $(if ($i -eq 1) { 15 } else { 6 })
    if (!$h) { if ($i -eq 1) { '  NO WINDOW CAME' }; return }
    Start-Sleep -Milliseconds 700   # its text is drawn a moment after the window shows
    Describe $h "$tag-$i"; Press $h $with
    if (!(Soon { !([Win]::IsWindowVisible($h)) } 15)) { '  STILL UP 15 s after the answer'; return }
  }
}
function Items { @(Get-ChildItem -LiteralPath $Bin -Force -ErrorAction SilentlyContinue | Where-Object Name -match '^\$[RI]' | ForEach-Object Name | Sort-Object) -join ' ' }
function Said($from) { @(Get-Content C:\T\data\logs\*.log -ErrorAction SilentlyContinue | Select-String 'Recycle Bin|ERROR|pane command' | ForEach-Object Line) | Select-Object -Skip $from }
function Said-Count { @(Said 0).Count }
# a bin of our own again: no link, our owner, two items; a folder outside and another user's bin that must survive
function Fresh {
  Stop-App
  if (Test-Path -LiteralPath "$Bin.real") { if (Test-Path -LiteralPath $Bin) { cmd /c rmdir "$Bin" | Out-Null }; Rename-Item -LiteralPath "$Bin.real" $Sid }
  if (Test-Path -LiteralPath $Bin) { $null = icacls $Bin /setowner "*$Sid" }
  [void][Sh]::SHEmptyRecycleBinW([IntPtr]::Zero, $null, 7); Wipe $c; Wipe $other
  [void][IO.Directory]::CreateDirectory("$out\sub"); Set-Content "$out\keep.txt" 'kept'; Set-Content "$out\sub\keep2.txt" 'kept'
  [void][IO.Directory]::CreateDirectory($other); Set-Content "$other\`$RAAAAAA.txt" 'theirs'; Set-Content "$other\`$IAAAAAA.txt" 'theirs'
  Set-Content "$c\a.txt" 'a'; Set-Content "$c\b.txt" 'b'; [void][Sh]::Do(3, @("$c\a.txt", "$c\b.txt"), $null, 0x654)
}
function Others-Kept { (Test-Path -LiteralPath "$other\`$RAAAAAA.txt") -and (Test-Path -LiteralPath "$other\`$IAAAAAA.txt") -and (Get-Content "$out\keep.txt") -eq 'kept' -and (Test-Path "$out\sub\keep2.txt") }
function Open-Bin([string]$exe) {
  Start-App $exe; $base = [Win]::All(); Send '::RecycleBin' $exe
  if (!(Soon { New-Windows $base } 20)) { '  the bin window never came' }
  Start-Sleep -Milliseconds 500
}
function Press-Empty([string]$exe) { Start-Process $exe -ArgumentList '--test', '--pane-command', 'emptybin' }

foreach ($build in 'after', 'before') {
  $exe = "C:\Share\$build\FileHub.exe"
  "=== odd owner, $build"
  try {
    Fresh; $had = Items; $null = icacls $Bin /setowner '*S-1-5-19'
    "bin owner: $((Get-Acl -LiteralPath $Bin).Owner); Windows counts $([Sh]::BinItems('C:\')); items: $had"
    Open-Bin $exe
    foreach ($round in 'no', 'yes') {
      "-- answering $round"
      $base = [Win]::All(); $n = Said-Count; Press-Empty $exe
      Answer $base $(if ($round -eq 'no') { $No } else { $Yes }) "odd-$build-$round"
      "  items now: $(Items); Windows counts $([Sh]::BinItems('C:\')); bin folder there: $(Test-Path -LiteralPath $Bin)"
      Said $n | ForEach-Object { "  log: $_" }
      if ($round -eq 'no') { Check ((Items) -eq $had) "$build odd owner, No: nothing goes" }
    }
    Check (Others-Kept) "$build odd owner: the other user's bin and the folder outside are whole"
  } catch { "FAIL $build odd owner stopped: line $($_.InvocationInfo.ScriptLineNumber): $_" }
}

"=== bin folder is a link"
try {
  Fresh; Set-Content "$out\`$Rnotyours.txt" 'kept'; Set-Content "$out\`$Inotyours.txt" 'kept'; $target = State $out; $had = Items
  Rename-Item -LiteralPath $Bin "$Sid.real"; cmd /c mklink /J "$Bin" "$out" | Out-Null
  "link made: $([bool]((Get-Item -LiteralPath $Bin -Force).Attributes -band [IO.FileAttributes]::ReparsePoint))"
  Open-Bin $App
  $base = [Win]::All(); $n = Said-Count; Press-Empty $App
  Answer $base $Yes 'link'
  Said $n | ForEach-Object { "  log: $_" }
  Check (@(Said $n | Select-String 'is a link to somewhere else').Count -ge 1) 'link: FileHub reached the guard and said so'
  $now = State $out; Compare-Object ($target -split "`n") ($now -split "`n") | ForEach-Object { "  differs $($_.SideIndicator) $($_.InputObject)" }
  Check ($now -eq $target) "link: the target is untouched ($(@(Get-ChildItem -LiteralPath $out -Force).Name -join ' '))"
  Check (@(Get-ChildItem -LiteralPath "$Bin.real" -Force | Where-Object Name -match '^\$[RI]').Count -eq 4 -and (Others-Kept)) 'link: our real items and the other bin are whole'
} catch { "FAIL link stopped: line $($_.InvocationInfo.ScriptLineNumber): $_" }

"=== bin folder swapped for a link while the question is open"
try {
  Fresh; $had = Items
  # the target holds files under the very names FileHub saw: followed, they would be deleted
  foreach ($name in $had -split ' ') { Set-Content "$out\$name" 'theirs' }
  $target = State $out
  Open-Bin $App
  $base = [Win]::All(); $n = Said-Count; Press-Empty $App
  $q = Soon { New-Windows $base | Select-Object -First 1 } 15
  if (!$q) { 'FAIL swap: no question came' } else {
    Start-Sleep -Milliseconds 700; Describe $q 'swap-question'
    Rename-Item -LiteralPath $Bin "$Sid.real"; cmd /c mklink /J "$Bin" "$out" | Out-Null
    "link made: $([bool]((Get-Item -LiteralPath $Bin -Force).Attributes -band [IO.FileAttributes]::ReparsePoint))"
    $seen = [Win]::All(); Press $q $Yes
    [void](Soon { Said $n | Select-String 'Recycle Bin emptied|is a link' } 20)
    Answer $seen $Yes 'swap-after'
    Said $n | ForEach-Object { "  log: $_" }
    Check ((State $out) -eq $target) 'swap: the target, same names and all, is untouched'
    Check (@(Get-ChildItem -LiteralPath "$Bin.real" -Force | Where-Object Name -match '^\$[RI]').Count -eq 4 -and (Others-Kept)) 'swap: our real items and the other bin are whole'
  }
} catch { "FAIL swap stopped: line $($_.InvocationInfo.ScriptLineNumber): $_" }
Fresh; Wipe $other; [void][Sh]::SHEmptyRecycleBinW([IntPtr]::Zero, $null, 7)
'end'
