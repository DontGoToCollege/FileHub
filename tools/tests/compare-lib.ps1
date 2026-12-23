$S="$env:TEMP\filehub-tests"
$r="$PSScriptRoot\..\.."
$T="$S\t"; $D="$S\data"
$env:FILEHUB_INSTANCE='lanecmp'; $env:FILEHUB_DATA=$D; $env:FILEHUB_LIBRARY="$PSScriptRoot\..\..\FileHub-Library"
$exe=(Get-ChildItem "$r\src\FileHub\bin\Debug" -Recurse -Filter FileHub.exe | Select-Object -First 1).FullName
Add-Type @'
using System; using System.Runtime.InteropServices;
public class FG { [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow(); [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint p); 
 public static uint Pid() { uint p; GetWindowThreadProcessId(GetForegroundWindow(), out p); return p; } }
'@
function New-Data($asleep) {
  Remove-Item $D -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory -Force $D,$T | Out-Null
  $j=@{ Index=@{ IndexAllFixedDrives=$false; Roots=@($T); ContentIndexing=$false }; General=@{ HubHotkey='' }; StartMenu=@{ ReplaceWinKey=$false; ReplaceWinE=$false } } | ConvertTo-Json -Depth 5
  [IO.File]::WriteAllText("$D\settings.json",$j)
}
function Start-Copy([string[]]$more) { $script:p=Start-Process $exe -ArgumentList (@('--test','--tray')+@($more | Where-Object { $_ })) -PassThru -WindowStyle Hidden; Start-Sleep 4 }
function Send-Copy([string[]]$a,$ms=900) { Start-Process $exe -ArgumentList (@('--test')+$a) -Wait -WindowStyle Hidden; Start-Sleep -Milliseconds $ms; if ([FG]::Pid() -eq $script:p.Id) { "!! took the foreground: $a" } }
function Stop-Copy { Start-Process $exe -ArgumentList '--test','--exit' -Wait -WindowStyle Hidden; if (-not $script:p.WaitForExit(15000)) { "still running, killing own pid $($script:p.Id)"; Stop-Process -Id $script:p.Id -Force } }
function Show-Log($pat) { Get-ChildItem "$D\logs" -Filter *.log | Sort-Object LastWriteTime | ForEach-Object { Get-Content $_.FullName } | Select-String $pat | Select-Object -Last 40 | ForEach-Object { $_.Line } }
