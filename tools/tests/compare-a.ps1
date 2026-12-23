. "$PSScriptRoot\compare-lib.ps1"
New-Data
Remove-Item $T -Recurse -Force; New-Item -ItemType Directory "$T\in","$T\in\sub" -Force | Out-Null
[IO.File]::WriteAllText("$S\clip.txt","hello é")
Add-Type -AssemblyName System.Drawing
$b=New-Object Drawing.Bitmap 6000,4000; $g=[Drawing.Graphics]::FromImage($b); $g.Clear('Teal'); $b.Save("$S\clip.png"); $b.Dispose()
Start-Copy
Send-Copy "$T\in" 2500
Send-Copy '--test-clipboard',"$S\clip.txt",'--pane-command','paste' 1500
Send-Copy '--pane-command','paste' 1500
Send-Copy '--test-clipboard',"$S\clip.png",'--pane-command','paste' 4000
'--- after three pastes'; Get-ChildItem "$T\in" | ForEach-Object { "$($_.Name) $($_.Length)" }
Send-Copy '--undo' 2500
'--- after undo'; Get-ChildItem "$T\in" | ForEach-Object { "$($_.Name) $($_.Length)" }
Send-Copy '--set-text','SearchBox','Pasted' 1500
Send-Copy '--pane-command','paste' 1500
'--- after a paste in a search (nothing new)'; (Get-ChildItem "$T\in").Count
Stop-Copy
Show-Log 'Test |ERROR|WARN|List changed'
