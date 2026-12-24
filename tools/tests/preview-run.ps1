# Quick preview (Space): every kind of file, two and three selected, tiles, the side pane, dual pane, a file gone or in use,
# closing while a video, sound or PDF shows, a sleeping drive. Prints what each step shows; needs python and ffmpeg for its files.
param([string]$S = "$env:TEMP\filehub-tests\preview-$PID", [string]$Library = "$PSScriptRoot\..\..\FileHub-Library", [string]$Only = 'kinds,select,side,close')
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\preview-lib.ps1" -S $S -Library $Library
Test-App 0 {   # prints what each step shows, to be read: no checks of its own
if (-not (Test-Path "$T\01.jpg")) { python "$PSScriptRoot\preview-files.py" $T; if ($LASTEXITCODE) { throw 'Its files need Python and ffmpeg on the PATH.' } }
function Sel($n) { Send "--viewer select `"$n`"" }
if ($Only -match 'kinds') {
New-Data; Start-Copy; Send "`"$T`""
Sel 'sub'; Key 'Space'; Say 'folder'
foreach ($i in 1..15) { Key 'Right' 'list'; Say "right $i" }
Key 'Space'; Say 'closed by Space'
Stop-Copy }
if ($Only -match 'select') {
New-Data; Start-Copy; Send "`"$T`""
Sel '06.cs'; Key 'Space' 'list'; Say 'text, closed state before'; Key 'Right' 'list'; Key 'Left' 'list'; Say 'text again (drawn ms)'; Key 'Esc'; Say 'Esc closes'
"--- two"; Sel '03.mp4|03b.mp4'; Key 'Space' 'list'; Say 'two videos'; "mpv $(Mpvs)"; Key 'Right' 'list'; Say 'arrow with two'; Key 'Space' 'list'; Say 'closed'; "mpv after closing $(Mpvs)"
Sel '01.jpg|05.pdf'; Key 'Space' 'list'; Say 'picture and pdf'; Send "--snap t `"$S\two.png`""; Key 'Esc' 'list'; "pdf helpers after closing $(PdfHosts)"
"--- three"; Sel '02.png|06.cs|11.zip'; Key 'Space' 'list'; Say 'three'; Key 'Right' 'list'; Say 'next'; Key 'Down' 'list'; Say 'next'; Key 'Right' 'list'; Say 'at the end'; Key 'Left' 'list'; Say 'back'; Key 'Delete' 'list'; Say 'Delete with three only closes it'; "all three there: $((Test-Path "$T\02.png") -and (Test-Path "$T\06.cs") -and (Test-Path "$T\11.zip"))"
"--- tiles"; Send '--pane-command view:LargeIcons'; Sel '01.jpg'; Key 'Space' 'list'; Key 'Down' 'list'; Say 'down a row'; Key 'Up' 'list'; Say 'up a row'; Key 'Up' 'list'; Say 'up at the top'; Key 'Esc'; Send '--pane-command view:Details'
"--- rename right after closing a video"; Copy-Item "$T\03.mp4" "$T\v.mp4"; Start-Sleep 2; Sel 'v.mp4'; Key 'Space' 'list'; Say 'video'; [void][TestDesk]::Run($Exe, '--test --viewer key Space list', $null, 5000)
$sw=[Diagnostics.Stopwatch]::StartNew(); while($true){ try { [IO.File]::Move("$T\v.mp4","$T\w.mp4"); break } catch { if($sw.ElapsedMilliseconds -gt 5000){ 'RENAME FAILED'; break }; Start-Sleep -Milliseconds 20 } }; "renamed after $($sw.ElapsedMilliseconds) ms"
"--- gone"; Start-Sleep 2; Sel 'w.mp4'; Sel '01.jpg'; Copy-Item "$T\06.cs" "$T\g.cs"; Start-Sleep 2; Sel 'g.cs'; Key 'Space' 'list'; Say 'before'; Remove-Item "$T\g.cs"; Start-Sleep 2; Say 'deleted while shown'; Key 'Right' 'list'; Say 'right from there'; Key 'Esc'
"--- type-ahead"; Send '--viewer listtype 0'; Key 'Space' 'list'; Say 'Space while typing (log says)'; Start-Sleep 1; Key 'Esc'
"--- enter on a folder"; Sel 'sub'; Key 'Space'; (State).quickPreview.cards[0].details; Key 'Enter' 'list'; Say 'entered'; (State).windows[0].tabs
Show-Log 'ERR|WRN|Exception|Slow q|Slow v|Test viewer key Space|freeze|UI thread' 30
Remove-Item "$T\w.mp4", "$T\g.cs" -ErrorAction SilentlyContinue; Stop-Copy }
if ($Only -match 'side') {
New-Data @{ Explorer=@{ ShowPreviewPane=$true } }; Start-Copy; Send "`"$T`""
function Side { $s=State; "    side: $($s.state) stage=$($s.stage) mpv=$($s.mpv.stage) pause=$($s.mpv.pause) holds=$($s.mpv.holdsPlayer) audio=$($s.audio.stage) players=$($s.windows[0].players)" }
Sel '06.cs'; Key 'Space' 'list'; Say 'text first'; Key 'Space' 'list'; Key 'Space' 'list'; Say 'text second'; Key 'Space'; Say 'closed: side catches up'
Sel '13min.js'; Key 'Space' 'list'; Say 'one long line'; Key 'Space'
"--- split, video"; Sel '03.mp4'; Side; Key 'Space' 'list'; Say 'Space on a video beside the list'; Side; Key 'Space' 'list'; Side
Send '--viewer play'; Send '--pane-command preview'; Say 'the command over a playing side video'; Side; Key 'Right' 'list'; Key 'Esc' 'list'; Say 'closed'; Side
"--- split, gif"; Sel '12.gif'; Side; Key 'Space' 'list'; Say 'gif'; Side; Key 'Esc' 'list'; Side
"--- split, audio playing"; Sel '04.mp3'; Key 'Space' 'list'; Side; Send '--pane-command preview'; Say 'preview of the playing sound'; Side; Key 'Esc' 'list'; Side
"--- full window"; Sel '01.jpg'; Send '--viewer full'; Key 'Space' 'viewer'; Send '--pane-command preview'; Say 'full'; Side; Send '--viewer leave'
"--- tab switch and new folder while open"; Key 'Space' 'list'; Say 'open'; Send '--window-command newtab'; (State).windows[0].tabs; Send '--window-command prevtab'; Say 'back in the first tab'
"--- dual pane"; Send '--window-command closetab'; Sel '03.mp4'; Send '--viewer play'; Send '--window-command dual'; Send '--window-command focusright'; Sel '03b.mp4'; Send '--viewer close'; Key 'Space' 'list'; Say 'right pane previews'; (State).windows[0].players; (State).windows[0].panes; Key 'Space' 'list'; "players $((State).windows[0].players) mpv $(Mpvs)"; Send '--window-command dual'
"--- tiles"; Sel '01.jpg'; Send '--viewer full'; Send '--window-command snapleft'; Send '--window-command focusright'; Send '--window-command tile=2'; Sel '02.png'; Key 'Space' 'list'; Say 'a folder tile'; (State).windows[0].tiles
Show-Log 'ERR|WRN|WARN|Exception|Slow q|Slow v|Test viewer key Space' 40
Stop-Copy }
if ($Only -match 'close') {
New-Data; Start-Copy; Send "`"$T`""
"--- in use, damaged picture"; $lock=[IO.File]::Open("$T\07.txt",'Open','Read','None'); Sel '07.txt'; Key 'Space' 'list'; Say 'locked text'; $lock.Close()
[IO.File]::WriteAllText("$T\bad.jpg",'nope'); Start-Sleep 2; Sel 'bad.jpg'; Say 'damaged picture'; [IO.File]::WriteAllText("$T\bad.mp4",'nope'); Start-Sleep 2; Sel 'bad.mp4'; Say 'damaged video'; Remove-Item "$T\bad.jpg","$T\bad.mp4"; Start-Sleep 1; Key 'Esc'
"--- rename key, enter, full window button"; Sel '01.jpg'; Key 'Space' 'list'; Key 'F2' 'list'; Say 'F2 closes'; Key 'Space' 'list'; Key 'Enter' 'list'; Say 'Enter'; (State).state; Send '--viewer leave'
"--- window closed while previewing"; Send '--window-command closewindow'; Send "`"$T`""
foreach($n in '03.mp4|03b.mp4','05.pdf','04.mp3') { Sel $n; Key 'Space' 'list'; "$n`: mpv $(Mpvs) pdf $(PdfHosts)"; Send '--window-command closewindow'; "closed: mpv $(Mpvs) pdf $(PdfHosts), windows open: $(@((State).windows | Where-Object { $_ }).Count)"; Send "`"$T`"" }
Sel '04.mp3'; Key 'Space' 'list'; Send '--window-command closewindow'; Send "`"$T`""; "audio after its window closed: $((State).audioEngine | ConvertTo-Json -Compress)"
Sel '01.jpg|03.mp4'; Key 'Space' 'list'; Send "--snap t `"$S\two.png`""; Key 'Esc'
Sel 'sub'; Key 'Space' 'list'; Send "--snap t `"$S\sub.png`""; Key 'Esc'
Show-Log 'ERR|WARN|Exception|Slow q|busy|can.t' 40
Stop-Copy; Start-Sleep 1; "after exit: mpv $(Mpvs) pdf $(PdfHosts)"
"--- asleep"; Start-Copy '--test-asleep','C'; Send "`"$T`""
foreach($n in '01.jpg','03.mp4','04.mp3','05.pdf','06.cs','08noext','11.zip','sub'){ Sel $n; Key 'Space' 'list'; Say 'asleep'; Key 'Esc' 'list' }
Sel '06.cs'; Key 'Space' 'list'; Send '--click QuickPreviewView'; Say 'after View'; Key 'Esc'
Sel '01.jpg'; Key 'Space' 'list'; Send '--click QuickPreviewClose'; Say 'closed by its X'
Show-Log 'ERR|WARN|Exception|Woke' 10
Stop-Copy; "after exit: mpv $(Mpvs) pdf $(PdfHosts)"
}
} -Keep
