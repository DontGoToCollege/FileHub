# "Search online" for subtitles, in background test mode, with a stand-in for uosc's helper (no requests go out): the helper is found,
# the search takes a typed query, keys stay out of it while the list has them, a download with a hostile file name lands beside the
# video without replacing anything, and Esc closes the menu, not the viewer. The download's answers are made up too (--subtitle-answers).
param([string]$Library, [string]$Exe)
$ErrorActionPreference = 'Stop'
if (!$Library) { $Library = "$(if ($env:TESTS_PROJECT) { $env:TESTS_PROJECT } else { "$PSScriptRoot\..\.." })\FileHub-Library" }
if (!(Test-Path "$Library\mpv\mpv.exe")) { "CANNOT TEST: no mpv in $Library"; exit 1 }
. "$PSScriptRoot\lib.ps1" -Name subtitles -Library $Library -Exe $Exe

function State { Send "--viewer-state `"$S\state.json`""; Get-Content "$S\state.json" -Raw | ConvertFrom-Json }
function Asked { if (Test-Path "$S\lib\ziggy\asked.txt") { @(Get-Content "$S\lib\ziggy\asked.txt") } else { @() } }
function Press($k) { Send "--viewer press $k" }

Test-App 9 {
  New-Data @{ Index = @{ GetLibrary = $false }; Explorer = @{ ShowPreviewPane = $true } }
  # a library of its own: mpv (copied: a linked mpv.exe can't be deleted while any other one plays) and the stand-in helper
  [void][IO.Directory]::CreateDirectory("$S\lib\mpv"); [void][IO.Directory]::CreateDirectory("$S\lib\ziggy")
  Copy-Item "$Library\mpv\*" "$S\lib\mpv"
  Add-Type -OutputType ConsoleApplication -OutputAssembly "$S\lib\ziggy\ziggy-windows.exe" -TypeDefinition @'
using System; using System.IO;
class FakeZiggy { static void Main(string[] a) {
  File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "asked.txt"), string.Join(" ", a) + "\n");
  Console.Write("{\"data\":[{\"attributes\":{\"release\":\"found\",\"language\":\"en\",\"files\":[{\"file_id\":7}]}},{\"attributes\":{\"release\":\"other\",\"language\":\"en\",\"files\":[{\"file_id\":8}]}}],\"page\":1,\"total_pages\":1}");
} }
'@
  $env:FILEHUB_LIBRARY = "$S\lib"
  & "$Library\ffmpeg\ffmpeg.exe" -y -nostdin -v error -f lavfi -i testsrc2=s=640x360:r=10:d=30 -c:v libopenh264 "$T\clip.mp4"
  $mine = "1`n00:00:00,000 --> 00:00:09,000`nmine`n"; [IO.File]::WriteAllText("$T\clip.srt", $mine)
  # what OpenSubtitles would answer: a link, and a file name that tries to climb out of the download folder
  [void][IO.Directory]::CreateDirectory("$S\answers")
  [IO.File]::WriteAllText("$S\answers\download", '{"link":"https://test.invalid/sub","file_name":"..\\..\\clip.srt","remaining":4,"requests":1,"reset_time":"1h"}')
  [IO.File]::WriteAllText("$S\answers\sub", "1`n00:00:00,000 --> 00:00:09,000`nnew`n")
  function Menu { (State).mpv.menu }
  # the list can't be seen from outside: arrow and Enter until a result is taken (the menu turns into the download's)
  function Pick { [void](Wait-Until { if ((Menu) -ne 'download-subtitles-result') { Press Down; Press Return }; (Menu) -eq 'download-subtitles-result' } 'a result to be picked' 15 -Try) }
  Start-Copy; Send "--subtitle-answers `"$S\answers`""; Send "`"$T`""
  Send '--viewer select clip.mp4'
  Send '--viewer play' -Log 'Viewer video: ' | Out-Null
  Send '--viewer input "script-binding uosc/download-subtitles"'
  [void](Wait-Until { @(Asked).Count -ge 1 } 'the search for the file''s name' 10 -Try)
  Check ("$(@(Asked)[0])" -match '^search-subtitles .*--query clip$') 'the helper is found and searches for the file''s name' "$(@(Asked)[0])"
  [void](Wait-Until { (Menu) -eq 'download-subtitles' } 'the search menu' 5 -Try)
  # beside the list, the viewer without the keys: none of this is the search's
  Check (!(State).mediaFocused) 'beside the list the viewer has no keys'
  Send '--viewer type x'; Press Return
  Send '--viewer full'
  Send '--viewer type zq'; Press Back; Press Return
  [void](Wait-Until { @(Asked).Count -ge 2 } 'the typed search' 10 -Try)
  Check ("$(@(Asked)[-1])" -match '--query clipz$') 'typing, Backspace and Enter reach the search, and only in Full window' "$(@(Asked) -replace '^.*--query ', '' -join ' | ')"
  Pick
  [void](Wait-Until { Test-Path "$T\clip (2).srt" } 'the subtitle beside the video' 10 -Try)
  Check ((Test-Path "$T\clip (2).srt") -and (Get-Content "$T\clip (2).srt" -Raw) -match 'new' -and !(Test-Path "$D\clip.srt")) 'a hostile file name still lands beside the video' (Get-ChildItem $T).Name
  Check ([IO.File]::ReadAllText("$T\clip.srt") -eq $mine) 'the subtitle that was there is untouched'
  $on = { @((State).mpv.'track-list') -match 'type=sub .*selected=True' }
  [void](Wait-Until { "$(& $on)" -match '\(2\)\.srt' } 'the download turned on' 5 -Try)
  Check ("$(& $on)" -match '\(2\)\.srt') 'the download is turned on' "$(& $on)"
  Press Escape
  [void](Wait-Until { !(Menu) } 'the menu to close' 5 -Try)
  $now = State
  Check (!$now.mpv.menu -and $now.state -eq 'Full') 'Esc closes the menu, not the viewer' "$($now.state) $($now.mpv.menu)"
  # a download that fails: said in the log, and the menu still closes
  Remove-Item "$S\answers\download"
  Send '--viewer input "script-binding uosc/download-subtitles"'
  [void](Wait-Until { (Menu) -eq 'download-subtitles' } 'the search menu' 5 -Try)
  Pick
  $failed = Wait-Until { Log | Select-String 'Subtitle download: ' -SimpleMatch } 'the failure' 5 -Try
  Press Escape
  Check ($failed -and (Wait-Until { !(Menu) } 'the menu to close' 5 -Try) -and (State).state -eq 'Full') 'a failed download leaves a menu that closes' "$(Menu)"
  Press Escape
  Check (Wait-Until { (State).state -ne 'Full' } 'Esc to leave' 5 -Try) 'then Esc leaves Full window again' (State).state
}
"SUBTITLES: $($script:failed.Count) bad"
