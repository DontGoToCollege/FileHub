. "$PSScriptRoot\lib.ps1" -Name compare
New-Data
Remove-Item $T -Recurse -Force; New-Item -ItemType Directory "$T\in","$T\in\sub" -Force | Out-Null
[IO.File]::WriteAllText("$S\clip.txt","hello é")
Add-Type -AssemblyName System.Drawing
$b=New-Object Drawing.Bitmap 6000,4000; $g=[Drawing.Graphics]::FromImage($b); $g.Clear('Teal'); $b.Save("$S\clip.png"); $b.Dispose()
Test-App 0 {
Start-Copy
Send "$T\in"
Send '--test-clipboard',"$S\clip.txt",'--pane-command','paste'
Send '--pane-command','paste'
Send '--test-clipboard',"$S\clip.png",'--pane-command','paste'
'--- after three pastes'; Get-ChildItem "$T\in" | ForEach-Object { "$($_.Name) $($_.Length)" }
Send '--undo'
'--- after undo'; Get-ChildItem "$T\in" | ForEach-Object { "$($_.Name) $($_.Length)" }
Send '--set-text','SearchBox','Pasted'
Send '--pane-command','paste'
'--- after a paste in a search (nothing new)'; (Get-ChildItem "$T\in").Count
Stop-Copy
Show-Log 'Test |ERROR|WARN|List changed'
}
