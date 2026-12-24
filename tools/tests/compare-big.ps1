param([string]$Asleep='')
. "$PSScriptRoot\lib.ps1" -Name compare
New-Data; Remove-Item $T -Recurse -Force; $l="$T\L"; $q="$T\R"
$t0=[datetime]'2026-05-01 10:00:00'
foreach($side in $l,$q){ [IO.Directory]::CreateDirectory($side)|Out-Null
 foreach($i in 1..4900){ $p="$side\file $i.txt"; [IO.File]::WriteAllText($p,"$(if($side -eq $l -and $i%5 -eq 0){'xx'}else{'x'})"); [IO.File]::SetLastWriteTime($p,$t0) }
 foreach($i in 1..100){ $sub="$side\dir $i\in"; [IO.Directory]::CreateDirectory($sub)|Out-Null; foreach($k in 1..20){ $p="$sub\f$k.txt"; [IO.File]::WriteAllText($p,'x'); [IO.File]::SetLastWriteTime($p,$t0) } } }
Test-App 0 {
Start-Copy @(if($Asleep){'--test-asleep',$Asleep})
Start-Sleep 3
Send $l
Send '--window-command','newtab'
Send '--address',$q
Send '--window-command','prevtab'
Send '--window-command','dual'
foreach($n in 1..4){ Send '--window-command','compare' }
Send '--window-command','compare'
Send '--click','CompareSelect'
Send '--click','CompareContents'
Send '--pane-command','refresh'
Stop-Copy
Show-Log 'compared|selected|ERROR|busy|no visible|note|Woke|command'
}
