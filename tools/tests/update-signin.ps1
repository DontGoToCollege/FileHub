# On the host, with a test PC borrowed and "on-testpc.ps1 -With hands-guest.ps1, update-signin-guest.ps1" run: an update installed as the owner would
# get it. FileHub's own logon task starts it at a real sign-in (the test PC is restarted and signs in by itself) with a new version waiting: that one
# must be running afterwards, with its taskbar and as Windows' program for folders. Then a new version that can't start: the old one is back.
# Then a drive that fills up around the download.
#   update-signin.ps1 [-Only signin,full]
param([string[]]$Only = @('signin', 'full'))
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\host.ps1"; . "$PSScriptRoot\update-build.ps1"
$script:bad = 0
function Must([string]$What, $Ok, [string]$More = '') { if (!$Ok) { $script:bad++ }; Has $What ([bool]$Ok) $(if ($Ok) { '' } else { $More }) }
function Restart-Guest { $vm = Get-TestVM; Stop-VM $vm -Force -WarningAction SilentlyContinue; Start-VM $vm; $until = (Get-Date).AddSeconds(300)
  while ($true) { try { Invoke-TestPC { [void](Get-Process explorer -ErrorAction Stop) } -ErrorAction Stop; break } catch { if ((Get-Date) -gt $until) { throw "didn't come up: $_" }; Start-Sleep 2 } } }
# what stands in C:\Fh and what runs, as text
function State { Invoke-TestPC {
  $hash = (Get-FileHash C:\Fh\FileHub.exe).Hash; $log = @(Get-ChildItem C:\Fh\FileHub-Data\logs -Filter *.log -ErrorAction SilentlyContinue | Get-Content -Encoding UTF8); $is = foreach ($n in 'FileHub', 'old', 'bad') { if ($hash -eq (Get-FileHash "C:\Test\$n.exe").Hash) { $n } }
  $shell = Get-Item HKCU:\Software\Classes\Directory\shell -ErrorAction SilentlyContinue; $verb = if ($shell) { $shell.GetValue('') }
  $command = if (Test-Path HKCU:\Software\Classes\Directory\shell\openinfilehub\command) { (Get-Item HKCU:\Software\Classes\Directory\shell\openinfilehub\command).GetValue('') }
  [pscustomobject]@{ Exe = "$is"; Runs = @(Get-Process FileHub* -ErrorAction SilentlyContinue).Count; Note = "$(Get-Content C:\Fh\FileHub.update -ErrorAction SilentlyContinue)"
    Left = @(Get-ChildItem C:\Fh -File | Where-Object Name -ne 'FileHub.exe' | ForEach-Object Name) -join ' '; Verb = $verb -eq 'openinfilehub' -and $command -match '^"C:\\Fh\\FileHub\.exe"'
    Started = "$($log | Select-String 'FileHub \S+ starting' | Select-Object -Last 1)"; Last = @($log | Select-String 'Update:|Ready \d' | Select-Object -Last 5 | ForEach-Object Line) -join ' | ' } } }
# the taskbars as they are now, seen from the desktop
function Taskbars { Invoke-TestPC { Remove-Item C:\Test\bars.txt -ErrorAction SilentlyContinue }; Start-TestApp conhost.exe '--headless powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Test\hands-guest.ps1'
  $b = Until { "$(Get-Content C:\Test\bars.txt -ErrorAction SilentlyContinue | Select-String ' bars ' | Select-Object -Last 1)" -match 'windows=0 filehub=1$' } 120; $last = Invoke-TestPC { "$(Get-Content C:\Test\bars.txt | Select-Object -Last 1)"; Set-Content C:\Test\bars.stop 1 }; if ($b) { 'right' } else { "$last" } }
# an update as Updater leaves it when it has checked one, then a sign-in
function Sign-In([string]$New, [string]$Version) {
  Invoke-TestPC { param($new, $version) $t = [Diagnostics.Stopwatch]::StartNew(); while ((Get-Process FileHub* -ErrorAction SilentlyContinue) -and $t.Elapsed.TotalSeconds -lt 30) { Start-Sleep -Milliseconds 200 }
    Copy-Item "C:\Test\$new.exe" C:\Fh\FileHub.new.exe; Copy-Item C:\Fh\FileHub.exe C:\Fh\FileHub.previous.exe; [IO.File]::WriteAllText('C:\Fh\FileHub.update', "ready $version 0"); Remove-Item C:\Fh\FileHub-Data\logs\* -Force; Write-VolumeCache C } $New, $Version
  Restart-Guest
}

# an older FileHub: this source under a lower number, built like a release. Made here (minutes) before anything runs
$work = "$env:TEMP\filehub-tests\update-signin-$PID"
try { $old = Copy-ToTestPC (Get-Build '0.3.100' '--self-contained', 'true', '-p:IncludeNativeLibrariesForSelfExtract=true' $work) } finally { if (Test-Path $work) { Remove-Item $work -Recurse -Force } }
Invoke-TestPC { param($old) Move-Item $old C:\Test\old.exe -Force } $old
Invoke-TestPC { Set-ExecutionPolicy Bypass -Scope Process -Force; & C:\Test\update-signin-guest.ps1 make }
$version = Invoke-TestPC { ([version](Get-Item C:\Test\FileHub.exe).VersionInfo.FileVersion).ToString(3) }

if ($Only -contains 'signin') {
  # the old version, started once by hand, makes itself the one that starts with Windows
  Invoke-TestPC { [void][IO.Directory]::CreateDirectory('C:\Fh\FileHub-Data'); [void][IO.Directory]::CreateDirectory('C:\Work'); Copy-Item C:\Test\old.exe C:\Fh\FileHub.exe
    '{"Index":{"IndexAllFixedDrives":false,"Roots":["C:\\Work"],"ContentIndexing":false,"MetadataIndexing":false,"ThumbnailCaching":false,"PictureText":false,"GetLibrary":false},"General":{"HubHotkey":"","StartWithWindows":true,"KeepUpToDate":false},"StartMenu":{"ReplaceWinKey":false,"ReplaceWinE":false},"Taskbar":{"Enabled":true},"Explorer":{"OpenFoldersInFileHub":true}}' | Set-Content C:\Fh\FileHub-Data\settings.json -Encoding ascii }
  Start-TestApp C:\Fh\FileHub.exe '--tray'
  Must 'the old version makes its logon task' (Until { (Get-ScheduledTask | Where-Object { $_.TaskName -like 'FileHub (*' -and $_.Actions.Execute -eq 'C:\Fh\FileHub.exe' }) -and (Get-Content C:\Fh\FileHub-Data\logs\*.log -ErrorAction SilentlyContinue | Select-String 'Ready \d+ ms') } 90) (State | Out-String)
  if ($script:bad) { 'NEVER RAN: the rest, as the old version did not start'; 'UPDATE SIGN-IN: 1 bad'; exit 1 }
  Start-TestApp C:\Fh\FileHub.exe '--exit'

  Sign-In 'FileHub' $version
  [void](Until { (Get-Content C:\Fh\FileHub-Data\logs\*.log -ErrorAction SilentlyContinue | Select-String 'Ready \d+ ms') -and @(Get-ChildItem C:\Fh -File).Count -eq 1 } 240); $s = State
  Must "a sign-in with $version waiting: it is installed and tidied up" ($s.Exe -eq 'FileHub' -and !$s.Left) ($s | Out-String)
  Must 'the new version runs, started by the logon task' ($s.Runs -eq 1 -and $s.Started -match "FileHub $([regex]::Escape($version)) starting \(.*--logon") ($s | Out-String)
  $b = Taskbars; Must 'with its taskbar in place of Windows''' ($b -eq 'right') $b
  Must 'and as the program for folders' (Until { (Get-Item HKCU:\Software\Classes\Directory\shell).GetValue('') -eq 'openinfilehub' } 20) ($s | Out-String)

  Start-TestApp C:\Fh\FileHub.exe '--exit'; Sign-In 'bad' '900.0.3'
  [void](Until { (Get-Content C:\Fh\FileHub-Data\logs\*.log -ErrorAction SilentlyContinue | Select-String 'Ready \d+ ms') -and !(Test-Path C:\Fh\FileHub.previous.exe) } 240); $s = State
  Must 'a sign-in with a version that cannot start: the one before is back and runs' ($s.Exe -eq 'FileHub' -and $s.Runs -eq 1 -and $s.Started -match "FileHub $([regex]::Escape($version)) starting \(.*--logon") ($s | Out-String)
  Must 'the other is marked bad, and nothing else is left' ($s.Note -like 'bad 900.0.3*' -and $s.Left -eq 'FileHub.update') ($s | Out-String)
  $b = Taskbars; Must 'its taskbar is there' ($b -eq 'right') $b
  Must 'and it is the program for folders' $s.Verb ($s | Out-String)
  Start-TestApp C:\Fh\FileHub.exe '--exit'
}

if ($Only -contains 'full') {
  Invoke-TestPC { "create vdisk file=C:\Test\n.vhdx maximum=$([int](3 * (Get-Item C:\Test\FileHub.exe).Length / 1MB)) type=expandable", 'attach vdisk', 'create partition primary', 'format fs=ntfs quick', 'assign letter=N' | Set-Content C:\Test\dp.txt -Encoding ascii; [void](diskpart /s C:\Test\dp.txt) }
  if (!(Until { Test-Path N:\ })) { throw 'no small drive N:' }
  Start-TestApp conhost.exe '--headless powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Test\update-signin-guest.ps1 full'
  $done = Until { (Get-Content C:\Test\full.txt -ErrorAction SilentlyContinue) -contains 'finished' } 420
  $lines = @(Invoke-TestPC { Get-Content C:\Test\full.txt -ErrorAction SilentlyContinue } | Where-Object { $_ -ne 'finished' }); $lines
  if (!$done -or $lines -match "^FAIL" -or @($lines -match "^ok  ").Count -ne 2) { $script:bad += [Math]::Max(1, 2 - @($lines -match '^ok  ').Count) }
}
"UPDATE SIGN-IN: $($script:bad) bad"
if ($script:bad) { exit 1 }
