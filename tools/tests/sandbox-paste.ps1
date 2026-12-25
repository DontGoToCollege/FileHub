# In Windows Sandbox: a second go after a cut-off emptying (pretend bin); paste into the same folder and a folder with a
# link, timed in the running app against an older build, and cancelled on the way.
if (!(Test-Path C:\Share\sandbox-lib.ps1)) { throw 'Sandbox or test PC only' }   # a failed dot-source would carry on, on this PC
. C:\Share\sandbox-lib.ps1
Stop-App; Wipe C:\T\p; $c = 'C:\T\p'; [void][IO.Directory]::CreateDirectory("$c\outside"); Set-Content "$c\outside\keep.txt" 'kept'
$env:TEMP = 'C:\T'
"--- a second go finishes a cut-off emptying"
foreach ($how in 'stop', 'cancel') {
  $fake = "$c\bin"; Wipe $fake; [void][IO.Directory]::CreateDirectory($fake)
  for ($i = 0; $i -lt 450; $i++) { [IO.File]::WriteAllText("$fake\`$R$i.txt", 'x'); [IO.File]::WriteAllText("$fake\`$I$i.txt", 'record') }
  cmd /c mklink /J "$fake\`$RJUNCT0" "$c\outside" | Out-Null; [IO.File]::WriteAllText("$fake\`$IJUNCT0", 'record')
  [void](Run-Wait @('--filedelete','purge',$fake,$how,'batch:2')); $mid = @(Get-ChildItem $fake -Force).Count
  $code = Run-Wait @('--filedelete','purge',$fake)
  Check ($mid -gt 0 -and @(Get-ChildItem $fake -Force).Count -eq 0 -and (Test-Path "$c\outside\keep.txt")) "$how at the second batch ($mid entries left), then again: exit $code, $(@(Get-ChildItem $fake -Force).Count) left"
}
function Timed([string]$exe, [string]$what) {
  $src = "$c\$what"; Wipe $src; Wipe "$src - Copy"; Wipe "$c\to"; [void][IO.Directory]::CreateDirectory("$c\to")
  Tree $src 1000 8KB 20
  if ($what -eq 'link') { cmd /c mklink /J "$src\f3\j" "$c\outside" | Out-Null; $into = "$c\to"; $made = "$c\to\link" } else { $into = $c; $made = "$src - Copy" }
  Start-App $exe
  $log = "C:\T\data\logs"; $sent = Get-Date
  Start-Process $exe -ArgumentList '--test', '--file-op', 'copy', "`"$into`"", "`"$src`""
  for ($i = 0; $i -lt 600; $i++) { Start-Sleep -Milliseconds 50; $done = Get-ChildItem $log -Filter *.log | Get-Content | Where-Object { $_ -match 'Test file work' -and [datetime]$_.Substring(0, 12) -ge $sent.AddMilliseconds(-5) } | Select-Object -Last 1; if ($done) { break } }
  $got = Get-ChildItem $log -Filter *.log | Get-Content | Where-Object { $_ -match 'Launched by another program: --test --file-op' } | Select-Object -Last 1
  $ms = if ($done -and $got) { [int]([datetime]$done.Substring(0, 12) - [datetime]$got.Substring(0, 12)).TotalMilliseconds } else { 'not finished' }
  "$what $(Split-Path (Split-Path $exe) -Leaf): $ms ms, $(@(Get-ChildItem -LiteralPath $made -Recurse -File -Force).Count) files"
  Stop-App
}
"--- timed (from the command reaching FileHub to the copy being done)"
foreach ($what in 'same', 'link') { foreach ($b in 'before', 'after') { Timed "C:\Share\$b\FileHub.exe" $what } }
"--- cancelled on the way"
foreach ($stage in 'folders', 'copied:400') {
  $src = "$c\link"; Wipe "$c\to"; [void][IO.Directory]::CreateDirectory("$c\to")
  [void](Run-Wait @('--cancel-at', $stage, '--filework', 'copy', "$c\to", 'skip', $src))
  $bad = @(Get-ChildItem "$c\to" -Recurse -File -Force | Where-Object { $_.Length -ne 8KB }).Count
  Check ($bad -eq 0 -and (Test-Path "$c\outside\keep.txt") -and @(Get-ChildItem $src -Recurse -File -Force).Count -ge 1000 -and (Get-Content C:\T\work\filework-report.txt -TotalCount 1) -match 'CANCELLED') "cancel at $stage of a copy with a link: $(@(Get-ChildItem "$c\to" -Recurse -File -Force).Count) files made, half ones $bad"
}
