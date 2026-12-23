param($repo)
$ErrorActionPreference='Stop'
$exe="$repo\src\FileHub\bin\Debug\net10.0-windows\win-x64\FileHub.exe"
$data="$env:TEMP\filehub-tests\data-app"; $box="$env:TEMP\filehub-tests\box"
foreach($d in $data,$box){ if(Test-Path $d){Remove-Item -Recurse -Force $d}; New-Item -ItemType Directory $d|Out-Null }
$env:FILEHUB_INSTANCE='laneredoapp'; $env:FILEHUB_DATA=$data; $env:FILEHUB_LIBRARY="$PSScriptRoot\..\..\FileHub-Library"
@{ Index=@{IndexAllFixedDrives=$false;Roots=@($box)}; ContentIndexing=@{Enabled=$false}; General=@{HubHotkey=''}; StartMenu=@{ReplaceWinKey=$false;ReplaceWinE=$false}; Explorer=@{HistoryLength=50} } | ConvertTo-Json -Depth 5 | Out-File "$data\settings.json" -Encoding ascii
function Log { $f=Get-ChildItem "$data\logs" -Filter *.log -ea 0 | sort LastWriteTime | select -Last 1; if(!$f){return @()}; $s=[IO.File]::Open($f.FullName,'Open','Read','ReadWrite'); $r=New-Object IO.StreamReader $s; $t=$r.ReadToEnd(); $r.Dispose(); $t -split "`r?`n" }
function Drive([string]$a,[string]$wait){ if(!$wait){ Start-Process $exe "--test $a" -Wait -WindowStyle Hidden; return }; $n=@(Log|sls $wait -SimpleMatch).Count; Start-Process $exe "--test $a" -Wait -WindowStyle Hidden
  for($i=0;$i -lt 100;$i++){ $m=@(Log|sls $wait -SimpleMatch); if($m.Count -gt $n){ return ($m[-1].Line -replace '^.*?(?=Test )','') }; Start-Sleep -m 100 }; "TIMEOUT $a" }
function Snap { $out=@(); foreach($d in 'from','to'){ foreach($i in Get-ChildItem "$box\$d" -Recurse -Force|sort FullName){ $out += $i.FullName.Substring($box.Length)+' '+$(if($i.PSIsContainer){'/'}else{(Get-FileHash $i.FullName).Hash+' '+$i.LastWriteTimeUtc.Ticks}) } }; $out -join "`n" }
function Fresh { foreach($d in 'from','to'){ if(Test-Path "$box\$d"){Remove-Item -Recurse -Force "$box\$d"}; New-Item -ItemType Directory "$box\$d"|Out-Null }
  New-Item -ItemType Directory "$box\from\tree\sub"|Out-Null; $r=New-Object Random 4; $b=New-Object byte[] 700001; $r.NextBytes($b); [IO.File]::WriteAllBytes("$box\from\tree\data.bin",$b); 'inner'|Out-File "$box\from\tree\sub\in.txt"; 'one'|Out-File "$box\from\one.txt"; 'two'|Out-File "$box\from\two.txt" }
$p=Start-Process $exe '--test --tray' -PassThru
for($i=0;$i -lt 150 -and !(Log|sls 'Settings|Started|FileHub' -Quiet);$i++){Start-Sleep -m 200}; Start-Sleep 3
function Cycle($name,$op,[int]$steps=1){
  $s0=Snap; $r=Drive "--file-op $op" 'Test file work:'; $s1=Snap; $res=@()
  if($s0 -eq $s1){$res+='NOTHING DONE'}
  foreach($round in 1,2){
    $u=Drive '--undo' 'Test undo:'; $res += $(if((Snap) -eq $s0){"undo ok"}else{"UNDO DIFFERS [$u]`n$(Snap)"})
    $q=Drive '--redo' 'Test redo:'; $res += $(if((Snap) -eq $s1){"redo ok"}else{"REDO DIFFERS [$q]`n$(Snap)`n--- wanted`n$s1"})
  }
  $u=Drive '--undo' 'Test undo:'; $res += $(if((Snap) -eq $s0){"undo ok"}else{"UNDO DIFFERS"})
  "$name | $r | $($res -join ', ')"
}
$f="$box\from"; $t="$box\to"
try {
Fresh; Cycle 'copy' "copy `"$t`" `"$f\tree`" `"$f\one.txt`""
Cycle 'copy beside itself' "copy `"$f`" `"$f\one.txt`" `"$f\tree`""
Cycle 'move' "move `"$t`" `"$f\tree`" `"$f\one.txt`""
Cycle 'rename' "rename new.txt `"$f\one.txt`""
Cycle 'rename folder' "rename wood `"$f\tree`""
Cycle 'rename many' "rename no `"$f\one.txt`" `"$f\two.txt`" `"$f\tree`""
Cycle 'delete' "delete - `"$f\tree`" `"$f\one.txt`""
# several, in order: copy, rename the copy, delete it
$s=@(Snap); $null=Drive "--file-op copy `"$t`" `"$f\one.txt`"" 'Test file work:'; $s+=Snap; $null=Drive "--file-op rename r.txt `"$t\one.txt`"" 'Test file work:'; $s+=Snap; $null=Drive "--file-op delete - `"$t\r.txt`"" 'Test file work:'; $s+=Snap
$ok=@(); foreach($round in 1,2){ foreach($k in 2,1,0){ $null=Drive '--undo' 'Test undo:'; $ok+=((Snap) -eq $s[$k]) }; foreach($k in 1,2,3){ $null=Drive '--redo' 'Test redo:'; $ok+=((Snap) -eq $s[$k]) } }
"chain of three, twice: $ok"
# a source gone or its place taken
Fresh; $null=Drive "--file-op delete - `"$f\one.txt`" `"$f\two.txt`"" 'Test file work:'; 'a new file with that name'|Out-File "$f\one.txt"
Drive '--undo' 'Test undo:'; Drive '--redo' 'Test redo:'; "one.txt still the new file: $((gc "$f\one.txt") -eq 'a new file with that name'); old one there: $(Test-Path "$f\one (2).txt"); two.txt gone: $(!(Test-Path "$f\two.txt"))"
Fresh; $null=Drive "--file-op copy `"$t`" `"$f\one.txt`" `"$f\two.txt`"" 'Test file work:'; $null=Drive '--undo' 'Test undo:'; Move-Item "$f\one.txt" "$box\away.txt"
Drive '--redo' 'Test redo:'; "copied: $((gci $t).Name)"; $null=Drive '--undo' 'Test undo:'
$null=Drive '--file-op copy "$t" "$f\two.txt"' 'Test file work:'
Drive '--redo' 'Test redo:'
Drive '--other-drive' ''
Fresh; Cycle 'move as to another drive' "move `"$t`" `"$f\tree`" `"$f\one.txt`""
Log | sls 'Redo:|ERROR|WARN' | select -Last 12 | % Line
} finally { Start-Process $exe '--test --exit' -Wait -WindowStyle Hidden; if(!$p.WaitForExit(15000)){ "still running, stopping $($p.Id)"; $p.Kill() } }
