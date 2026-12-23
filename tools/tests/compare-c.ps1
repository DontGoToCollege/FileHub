param([string]$Theme='Dark',[string]$Asleep='')
. "$PSScriptRoot\compare-lib.ps1"
New-Data
$j=Get-Content "$D\settings.json" -Raw | ConvertFrom-Json; $j.General | Add-Member Theme $Theme -Force; [IO.File]::WriteAllText("$D\settings.json",($j | ConvertTo-Json -Depth 5))
Remove-Item $T -Recurse -Force; $l="$T\L"; $q="$T\R"
$t0=Get-Date '2026-05-01 10:00:00'
function F($p,$text,$sec=0) { New-Item -ItemType Directory (Split-Path $p) -Force | Out-Null; [IO.File]::WriteAllText($p,$text); (Get-Item $p).LastWriteTime=$t0.AddSeconds($sec) }
foreach($s in $l,$q){ F "$s\same.txt" 'abc'; F "$s\sub same\deep\x.txt" 'x'; }
F "$l\only left.txt" 'a'; F "$q\only right.txt" 'a'; F "$l\newer left.txt" 'a' 60; F "$q\newer left.txt" 'a'; F "$l\size.txt" 'a'; F "$q\size.txt" 'ab'; F "$l\bytes.txt" 'abd'; F "$q\bytes.txt" 'abc'
F "$l\sub diff\deep\y.txt" 'y'; F "$q\sub diff\deep\y.txt" 'y' 60; F "$l\sub bytes\z.txt" 'z'; F "$q\sub bytes\z.txt" 'w'
Start-Copy @(if($Asleep){'--test-asleep',$Asleep})
Send-Copy $l 2500
Send-Copy '--window-command','newtab' 800
Send-Copy '--address',$q 1200
Send-Copy '--window-command','prevtab' 600
Send-Copy '--window-command','dual' 1000
Send-Copy '--window-command','compare' 1200
Send-Copy '--snap','L',"$S\cmp-$Theme$Asleep.png" 500
if (-not $Asleep) {
  F "$l\added.txt" 'n'; Start-Sleep 2
  F "$q\sub same\deep\new.txt" 'n'; Start-Sleep 3
}
Send-Copy '--click','CompareContents' 2500
Send-Copy '--click','CompareSelect' 800
Send-Copy '--snap','L',"$S\cmp2-$Theme$Asleep.png" 500
Send-Copy '--pane-command','view:LargeIcons' 1500
Send-Copy '--snap','L',"$S\cmp3-$Theme$Asleep.png" 500
Send-Copy '--pane-command','view:Details' 600
Send-Copy '--window-command','compare' 600; Send-Copy '--click','CompareClose' 300
Send-Copy '--window-command','compare' 1000
Send-Copy '--pane-command','up' 1200; Send-Copy '--click','CompareClose' 300
Stop-Copy
Show-Log 'Test marks|compared|selected|ERROR|WARN|no visible|note|Woke'
