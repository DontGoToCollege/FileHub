. "$PSScriptRoot\lib.ps1" -Name compare
New-Data; $l="$T\L"; $q="$T\R"; foreach($side in $l,$q){ [IO.Directory]::CreateDirectory($side)|Out-Null; [IO.File]::WriteAllText("$side\a.txt",'x') }
Test-App 0 {
Start-Copy
Send $l; Send '--window-command','newtab'; Send '--address',$q; Send '--window-command','prevtab'; Send '--window-command','dual'
Send '--window-command','compare'; Send '--window-command','closewindow'; [IO.File]::WriteAllText("$l\later.txt",'x'); Start-Sleep 2
Stop-Copy
Show-Log 'compared|ERROR|WARN|xception'
}
