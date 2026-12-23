# inside the test PC, on its desktop: every top-level window and its named controls -> C:\Test\ui.txt
param([string]$Match = '.', [switch]$Loop)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type 'using System; using System.Runtime.InteropServices; public static class W { [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow(); [DllImport("user32.dll")] public static extern bool SetProcessDPIAware(); }'
[void][W]::SetProcessDPIAware()
$A = [System.Windows.Automation.AutomationElement]; $T = [System.Windows.Automation.TreeScope]; $all = [System.Windows.Automation.Condition]::TrueCondition
function Dump { $o = New-Object Collections.Generic.List[string]; $fg = [W]::GetForegroundWindow()
  foreach ($w in $A::RootElement.FindAll($T::Children, $all)) { try { $c = $w.Current; if ($c.IsOffscreen) { continue }
    $r = $c.BoundingRectangle; $p = (Get-Process -Id $c.ProcessId).ProcessName
    $o.Add("WINDOW$(if ($c.NativeWindowHandle -eq [int64]$fg) { ' (front)' }) [$p] '$($c.Name)' $($r.X),$($r.Y) $($r.Width)x$($r.Height)")
    if ($p -match $Match -and $p -ne 'explorer') { foreach ($e in $w.FindAll($T::Descendants, $all)) { $d = $e.Current; if (($d.Name -or $d.AutomationId) -and !$d.IsOffscreen) { $b = $d.BoundingRectangle; $o.Add("  $($d.ControlType.ProgrammaticName.Substring(12)) '$($d.Name)' #$($d.AutomationId) @$([int]($b.X + $b.Width/2)),$([int]($b.Y + $b.Height/2))") } } } } catch { } }
  $o }
Dump | Set-Content C:\Test\ui.tmp -Encoding UTF8; Move-Item C:\Test\ui.tmp C:\Test\ui.txt -Force
