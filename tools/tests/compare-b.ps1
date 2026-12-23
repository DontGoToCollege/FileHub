. "$PSScriptRoot\compare-lib.ps1"
New-Data
Remove-Item $T -Recurse -Force; New-Item -ItemType Directory "$T\in\sub","$T\bin" -Force | Out-Null
Copy-Item "$env:SystemRoot\System32\where.exe" "$T\in\cmd.exe"; [IO.File]::WriteAllText("$T\in\probe.cmd","@echo planted > `"$T\planted.txt`"")
[IO.File]::WriteAllText("$T\bin\probe.cmd","@echo %CD% [%*] >> `"$T\probe.txt`"")
$env:PATH="$T\bin;$env:PATH"
Set-Location "$T\in"     # FileHub's working folder holds the planted ones too
Start-Copy
$run={ param($t) Send-Copy '--address',"`"$($t.Replace('"','\"'))`"" 1800 }
Send-Copy "$T\in" 2500
& $run 'cmd /c cd > out.txt'; "cmd here: $(Get-Content "$T\in\out.txt")"
& $run 'probe . -x'; "probe here: $(Get-Content "$T\probe.txt")"
& $run 'cmd.exe'; & $run 'no-such-thing 1'; & $run 'sub'
& $run 'probe two'
Send-Copy '--pane-command','back' 1500
Send-Copy '--set-text','SearchBox','cmd' 1500
& $run 'probe search'
Send-Copy '::ThisPC' 2500
& $run 'probe thispc'
& $run 'probe.cmd'
"probe all:"; Get-Content "$T\probe.txt"; "planted ran: $(Test-Path "$T\planted.txt")"
Stop-Copy
Show-Log 'Test |ERROR|Address bar|folder load'
