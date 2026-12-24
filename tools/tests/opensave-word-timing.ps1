# input-check:ok  Real input, owner away only: times the FileHub strip under Word's Save As window (FileHub running, Word closed). Never presses Save. F12 is posted to Word, since a keyboard script may remap it. Jumps go to FileHub's own folder buttons and a "test" search.
$ErrorActionPreference = 'Stop'
if (!(Test-Path "$env:USERPROFILE\.claude\stepped-away")) { throw 'owner has not stepped away' }
Add-Type -AssemblyName System.Windows.Forms, UIAutomationClient, UIAutomationTypes
Add-Type @'
using System; using System.Text; using System.Collections.Generic; using System.Diagnostics; using System.Runtime.InteropServices;
public static class W { delegate bool P(IntPtr h, IntPtr l);
 [DllImport("user32.dll")] static extern bool EnumWindows(P p, IntPtr l); [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr w, P p, IntPtr l);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
 [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h); [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr h);
 [DllImport("user32.dll")] public static extern int GetDlgCtrlID(IntPtr h);
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow(); [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
 [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
 [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr SendMessageTimeoutW(IntPtr h, uint m, IntPtr w, StringBuilder l, uint f, uint t, out IntPtr r);
 [DllImport("user32.dll")] static extern IntPtr SendMessageTimeoutW(IntPtr h, uint m, IntPtr w, IntPtr l, uint f, uint t, out IntPtr r);
 [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y); [DllImport("user32.dll")] static extern void mouse_event(uint f,int x,int y,uint d,IntPtr e);
 [DllImport("user32.dll")] public static extern void keybd_event(byte k, byte s, uint f, IntPtr e);
 [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr c);
 public static void Click(int x,int y){ SetCursorPos(x,y); System.Threading.Thread.Sleep(30); mouse_event(2,0,0,0,IntPtr.Zero); mouse_event(4,0,0,0,IntPtr.Zero); }
 public static void Key(byte k){ keybd_event(k,0,0,IntPtr.Zero); keybd_event(k,0,2,IntPtr.Zero); }
 public static uint Pid(IntPtr h){ uint p; GetWindowThreadProcessId(h,out p); return p; }
 public static string Cls(IntPtr h){ var s=new StringBuilder(200); GetClassNameW(h,s,200); return s.ToString(); }
 public static List<IntPtr> Tops(){ var a=new List<IntPtr>(); EnumWindows((h,l)=>{ if(IsWindowVisible(h)) a.Add(h); return true;},IntPtr.Zero); return a; }
 public static List<IntPtr> Kids(IntPtr w){ var a=new List<IntPtr>(); EnumChildWindows(w,(h,l)=>{a.Add(h); return true;},IntPtr.Zero); return a; }
 public static string Text(IntPtr h){ var s=new StringBuilder(2000); IntPtr r; SendMessageTimeoutW(h,0x0D,(IntPtr)2000,s,2,1000,out r); return s.ToString(); }
 public static long Ping(IntPtr h){ var w=Stopwatch.StartNew(); IntPtr r; SendMessageTimeoutW(h,0,IntPtr.Zero,IntPtr.Zero,0,5000,out r); return w.ElapsedMilliseconds; } }
'@
[void][W]::SetProcessDpiAwarenessContext([IntPtr](-4))
$fh = [uint32](Get-Process FileHub | Select-Object -First 1).Id
function Until($sb, $ms = 8000) { $w = [Diagnostics.Stopwatch]::StartNew(); while ($w.ElapsedMilliseconds -lt $ms) { if (& $sb) { return $w.ElapsedMilliseconds }; Start-Sleep -Milliseconds 5 }; -1 }
function Dlg { foreach ($h in [W]::Tops()) { if ([W]::Cls($h) -eq '#32770' -and [W]::Pid($h) -eq $wp -and ([W]::Kids($h) | ? { [W]::Cls($_) -eq 'DUIViewWndClassName' })) { return $h } } }
function Strip { foreach ($h in [W]::Tops()) { if ([W]::Pid($h) -eq $fh -and [W]::Text($h) -eq 'FileHub Open and Save') { return $h } } }
function Crumb($d) { [W]::Text(([W]::Kids($d) | ? { [W]::Cls($_) -eq 'ToolbarWindow32' -and [W]::Cls([W]::GetParent($_)) -eq 'Breadcrumb Parent' } | Select-Object -First 1)) }
function El($h, $id) { [Windows.Automation.AutomationElement]::FromHandle($h).FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::AutomationIdProperty, $id))) }
# every input goes only to Word or FileHub
function Guard($want) {
  if ([W]::Pid([W]::GetForegroundWindow()) -in $wp, $fh) { return }
  [W]::Key(0x12); [void][W]::SetForegroundWindow($want); Start-Sleep -Milliseconds 300
  if ([W]::Pid([W]::GetForegroundWindow()) -notin $wp, $fh) { throw 'another program is in front: stopping' }
}
function ClickEl($h, $id) {
  $w = [Diagnostics.Stopwatch]::StartNew(); $e = El $h $id; if (!$e) { throw "no element $id" }; $r = $e.Current.BoundingRectangle
  $found = $w.ElapsedMilliseconds; Guard $h; [W]::Click([int]($r.X + $r.Width/2), [int]($r.Y + $r.Height/2)); $found
}
function Open-Save {
  Guard $main; if ([W]::GetForegroundWindow() -ne $main) { [W]::Key(0x12); [void][W]::SetForegroundWindow($main); Start-Sleep -Milliseconds 500 }
  $fg = [W]::GetForegroundWindow(); "  before F12: in front = $((Get-Process -Id ([W]::Pid($fg))).ProcessName) / $([W]::Cls($fg)); Word in front: $($fg -eq $main)"
  $edit = [W]::Kids($main) | Where-Object { [W]::Cls($_) -eq '_WwG' } | Select-Object -First 1; [void][W]::PostMessageW($edit, 0x100, [IntPtr]0x7B, [IntPtr]0x580001); [void][W]::PostMessageW($edit, 0x101, [IntPtr]0x7B, [IntPtr]0xC0580001L)
  Start-Sleep 2; $fg = [W]::GetForegroundWindow(); "  2 s after F12: in front = $((Get-Process -Id ([W]::Pid($fg))).ProcessName) / $([W]::Cls($fg)) '$([W]::Text($fg))'; save window: $([bool](Dlg))"
  $script:d = $null; $t = Until { $script:d = Dlg; $script:d } 20000
  $script:s = $null; $t2 = Until { $script:s = Strip; $script:s } 8000
  "  Save window after $t ms, strip $t2 ms after that"
  if (!$script:s) { throw 'no strip' }
}
function Close-Save { [void][W]::PostMessageW($d, 0x10, [IntPtr]::Zero, [IntPtr]::Zero); [void](Until { !(Dlg) }); Start-Sleep 1 }

$word = Start-Process winword.exe -ArgumentList '/w' -PassThru
$wp = [uint32]$word.Id
try {
  $main = $null; [void](Until { $script:main = [W]::Tops() | ? { [W]::Cls($_) -eq 'OpusApp' -and [W]::Pid($_) -eq $wp } | Select-Object -First 1; $script:main } 30000)
  if (!$main) { throw 'Word did not open' }
  Start-Sleep 6

  'ROUND 1 (first dialog): search box clicked the moment the strip shows'
  Open-Save
  $u = ClickEl $s 'StripSearch'; "  finding the box $u ms; keys after $(Until { [W]::GetForegroundWindow() -eq $s }) ms"
  if ([W]::GetForegroundWindow() -eq $s) {
    [W]::Key(0x54); "  first letter: list after $(Until { El $s 'Row0' }) ms"
    foreach ($k in 0x45, 0x53, 0x54) { Start-Sleep -Milliseconds 90; [W]::Key($k) }
    $w = [Diagnostics.Stopwatch]::StartNew(); $last = ""; $at = 0
    while ($w.ElapsedMilliseconds -lt 3000) { $r = El $s "Row0"; $txt = if ($r) { @($r.FindAll([Windows.Automation.TreeScope]::Subtree, [Windows.Automation.Condition]::TrueCondition) | % { $_.Current.Name }) -join " " } else { "" }; if ($txt -ne $last) { $last = $txt; $at = $w.ElapsedMilliseconds }; Start-Sleep -Milliseconds 15 }
    "  whole word: list last changed $at ms after the last letter; top row: $($last.Trim())"
    $before = Crumb $d; Guard $s; [W]::Key(0x0D); "  Enter: folder changed after $(Until { (Crumb $d) -ne $before }) ms -> $(Crumb $d)"
  }
  Start-Sleep 3; Close-Save

  'ROUND 2: how long each window takes to answer in the 4 s after the strip shows'
  Open-Save
  $sw = [Diagnostics.Stopwatch]::StartNew(); $ms = 0; $md = 0
  while ($sw.ElapsedMilliseconds -lt 4000) {
    $a = [W]::Ping($s); if ($a -gt 100) { "  strip busy $a ms at $($sw.ElapsedMilliseconds)" }; $ms = [Math]::Max($ms, $a)
    $b = [W]::Ping($d); if ($b -gt 100) { "  Word window busy $b ms at $($sw.ElapsedMilliseconds)" }; $md = [Math]::Max($md, $b)
    Start-Sleep -Milliseconds 20
  }
  "  worst: strip $ms ms, Word window $md ms"
  Close-Save

  'ROUND 3: folder button clicked the moment the strip shows, then again later'
  Open-Save
  foreach ($n in 1, 2) {
    $before = Crumb $d; $leaf = ($before -split '\\')[-1]
    $chip = 0..7 | ? { $e = El $s "Chip$_"; $e -and $e.Current.Name.Replace('__','_') -ne $leaf -and $before -notmatch ([regex]::Escape($e.Current.Name) + '$') } | Select-Object -First 1
    $u = ClickEl $s "Chip$chip"; "  click $n (Chip$chip): finding it $u ms; folder changed after $(Until { (Crumb $d) -ne $before }) ms -> $(Crumb $d)"
    Start-Sleep 3
  }
  Close-Save

  'ROUND 4: search box again, second try in the same Word'
  Open-Save; Start-Sleep 3
  $u = ClickEl $s 'StripSearch'; "  finding the box $u ms; keys after $(Until { [W]::GetForegroundWindow() -eq $s }) ms"
  if ([W]::GetForegroundWindow() -eq $s) { [W]::Key(0x54); "  first letter: list after $(Until { El $s 'Row0' }) ms"; [W]::Key(0x1B); "  Esc: keys back to Word after $(Until { [W]::GetForegroundWindow() -eq $d }) ms" }
  Close-Save
}
catch { "FAILED: $_" }
finally {
  if (Dlg) { Close-Save }
  if (!$word.HasExited) { [void]$word.CloseMainWindow(); Start-Sleep 3 }
  "Word closed: $($word.HasExited)"
}
