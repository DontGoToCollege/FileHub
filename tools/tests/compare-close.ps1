. "$PSScriptRoot\compare-lib.ps1"
New-Data; $l="$T\L"; $q="$T\R"; foreach($side in $l,$q){ [IO.Directory]::CreateDirectory($side)|Out-Null; [IO.File]::WriteAllText("$side\a.txt",'x') }
Start-Copy
Send-Copy $l 2000; Send-Copy '--window-command','newtab' 800; Send-Copy '--address',$q 1200; Send-Copy '--window-command','prevtab' 600; Send-Copy '--window-command','dual' 1200
Send-Copy '--window-command','compare' 1000; Send-Copy '--window-command','closewindow' 1200; [IO.File]::WriteAllText("$l\later.txt",'x'); Start-Sleep 2
Stop-Copy; Show-Log 'compared|ERROR|WARN|xception'
