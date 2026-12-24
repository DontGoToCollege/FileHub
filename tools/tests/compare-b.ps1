. "$PSScriptRoot\lib.ps1" -Name compare
New-Data
Remove-Item $T -Recurse -Force; New-Item -ItemType Directory "$T\in\sub","$T\bin" -Force | Out-Null
Copy-Item "$env:SystemRoot\System32\where.exe" "$T\in\cmd.exe"; [IO.File]::WriteAllText("$T\in\probe.cmd","@echo planted > `"$T\planted.txt`"")
[IO.File]::WriteAllText("$T\bin\probe.cmd","@echo %CD% [%*] >> `"$T\probe.txt`"")
$env:PATH="$T\bin;$env:PATH"
Set-Location "$T\in"     # FileHub's working folder holds the planted ones too
Test-App 0 {
Start-Copy
$run={ param($t) Send '--address',"`"$($t.Replace('"','\"'))`"" }
Send "$T\in"
& $run 'cmd /c cd > out.txt'; "cmd here: $(Get-Content "$T\in\out.txt")"
& $run 'probe . -x'; "probe here: $(Get-Content "$T\probe.txt")"
& $run 'cmd.exe'; & $run 'no-such-thing 1'; & $run 'sub'
& $run 'probe two'
Send '--pane-command','back'
Send '--set-text','SearchBox','cmd'
& $run 'probe search'
Send '::ThisPC'
& $run 'probe thispc'
& $run 'probe.cmd'
"probe all:"; Get-Content "$T\probe.txt"; "planted ran: $(Test-Path "$T\planted.txt")"
Stop-Copy
Show-Log 'Test |ERROR|Address bar|folder load'
}
