# Undo and redo of every file job in the running app (background test mode), contents and dates compared.
. "$PSScriptRoot\lib.ps1" -Name redo
Clear-Test
New-Data @{ Explorer=@{HistoryLength=50} }; $box=$T
function Snap { $out=@(); foreach($d in 'from','to'){ foreach($i in Get-ChildItem "$box\$d" -Recurse -Force|sort FullName){ $out += $i.FullName.Substring($box.Length)+' '+$(if($i.PSIsContainer){'/'}else{(Get-FileHash $i.FullName).Hash+' '+$i.LastWriteTimeUtc.Ticks}) } }; $out -join "`n" }
function Fresh { foreach($d in 'from','to'){ if(Test-Path "$box\$d"){Remove-Item -Recurse -Force "$box\$d"}; New-Item -ItemType Directory "$box\$d"|Out-Null }
  New-Item -ItemType Directory "$box\from\tree\sub"|Out-Null; $r=New-Object Random 4; $b=New-Object byte[] 700001; $r.NextBytes($b); [IO.File]::WriteAllBytes("$box\from\tree\data.bin",$b); 'inner'|Out-File "$box\from\tree\sub\in.txt"; 'one'|Out-File "$box\from\one.txt"; 'two'|Out-File "$box\from\two.txt" }
function Cycle($name,$op){
  $s0=Snap; $r=Send "--file-op $op" 'Test file work:'; $s1=Snap; $bad=@(); if($s0 -eq $s1){$bad+='nothing done'}
  foreach($round in 1,2,3){
    $u=Send '--undo' 'Test undo:'; if((Snap) -ne $s0){$bad+="undo $round [$u]`n$(Snap)"}
    if($round -lt 3){ $q=Send '--redo' 'Test redo:'; if((Snap) -ne $s1){$bad+="redo $round [$q]`n$(Snap)`n--- wanted`n$s1"} }
  }
  Check (!$bad) "${name}: undone and redone twice" "$r | $($bad -join ', ')"
}
$f="$box\from"; $to="$box\to"
Test-App 12 {
Start-Copy
Fresh; Cycle 'copy' "copy `"$to`" `"$f\tree`" `"$f\one.txt`""
Cycle 'copy beside itself' "copy `"$f`" `"$f\one.txt`" `"$f\tree`""
Cycle 'move' "move `"$to`" `"$f\tree`" `"$f\one.txt`""
Cycle 'rename' "rename new.txt `"$f\one.txt`""
Cycle 'rename folder' "rename wood `"$f\tree`""
Cycle 'rename many' "rename no `"$f\one.txt`" `"$f\two.txt`" `"$f\tree`""
Cycle 'delete' "delete - `"$f\tree`" `"$f\one.txt`""
# several, in order: copy, rename the copy, delete it
$chain=@(Snap); $null=Send "--file-op copy `"$to`" `"$f\one.txt`"" 'Test file work:'; $chain+=Snap; $null=Send "--file-op rename r.txt `"$to\one.txt`"" 'Test file work:'; $chain+=Snap; $null=Send "--file-op delete - `"$to\r.txt`"" 'Test file work:'; $chain+=Snap
$ok=@(); foreach($round in 1,2){ foreach($k in 2,1,0){ $null=Send '--undo' 'Test undo:'; $ok+=((Snap) -eq $chain[$k]) }; foreach($k in 1,2,3){ $null=Send '--redo' 'Test redo:'; $ok+=((Snap) -eq $chain[$k]) } }
Check ($ok -notcontains $false) 'three jobs in a row, undone and redone twice' "$ok"
# a source gone or its place taken
Fresh; $null=Send "--file-op delete - `"$f\one.txt`" `"$f\two.txt`"" 'Test file work:'; 'a new file with that name'|Out-File "$f\one.txt"
Send '--undo' 'Test undo:'; Send '--redo' 'Test redo:'; Check ((gc "$f\one.txt") -eq 'a new file with that name') 'a newer file with the same name survives undo and redo'; "old one there: $(Test-Path "$f\one (2).txt"); two.txt gone: $(!(Test-Path "$f\two.txt"))"
Fresh; $null=Send "--file-op copy `"$to`" `"$f\one.txt`" `"$f\two.txt`"" 'Test file work:'; $null=Send '--undo' 'Test undo:'; Move-Item "$f\one.txt" "$box\away.txt"
Send '--redo' 'Test redo:'; Check ((gci $to).Name -eq 'two.txt') 'redo leaves out a file that is gone' "$((gci $to).Name)"; $null=Send '--undo' 'Test undo:'
$null=Send "--file-op copy `"$to`" `"$f\two.txt`"" 'Test file work:'
$q=Send '--redo' 'Test redo:'; Check ($q -match 'redo: False') 'a new job clears what could be redone' $q
Send '--other-drive' ''
Fresh; Cycle 'move as to another drive' "move `"$to`" `"$f\tree`" `"$f\one.txt`""
Log | sls 'Redo:|ERROR|WARN' | select -Last 12 | % Line
}
