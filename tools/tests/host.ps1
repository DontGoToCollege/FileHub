Import-Module G:\TestPC\TestPC.psm1 -WarningAction SilentlyContinue
function Ui([string]$Filter = '.', [string]$Not = '^\s+(Image|Thumb)') {
  Invoke-TestPC { Remove-Item C:\Test\ui.txt -ErrorAction SilentlyContinue }
  Start-TestApp conhost.exe '--headless powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File C:\Test\ui.ps1 -Match FileHub'
  Invoke-TestPC { $t = 0; while (!(Test-Path C:\Test\ui.txt) -and $t++ -lt 200) { Start-Sleep -Milliseconds 100 }; Get-Content C:\Test\ui.txt -Encoding UTF8 } | Where-Object { $_ -match $Filter -and $_ -notmatch $Not }
}
function At([string]$Pattern, [int]$Skip = 0) { $l = @(Ui $Pattern)[$Skip]; if ("$l" -notmatch '@(-?\d+),(-?\d+)') { throw "not on screen: $Pattern" }; [int]$Matches[1], [int]$Matches[2] }
function Press([string]$Pattern, [int]$Button = 1, [switch]$Double) { $p = At $Pattern; Invoke-TestClick $p[0] $p[1] -Button $Button -Double:$Double }
# hands-on helpers. A list just navigated to is sometimes missing from Ui for a while: take a picture and click by position then. Wait a second between Send-TestText and Enter.
function Keys([int[]]$k,[int]$ms=600) { Send-TestKeys $k; Start-Sleep -Milliseconds $ms }
function In([scriptblock]$b) { Invoke-TestPC $b }
# runs a line of PowerShell on the test PC's desktop (its clipboard, its windows)
function Desk([string]$line) { $e=[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($line)); Start-TestApp conhost.exe "--headless powershell.exe -STA -NoProfile -WindowStyle Hidden -EncodedCommand $e"; Start-Sleep 3 }
function Has([string]$what,[bool]$ok,[string]$more='') { "$(if($ok){'ok  '}else{'FAIL'}) $what $more" }
function Log([string]$m,[int]$n=5) { Invoke-TestPC { param($m,$n) Get-Content C:\Test\FileHub-Data\logs\*.log -Encoding UTF8 | Select-String $m | Select-Object -Last $n | ForEach-Object Line } $m,$n }
function Open([string]$p) { Start-TestApp C:\Test\FileHub.exe "`"$p`""; Start-Sleep 3 }
