Import-Module ('G:', 'C:' | ForEach-Object { "$_\TestPC\TestPC.psm1" } | Where-Object { Test-Path $_ } | Select-Object -First 1) -WarningAction SilentlyContinue
function Ui([string]$Filter = '.', [string]$Not = '^\s+(Image|Thumb)') {
  Invoke-TestPC { Remove-Item C:\Test\ui.txt -ErrorAction SilentlyContinue }
  Start-TestApp conhost.exe '--headless powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File C:\Test\ui.ps1 -Match FileHub'
  Invoke-TestPC { $t = 0; while (!(Test-Path C:\Test\ui.txt) -and $t++ -lt 200) { Start-Sleep -Milliseconds 100 }; Get-Content C:\Test\ui.txt -Encoding UTF8 } | Where-Object { $_ -match $Filter -and $_ -notmatch $Not }
}
# waits for it: a list just shown, or just changed, can be missing from the screen's tree for a while
function At([string]$Pattern, [int]$Skip = 0) {
  $t = [Diagnostics.Stopwatch]::StartNew()
  do { $l = @(Ui $Pattern)[$Skip] } while ("$l" -notmatch '@(-?\d+),(-?\d+)' -and $t.Elapsed.TotalSeconds -lt 30 -and !(Start-Sleep -Milliseconds 500))
  if ("$l" -notmatch '@(-?\d+),(-?\d+)') { throw "not on screen: $Pattern" }; [int]$Matches[1], [int]$Matches[2] }
function Press([string]$Pattern, [int]$Button = 1, [switch]$Double) { $p = At $Pattern; Invoke-TestClick $p[0] $p[1] -Button $Button -Double:$Double }
# Until and Calm wait inside the test PC, in one call: asking it from here again and again costs most of a second each time.
# Until gives the block's answer as soon as there is one, nothing after $s seconds. The block runs there, so it can't see variables from here.
function Until([scriptblock]$b,[double]$s=20) { Invoke-TestPC { param($b,$s) $b=[scriptblock]::Create($b); $t=[Diagnostics.Stopwatch]::StartNew(); while ($true) { $v=& $b; if ($v -or $t.Elapsed.TotalSeconds -gt $s) { return $v }; Start-Sleep -Milliseconds 50 } } "$b",$s }
# FileHub has used no processor time and logged nothing for a moment (a playing video never gets there: 3 seconds at most)
function Calm([double]$s=3) { Invoke-TestPC { param($s) $t=[Diagnostics.Stopwatch]::StartNew(); $calm=0; $was=''; while ($calm -lt 300 -and $t.Elapsed.TotalSeconds -lt $s) { $now="$([int]((Get-Process FileHub -ErrorAction SilentlyContinue | Measure-Object CPU -Sum).Sum*30)) $(Get-ChildItem C:\Test\FileHub-Data\logs -Filter *.log -ErrorAction SilentlyContinue | ForEach-Object Length)"; if ($now -eq $was) { $calm+=50 } else { $calm=0; $was=$now }; Start-Sleep -Milliseconds 50 } } $s }
# hands-on helpers. Keys keeps a short pause: it's cheaper than asking whether it's done. A list just navigated to is sometimes missing from Ui for a while: take a picture and click by position then. Wait a second between Send-TestText and Enter.
function Keys([int[]]$k,[int]$ms=600) { Send-TestKeys $k; Start-Sleep -Milliseconds $ms }
function In([scriptblock]$b) { Invoke-TestPC $b }
# runs a line of PowerShell on the test PC's desktop (its clipboard, its windows)
function Desk([string]$line) { In { Remove-Item C:\Test\desk.done -ErrorAction SilentlyContinue }; $e=[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes("try { $line } finally { 'done' | Set-Content C:\Test\desk.done }")); Start-TestApp conhost.exe "--headless powershell.exe -STA -NoProfile -WindowStyle Hidden -EncodedCommand $e"; if (!(Until { Test-Path C:\Test\desk.done })) { throw "never finished on the desktop: $line" } }
function Has([string]$what,[bool]$ok,[string]$more='') { "$(if($ok){'ok  '}else{'FAIL'}) $what $more" }
function Log([string]$m,[int]$n=5) { Invoke-TestPC { param($m,$n) Get-Content C:\Test\FileHub-Data\logs\*.log -Encoding UTF8 | Select-String $m | Select-Object -Last $n | ForEach-Object Line } $m,$n }
# a folder, in a FileHub that is started or already running: both log a line
function Open([string]$p) { $n=[int](In { @(Get-Content C:\Test\FileHub-Data\logs\*.log -ErrorAction SilentlyContinue | Select-String 'Startup to idle|Launched by another program').Count })
  Start-TestApp C:\Test\FileHub.exe "`"$p`""
  if (!(Until ([scriptblock]::Create("@(Get-Content C:\Test\FileHub-Data\logs\*.log -ErrorAction SilentlyContinue | Select-String 'Startup to idle|Launched by another program').Count -gt $n")) 60)) { throw "FileHub didn't open $p" }; Calm }
