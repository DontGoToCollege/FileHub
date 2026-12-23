param([string]$Asleep='')
. "$PSScriptRoot\compare-lib.ps1"
New-Data; Remove-Item $T -Recurse -Force; $l="$T\L"; $q="$T\R"
$t0=[datetime]'2026-05-01 10:00:00'
foreach($side in $l,$q){ [IO.Directory]::CreateDirectory($side)|Out-Null
 foreach($i in 1..4900){ $p="$side\file $i.txt"; [IO.File]::WriteAllText($p,"$(if($side -eq $l -and $i%5 -eq 0){'xx'}else{'x'})"); [IO.File]::SetLastWriteTime($p,$t0) }
 foreach($i in 1..100){ $d="$side\dir $i\in"; [IO.Directory]::CreateDirectory($d)|Out-Null; foreach($k in 1..20){ $p="$d\f$k.txt"; [IO.File]::WriteAllText($p,'x'); [IO.File]::SetLastWriteTime($p,$t0) } } }
Start-Copy @(if($Asleep){'--test-asleep',$Asleep})
Start-Sleep 3
Send-Copy $l 2500
Send-Copy '--window-command','newtab' 1500
Send-Copy '--address',$q 2000
Send-Copy '--window-command','prevtab' 800
Send-Copy '--window-command','dual' 2500
foreach($n in 1..4){ Send-Copy '--window-command','compare' 1500 }
Send-Copy '--window-command','compare' 1500
Send-Copy '--click','CompareSelect' 2500
Send-Copy '--click','CompareContents' 4000
Send-Copy '--pane-command','refresh' 1500
Stop-Copy
Show-Log 'compared|selected|ERROR|busy|no visible|note|Woke|command'
