param([string]$Theme='Dark',[string]$Asleep='')
. "$PSScriptRoot\lib.ps1" -Name compare
New-Data
$j=Get-Content "$D\settings.json" -Raw | ConvertFrom-Json; $j.General | Add-Member Theme $Theme -Force; [IO.File]::WriteAllText("$D\settings.json",($j | ConvertTo-Json -Depth 5))
Remove-Item $T -Recurse -Force; $l="$T\L"; $q="$T\R"
$t0=Get-Date '2026-05-01 10:00:00'
function F($p,$text,$sec=0) { New-Item -ItemType Directory (Split-Path $p) -Force | Out-Null; [IO.File]::WriteAllText($p,$text); (Get-Item $p).LastWriteTime=$t0.AddSeconds($sec) }
foreach($side in $l,$q){ F "$side\same.txt" 'abc'; F "$side\sub same\deep\x.txt" 'x'; }
F "$l\only left.txt" 'a'; F "$q\only right.txt" 'a'; F "$l\newer left.txt" 'a' 60; F "$q\newer left.txt" 'a'; F "$l\size.txt" 'a'; F "$q\size.txt" 'ab'; F "$l\bytes.txt" 'abd'; F "$q\bytes.txt" 'abc'
F "$l\sub diff\deep\y.txt" 'y'; F "$q\sub diff\deep\y.txt" 'y' 60; F "$l\sub bytes\z.txt" 'z'; F "$q\sub bytes\z.txt" 'w'
Test-App 0 {
Start-Copy @(if($Asleep){'--test-asleep',$Asleep})
Send $l
Send '--window-command','newtab'
Send '--address',$q
Send '--window-command','prevtab'
Send '--window-command','dual'
Send '--window-command','compare'
Send '--snap','L',"$S\cmp-$Theme$Asleep.png"
if (-not $Asleep) {
  F "$l\added.txt" 'n'; Start-Sleep 2
  F "$q\sub same\deep\new.txt" 'n'; Start-Sleep 3
}
Send '--click','CompareContents'
Send '--click','CompareSelect'
Send '--snap','L',"$S\cmp2-$Theme$Asleep.png"
Send '--pane-command','view:LargeIcons'
Send '--snap','L',"$S\cmp3-$Theme$Asleep.png"
Send '--pane-command','view:Details'
Send '--window-command','compare'; Send '--click','CompareClose'
Send '--window-command','compare'
Send '--pane-command','up'; Send '--click','CompareClose'
Stop-Copy
Show-Log 'Test marks|compared|selected|ERROR|WARN|no visible|note|Woke'
} -Keep
