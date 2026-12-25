# In Windows Sandbox: emptying the bin cut off (FileHub killed or cancelled) at every stage, on a pretend bin folder, then on
# the Sandbox's real one through the app: never data without its record, link targets untouched, a second go finishes.
if (!(Test-Path C:\Share\sandbox-lib.ps1)) { throw 'Sandbox or test PC only' }   # a failed dot-source would carry on, on this PC
. C:\Share\sandbox-lib.ps1
Stop-App; Wipe C:\T\k; $c = 'C:\T\k'; $fake = "$c\bin"; $out = "$c\outside"
[void][IO.Directory]::CreateDirectory("$out\sub"); Set-Content "$out\keep.txt" 'kept'; Set-Content "$out\sub\keep2.txt" 'kept'
function Record([string]$path, [string]$file) { $n = [Text.Encoding]::Unicode.GetBytes("$path`0"); [IO.File]::WriteAllBytes($file, [byte[]]([BitConverter]::GetBytes(2L) + [BitConverter]::GetBytes(1L) + [BitConverter]::GetBytes([DateTime]::UtcNow.ToFileTimeUtc()) + [BitConverter]::GetBytes([int]($n.Length / 2)) + $n)) }
function Make {
  Wipe $fake; [void][IO.Directory]::CreateDirectory($fake)
  for ($i = 0; $i -lt 450; $i++) { [IO.File]::WriteAllText("$fake\`$R$('{0:D6}' -f $i).txt", 'x'); Record "C:\was\$i.txt" "$fake\`$I$('{0:D6}' -f $i).txt" }
  foreach ($k in 'BIGDIR', 'BIGDI2') { $d = "$fake\`$R$k"; Tree $d 600 4KB 20; cmd /c mklink /J "$d\f3\j" "$out" | Out-Null; cmd /c mklink /D "$d\f4\d" "$out" | Out-Null; cmd /c mklink "$d\f.txt" "$out\keep.txt" | Out-Null; attrib +R "$d\f1\1.bin"; Record "C:\was\$k" "$fake\`$I$k" }
  cmd /c mklink /J "$fake\`$RJUNCT0" "$out" | Out-Null; Record 'C:\was\j' "$fake\`$IJUNCT0"
}
function Orphans { @(Get-ChildItem -LiteralPath $fake -Force | Where-Object { $_.Name -like '$R*' -and !(Test-Path -LiteralPath "$fake\`$I$($_.Name.Substring(2))") }).Count }
function Kept { (Get-Content "$out\keep.txt" -ErrorAction SilentlyContinue) -eq 'kept' -and (Test-Path "$out\sub\keep2.txt") }
function Count { @(Get-ChildItem -LiteralPath $fake -Force | Where-Object Name -like '$R*').Count }
$env:TEMP = 'C:\T'
"--- pretend bin"
foreach ($how in 'stop', 'cancel') {
  foreach ($at in 'batch:1', 'batch:2', 'batch:3', 'data gone:1', 'data gone:2', 'record:1', 'record:200', 'record:453', 'ms:15', 'ms:40', 'ms:80', 'ms:130', 'ms:200') {
    Make; $code = Run-Wait @('--filedelete', 'purge', $fake, $how, $at)
    $left = Count; $o = Orphans
    Check ($o -eq 0 -and (Kept)) "$how at ${at}: exit $code, $left items left, data without a record $o, targets $(Kept)"
    [void](Run-Wait @('--filedelete', 'purge', $fake))
    if ((Count) -ne 0 -or !(Kept)) { "FAIL   a second go after $how at ${at}: $(Count) left" }
  }
}
Make; [void](Run-Wait @('--filedelete', 'purge', $fake))
Check ((Count) -eq 0 -and (Kept)) "a whole go: nothing left, targets stay ($(@(Get-ChildItem $fake -Force).Name -join ' '))"

"--- the real bin, the app killed or Cancel pressed"
$log = 'C:\T\data\logs'
function RData { @(Get-ChildItem -LiteralPath $Bin -Force | Where-Object Name -like '$R*') }
function ROrphans { @(RData | Where-Object { !(Test-Path -LiteralPath "$Bin\`$I$($_.Name.Substring(2))") }).Count }
function Fill { [void][Sh]::SHEmptyRecycleBinW([IntPtr]::Zero, $null, 7); Wipe "$c\many"; Tree "$c\many" 4000 4KB 0; [void][Sh]::Do(3, [IO.Directory]::GetFiles("$c\many"), $null, 0x654)
  Tree "$c\one" 1500 4KB 20; cmd /c mklink /J "$c\one\f3\j" "$out" | Out-Null; [void][Sh]::Do(3, @("$c\one"), $null, 0x654) }
foreach ($ms in 300, 700, 1200, 2000) {
  Fill; $n = (RData).Count
  Start-App; Send '::RecycleBin'; Start-Sleep 4; Send '--pane-command', 'emptybin'; Start-Sleep 3
  Start-Process $App -ArgumentList '--test', '--click', '"Empty Recycle Bin:DeleteYes"'
  Start-Sleep -Milliseconds (500 + $ms); Stop-App
  Check ((ROrphans) -eq 0 -and (Kept)) "killed $ms ms in: $((RData).Count) of $n left, data without a record $(ROrphans), targets $(Kept)"
}
Fill; $n = (RData).Count
Start-App; Send '::RecycleBin'; Start-Sleep 4; Send '--pane-command', 'emptybin'; Start-Sleep 3
Start-Process $App -ArgumentList '--test', '--click', '"Empty Recycle Bin:DeleteYes"'
Start-Sleep -Milliseconds 800
Start-Process $App -ArgumentList '--test', '--snap', '"File work"', 'C:\Share\job.png'
Start-Process $App -ArgumentList '--test', '--click', '"File work:JobCancel"'
Start-Sleep 6
Check ((ROrphans) -eq 0 -and (Kept) -and (RData).Count -gt 0 -and (RData).Count -lt $n) "Cancel on the progress window: $((RData).Count) of $n left, data without a record $(ROrphans)"
@(Get-ChildItem $log -Filter *.log | Get-Content | Select-String 'Recycle Bin|--click|WARN|ERROR' | ForEach-Object Line) | Select-Object -Last 6
$left = (RData).Count
Send '--pane-command', 'emptybin'; Start-Sleep 3; Send '--click', 'Empty Recycle Bin:DeleteYes'; for ($i = 0; $i -lt 60 -and (RData).Count; $i++) { Start-Sleep 1 }
Check ((RData).Count -eq 0 -and (Kept)) "emptying again finishes it ($left were left)"
Stop-App
