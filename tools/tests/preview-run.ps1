# Quick preview (Space): every kind of file, two and three selected, tiles, the side pane, dual pane, a file gone or in use,
# closing while a video, sound or PDF shows, a sleeping drive. Prints what each step shows; needs python and ffmpeg for its files.
param([string]$S = "$env:TEMP\filehub-preview", [string]$Library = "$PSScriptRoot\..\..\FileHub-Library", [string]$Only = 'kinds,select,side,close')
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\preview-lib.ps1" -S $S -Library $Library
if (-not (Test-Path "$T\01.jpg")) { python "$PSScriptRoot\preview-files.py" $T }
function Sel($n,$ms=400) { Send "--viewer select `"$n`"" $ms }
if ($Only -match 'kinds') {
New-Data; Start-Copy; Send "`"$T`"" 3000
Sel 'sub'; Key 'Space'; Say 'folder'
foreach ($i in 1..15) { Key 'Right' 'list' 1000; Say "right $i" }
Key 'Space'; Say 'closed by Space'
Stop-Copy }
if ($Only -match 'select') {
New-Data; Start-Copy; Send "`"$T`"" 3000
Sel '06.cs'; Key 'Space' 'list' 700; Say 'text, closed state before'; Key 'Right' 'list' 700; Key 'Left' 'list' 700; Say 'text again (drawn ms)'; Key 'Esc'; Say 'Esc closes'
"--- two"; Sel '03.mp4|03b.mp4'; Key 'Space' 'list' 1800; Say 'two videos'; "mpv $(Mpvs)"; Key 'Right' 'list' 300; Say 'arrow with two'; Key 'Space' 'list' 900; Say 'closed'; "mpv after closing $(Mpvs)"
Sel '01.jpg|05.pdf'; Key 'Space' 'list' 1500; Say 'picture and pdf'; Send "--snap t `"$S\two.png`"" 300; Key 'Esc' 'list' 600; "pdf helpers after closing $(PdfHosts)"
"--- three"; Sel '02.png|06.cs|11.zip'; Key 'Space' 'list' 800; Say 'three'; Key 'Right' 'list' 700; Say 'next'; Key 'Down' 'list' 700; Say 'next'; Key 'Right' 'list' 700; Say 'at the end'; Key 'Left' 'list' 700; Say 'back'; Key 'Delete' 'list' 900; Say 'Delete with three only closes it'; "all three there: $((Test-Path "$T\02.png") -and (Test-Path "$T\06.cs") -and (Test-Path "$T\11.zip"))"
"--- tiles"; Send '--pane-command view:LargeIcons' 900; Sel '01.jpg'; Key 'Space' 'list' 700; Key 'Down' 'list' 700; Say 'down a row'; Key 'Up' 'list' 700; Say 'up a row'; Key 'Up' 'list' 500; Say 'up at the top'; Key 'Esc'; Send '--pane-command view:Details' 700
"--- rename right after closing a video"; Copy-Item "$T\03.mp4" "$T\v.mp4"; Start-Sleep 2; Sel 'v.mp4'; Key 'Space' 'list' 1500; Say 'video'; [void][Desk]::Run($exe,'--test --viewer key Space list',5000)
$sw=[Diagnostics.Stopwatch]::StartNew(); while($true){ try { [IO.File]::Move("$T\v.mp4","$T\w.mp4"); break } catch { if($sw.ElapsedMilliseconds -gt 5000){ 'RENAME FAILED'; break }; Start-Sleep -Milliseconds 20 } }; "renamed after $($sw.ElapsedMilliseconds) ms"
"--- gone"; Start-Sleep 2; Sel 'w.mp4'; Sel '01.jpg'; Copy-Item "$T\06.cs" "$T\g.cs"; Start-Sleep 2; Sel 'g.cs'; Key 'Space' 'list' 700; Say 'before'; Remove-Item "$T\g.cs"; Start-Sleep 2; Say 'deleted while shown'; Key 'Right' 'list' 700; Say 'right from there'; Key 'Esc'
"--- type-ahead"; Send '--viewer listtype 0' 0; Key 'Space' 'list' 300; Say 'Space while typing (log says)'; Start-Sleep 1; Key 'Esc'
"--- enter on a folder"; Sel 'sub'; Key 'Space'; (State).quickPreview.cards[0].details; Key 'Enter' 'list' 1200; Say 'entered'; (State).windows[0].tabs
Show-Log 'ERR|WRN|Exception|Slow q|Slow v|Test viewer key Space|freeze|UI thread' 30
Remove-Item "$T\w.mp4", "$T\g.cs" -ErrorAction SilentlyContinue; Stop-Copy }
if ($Only -match 'side') {
New-Data @{ Explorer=@{ ShowPreviewPane=$true } }; Start-Copy; Send "`"$T`"" 3000
function Side { $s=State; "    side: $($s.state) stage=$($s.stage) mpv=$($s.mpv.stage) pause=$($s.mpv.pause) holds=$($s.mpv.holdsPlayer) audio=$($s.audio.stage) players=$($s.windows[0].players)" }
Sel '06.cs'; Key 'Space' 'list' 700; Say 'text first'; Key 'Space' 'list' 700; Key 'Space' 'list' 700; Say 'text second'; Key 'Space'; Say 'closed: side catches up'
Sel '13min.js'; Key 'Space' 'list' 700; Say 'one long line'; Key 'Space'
"--- split, video"; Sel '03.mp4' 800; Side; Key 'Space' 'list' 1200; Say 'Space on a video beside the list'; Side; Key 'Space' 'list' 500; Side
Send '--viewer play' 600; Send '--pane-command preview' 1200; Say 'the command over a playing side video'; Side; Key 'Right' 'list' 800; Key 'Esc' 'list' 700; Say 'closed'; Side
"--- split, gif"; Sel '12.gif' 900; Side; Key 'Space' 'list' 900; Say 'gif'; Side; Key 'Esc' 'list' 900; Side
"--- split, audio playing"; Sel '04.mp3' 600; Key 'Space' 'list' 700; Side; Send '--pane-command preview' 900; Say 'preview of the playing sound'; Side; Key 'Esc' 'list' 600; Side
"--- full window"; Sel '01.jpg'; Send '--viewer full' 700; Key 'Space' 'viewer' 400; Send '--pane-command preview' 400; Say 'full'; Side; Send '--viewer leave' 700
"--- tab switch and new folder while open"; Key 'Space' 'list' 600; Say 'open'; Send '--window-command newtab' 1200; (State).windows[0].tabs; Send '--window-command prevtab' 900; Say 'back in the first tab'
"--- dual pane"; Send '--window-command closetab' 500; Sel '03.mp4' 700; Send '--viewer play' 900; Send '--window-command dual' 1200; Send '--window-command focusright' 400; Sel '03b.mp4' 600; Send '--viewer close' 500; Key 'Space' 'list' 1500; Say 'right pane previews'; (State).windows[0].players; (State).windows[0].panes; Key 'Space' 'list' 900; "players $((State).windows[0].players) mpv $(Mpvs)"; Send '--window-command dual' 700
"--- tiles"; Sel '01.jpg'; Send '--viewer full' 600; Send '--window-command snapleft' 1000; Send '--window-command focusright' 400; Send '--window-command tile=2' 400; Sel '02.png'; Key 'Space' 'list' 500; Say 'a folder tile'; (State).windows[0].tiles
Show-Log 'ERR|WRN|WARN|Exception|Slow q|Slow v|Test viewer key Space' 40
Stop-Copy }
if ($Only -match 'close') {
New-Data; Start-Copy; Send "`"$T`"" 3000
"--- in use, damaged picture"; $lock=[IO.File]::Open("$T\07.txt",'Open','Read','None'); Sel '07.txt'; Key 'Space' 'list' 600; Say 'locked text'; $lock.Close()
[IO.File]::WriteAllText("$T\bad.jpg",'nope'); Start-Sleep 2; Sel 'bad.jpg' 700; Say 'damaged picture'; [IO.File]::WriteAllText("$T\bad.mp4",'nope'); Start-Sleep 2; Sel 'bad.mp4' 1200; Say 'damaged video'; Remove-Item "$T\bad.jpg","$T\bad.mp4"; Start-Sleep 1; Key 'Esc'
"--- rename key, enter, full window button"; Sel '01.jpg'; Key 'Space' 'list' 500; Key 'F2' 'list' 300; Say 'F2 closes'; Key 'Space' 'list' 500; Key 'Enter' 'list' 900; Say 'Enter'; (State).state; Send '--viewer leave' 600
"--- window closed while previewing"; Send '--window-command closewindow' 1500; Send "`"$T`"" 2000
foreach($n in '03.mp4|03b.mp4','05.pdf','04.mp3') { Sel $n; Key 'Space' 'list' 1700; "$n`: mpv $(Mpvs) pdf $(PdfHosts)"; Send '--window-command closewindow' 1800; "closed: mpv $(Mpvs) pdf $(PdfHosts), windows open: $(@((State).windows | Where-Object { $_ }).Count)"; Send "`"$T`"" 1500 }
Sel '04.mp3'; Key 'Space' 'list' 900; Send '--window-command closewindow' 1500; Send "`"$T`"" 1500; "audio after its window closed: $((State).audioEngine | ConvertTo-Json -Compress)"
Sel '01.jpg|03.mp4'; Key 'Space' 'list' 1500; Send "--snap t `"$S\two.png`"" 400; Key 'Esc'
Sel 'sub'; Key 'Space' 'list' 900; Send "--snap t `"$S\sub.png`"" 400; Key 'Esc'
Show-Log 'ERR|WARN|Exception|Slow q|busy|can.t' 40
Stop-Copy; Start-Sleep 1; "after exit: mpv $(Mpvs) pdf $(PdfHosts)"
"--- asleep"; $script:fh=[Desk]::Run($exe,'--test --tray --test-asleep C',0); Start-Sleep 4; Send "`"$T`"" 3000
foreach($n in '01.jpg','03.mp4','04.mp3','05.pdf','06.cs','08noext','11.zip','sub'){ Sel $n; Key 'Space' 'list' 700; Say 'asleep'; Key 'Esc' 'list' 200 }
Sel '06.cs'; Key 'Space' 'list' 600; Send '--click QuickPreviewView' 1500; Say 'after View'; Key 'Esc'
Sel '01.jpg'; Key 'Space' 'list' 600; Send '--click QuickPreviewClose' 500; Say 'closed by its X'
Show-Log 'ERR|WARN|Exception|Woke' 10
Stop-Copy; "after exit: mpv $(Mpvs) pdf $(PdfHosts)"
}
