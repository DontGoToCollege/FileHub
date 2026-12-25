# In Windows Sandbox: a folder with every kind of link, copied by Windows' engine (as FileHub handed it over until 0.3.245)
# and by FileHub's own, then compared. Also: copies onto something and moves still go to Windows' engine, targets survive.
if (!(Test-Path C:\Share\sandbox-lib.ps1)) { throw 'Sandbox or test PC only' }   # a failed dot-source would carry on, on this PC
. C:\Share\sandbox-lib.ps1
Wipe C:\T\l; $c = 'C:\T\l'
[void][IO.Directory]::CreateDirectory("$c\target\sub"); [void][IO.Directory]::CreateDirectory("$c\targetRO")
Set-Content "$c\target\x.txt" 'XX' -NoNewline; Set-Content "$c\target\x.txt" 'zz' -Stream extra; Set-Content "$c\target\sub\y.txt" 'Y' -NoNewline; Set-Content "$c\targetRO\z.txt" 'Z'
(Get-Item "$c\target\x.txt").LastWriteTime = '2001-02-03'; attrib +R +H "$c\target\x.txt"
function Make($src) {
  [void][IO.Directory]::CreateDirectory("$src\sub"); Set-Content "$src\plain.txt" 'P' -NoNewline; Set-Content "$src\sub\q.txt" 'Q' -NoNewline
  cmd /c mklink /J "$src\junc" "$c\target" | Out-Null; cmd /c mklink /J "$src\sub\juncH" "$c\targetRO" | Out-Null; attrib +H +R "$src\sub\juncH" /L
  cmd /c mklink /D "$src\dsym" "$c\target" | Out-Null; cmd /c mklink /D "$src\sub\drel" "..\..\target" | Out-Null
  cmd /c mklink "$src\fsym.txt" "$c\target\x.txt" | Out-Null; cmd /c mklink "$src\sub\frel.dat" "..\..\target\x.txt" | Out-Null; cmd /c mklink "$src\chain.txt" "fsym.txt" | Out-Null
  cmd /c mklink /J "$src\sub\loop" "$src" | Out-Null
}
Make "$c\src"
[IO.Directory]::SetLastWriteTime("$c\target", '2002-02-02'); [IO.Directory]::SetLastWriteTime("$c\targetRO", '2003-03-03'); attrib +S +R "$c\targetRO"
"links made: $(@(Get-ChildItem "$c\src" -Recurse -Force -Attributes ReparsePoint).Count) of 8"
# Windows' engine with the flags the app uses (no 'silent', no 'yes to all'): same name, and another name
foreach ($d in 'win', 'winAs', 'fh', 'fhAs', 'old') { [void][IO.Directory]::CreateDirectory("$c\$d") }
"windows: $([Sh]::Do(2, @("$c\src"), "$c\win", 0x240)) $([Sh]::Do(2, @("$c\src"), "$c\winAs\src - Copy", 0x241))"
$sw = [Diagnostics.Stopwatch]::StartNew()
"filehub: $(Run-Wait @('--filework','copy',"$c\fh",'skip',"$c\src")) in $($sw.ElapsedMilliseconds) ms"
Get-Content C:\T\work\filework-report.txt
# (FileHub keeps a real folder's date, which Windows' engine doesn't: left out of the comparison, a link's folder's is not)
function Plain([string]$s) { $s -replace '(?m)^(sub\\ \[[^\]]*\]) w=\d+', '$1' }
$w = Plain (State "$c\win\src"); $f = Plain (State "$c\fh\src")
Check ($w -eq $f) 'the whole folder comes out as Windows makes it'
if ($w -ne $f) { '--- Windows'; $w; '--- FileHub'; $f }
Check ((Plain (State "$c\winAs\src - Copy")) -eq $w) 'Windows makes the same under another name'
# a copy beside itself, in the app
Start-App
$n = Log-Count 'Test file work:'; Send '--file-op','copy',$c,"$c\src"; Wait-Until { (Log-Count 'Test file work:') -gt $n } 'the copy'
Check ((Plain (State "$c\src - Copy")) -eq $f) 'a copy beside itself ("- Copy") is the same'
Stop-App
# targets untouched
Check ((Get-Content "$c\target\x.txt" -Raw) -eq 'XX' -and (Test-Path "$c\targetRO\z.txt") -and (Test-Path "$c\target\sub\y.txt")) 'the targets stay'
# a broken link: Windows' engine gets the whole item, as before
foreach ($k in 'bj', 'bf') { [void][IO.Directory]::CreateDirectory("$c\$k\src"); Set-Content "$c\$k\src\plain.txt" 'P'; [void][IO.Directory]::CreateDirectory("$c\$k\old"); [void][IO.Directory]::CreateDirectory("$c\$k\new") }
cmd /c mklink /J "$c\bj\src\j" "$c\nothing" | Out-Null; cmd /c mklink "$c\bf\src\f.txt" "$c\nothing.txt" | Out-Null
foreach ($k in 'bj', 'bf') {
  $r = [Sh]::Do(2, @("$c\$k\src"), "$c\$k\old", 0x654)
  [void](Run-Wait @('--filework','copy',"$c\$k\new",'skip',"$c\$k\src"))
  Check ((State "$c\$k\old") -eq (State "$c\$k\new")) "broken link ($k): same as Windows (r=$r; $((Get-Content C:\T\work\filework-report.txt -TotalCount 1)))"
}
# a move, and a copy onto a folder that's there, are not ours: what the old build does
foreach ($who in 'before', 'after') {
  $m = "$c\mv-$who"; [void][IO.Directory]::CreateDirectory("$m\to\src"); Set-Content "$m\to\src\own.txt" 'own'; Make "$m\src"
  [void](Run-Wait @('--filework','copy',"$m\to",'skip',"$m\src") "C:\Share\$who\FileHub.exe")
  Set-Variable "merge$who" ((Get-Content C:\T\work\filework-report.txt | Select-Object -Skip 2) -join "`n" -replace 'ms:.*', '' -replace [regex]::Escape($m), '')
  Set-Variable "mergeState$who" ((State "$m\to") -replace 'w=\d+', '')
  Wipe "$m\to"; [void][IO.Directory]::CreateDirectory("$m\to")
  [void](Run-Wait @('--filework','move',"$m\to",'skip',"$m\src") "C:\Share\$who\FileHub.exe")
  Set-Variable "move$who" (((State "$m\to") + "|" + (State "$m\src")) -replace 'w=\d+', '' -replace [regex]::Escape($m), '')
}
Check ($mergebefore -eq $mergeafter -and $mergeStatebefore -eq $mergeStateafter) 'onto a folder that is there: as before'
Check ($movebefore -eq $moveafter) 'a move: as before'
Check ((Get-Content "$c\target\x.txt" -Raw) -eq 'XX' -and (Test-Path "$c\target\sub\y.txt")) 'the targets still stay'
# hidden and system folder links, which Windows leaves out: handed to it whole, so left out as before
$h = "$c\hs"; [void][IO.Directory]::CreateDirectory("$h\src"); [void][IO.Directory]::CreateDirectory("$h\new"); Set-Content "$h\src\plain.txt" 'P'
cmd /c mklink /J "$h\src\compat" "$c\target" | Out-Null; attrib +H +S "$h\src\compat" /L
[void](Run-Wait @('--filework','copy',"$h\new",'skip',"$h\src"))
Check ((Test-Path "$h\new\src\plain.txt") -and !(Test-Path "$h\new\src\compat")) 'a hidden system link is left out, as Windows does'
