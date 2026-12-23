Import-Module G:\TestPC\TestPC.psm1 -WarningAction SilentlyContinue
function Ui([string]$Filter = '.', [string]$Not = '^\s+(Image|Thumb)') {
  Invoke-TestPC { Remove-Item C:\Test\ui.txt -ErrorAction SilentlyContinue }
  Start-TestApp conhost.exe '--headless powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File C:\Test\ui.ps1 -Match FileHub'
  Invoke-TestPC { $t = 0; while (!(Test-Path C:\Test\ui.txt) -and $t++ -lt 200) { Start-Sleep -Milliseconds 100 }; Get-Content C:\Test\ui.txt -Encoding UTF8 } | Where-Object { $_ -match $Filter -and $_ -notmatch $Not }
}
function At([string]$Pattern, [int]$Skip = 0) { $l = @(Ui $Pattern)[$Skip]; if ("$l" -notmatch '@(-?\d+),(-?\d+)') { throw "not on screen: $Pattern" }; [int]$Matches[1], [int]$Matches[2] }
function Press([string]$Pattern, [int]$Button = 1, [switch]$Double) { $p = At $Pattern; Invoke-TestClick $p[0] $p[1] -Button $Button -Double:$Double }
