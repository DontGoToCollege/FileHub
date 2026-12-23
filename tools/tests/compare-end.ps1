. "$PSScriptRoot\compare-lib.ps1"
New-Data; Remove-Item $T -Recurse -Force; $l="$T\L"; $q="$T\R"
foreach($side in $l,$q){ [IO.Directory]::CreateDirectory($side)|Out-Null; $p="$side\big.bin"; [IO.File]::WriteAllText($p,''); fsutil sparse setflag $p | Out-Null; $f=[IO.File]::OpenWrite($p); $f.SetLength(20GB); $f.Close(); [IO.File]::SetLastWriteTime($p,[datetime]'2026-05-01 10:00') }
Start-Copy
Send-Copy $l 2000; Send-Copy '--window-command','newtab' 800; Send-Copy '--address',$q 1200; Send-Copy '--window-command','prevtab' 600; Send-Copy '--window-command','dual' 1200
Send-Copy '--window-command','compare' 1000
Send-Copy '--click','CompareContents' 1500
Send-Copy '--snap','Copying',"$S\job.png" 200; Send-Copy '--snap','omparing',"$S\job.png" 200
Send-Copy '--pane-command','up' 1500; Send-Copy '--click','CompareClose' 200
'--- back, compare again, one pane'
Send-Copy '--pane-command','back' 1200; Send-Copy '--window-command','compare' 1000; Send-Copy '--window-command','dual' 1000; Send-Copy '--click','CompareClose' 200
'--- one pane only'; Send-Copy '--window-command','compare' 500
'--- dual, compare, search'; Send-Copy '--window-command','dual' 1000; Send-Copy '--window-command','compare' 1000; Send-Copy '--set-text','SearchBox','big' 1200; Send-Copy '--click','CompareClose' 200
Send-Copy '--set-text','SearchBox','' 1200; Send-Copy '--window-command','compare' 1000; Send-Copy '--window-command','closewindow' 1200; [IO.File]::WriteAllText("$l\later.txt",'x'); Start-Sleep 2
Stop-Copy
Remove-Item $T -Recurse -Force
Show-Log 'compared|ERROR|WARN|note|exception|Exit'
