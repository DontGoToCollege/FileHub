. "$PSScriptRoot\lib.ps1" -Name compare
New-Data; Remove-Item $T -Recurse -Force; $l="$T\L"; $q="$T\R"
foreach($side in $l,$q){ [IO.Directory]::CreateDirectory($side)|Out-Null; $p="$side\big.bin"; [IO.File]::WriteAllText($p,''); fsutil sparse setflag $p | Out-Null; $f=[IO.File]::OpenWrite($p); $f.SetLength(20GB); $f.Close(); [IO.File]::SetLastWriteTime($p,[datetime]'2026-05-01 10:00') }
Test-App 0 {
Start-Copy
Send $l; Send '--window-command','newtab'; Send '--address',$q; Send '--window-command','prevtab'; Send '--window-command','dual'
Send '--window-command','compare'
Send '--click','CompareContents' -NoWait   # still comparing when it's left
Send '--snap','omparing',"$S\job.png" -NoWait
Send '--pane-command','up'; Send '--click','CompareClose'
'--- back, compare again, one pane'
Send '--pane-command','back'; Send '--window-command','compare'; Send '--window-command','dual'; Send '--click','CompareClose'
'--- one pane only'; Send '--window-command','compare'
'--- dual, compare, search'; Send '--window-command','dual'; Send '--window-command','compare'; Send '--set-text','SearchBox','big'; Send '--click','CompareClose'
Send '--set-text','SearchBox',''; Send '--window-command','compare'; Send '--window-command','closewindow'; [IO.File]::WriteAllText("$l\later.txt",'x'); Start-Sleep 2
Stop-Copy
Remove-Item $T -Recurse -Force
Show-Log 'compared|ERROR|WARN|note|exception|Exit'
} -Keep
