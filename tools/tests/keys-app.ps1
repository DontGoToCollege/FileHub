# The keys of the Explorer window, file list, viewer and video, sent through the app's own handlers with --press
# (background test mode, hidden desktop). The case numbers are docs\plans\hotkeys-baseline.md's. -Bad rebinds a few keys,
# to show the checks notice a key that lands somewhere else.
param([string]$Library, [string]$Exe, [switch]$Bad)
if (!$Library) { $Library = "$(if ($env:TESTS_PROJECT) { $env:TESTS_PROJECT } else { "$PSScriptRoot\..\.." })\FileHub-Library" }
# an agent's copy has no library of its own: the project's
if (!(Test-Path "$Library\mpv") -and $PSScriptRoot -match '^(.+?)\\\.claude\\worktrees\\') { $Library = "$($Matches[1])\FileHub-Library" }
foreach ($piece in 'mpv', 'pdfium') { if (!(Test-Path "$Library\$piece")) { "CANNOT TEST: no $piece in $Library"; exit 1 } }
. "$PSScriptRoot\lib.ps1" -Name keys -Library (Resolve-Path -LiteralPath $Library).ProviderPath -Exe $Exe

# a key, and what the app says it did (one line: used|passed, the viewer, the selection, the folder, tabs, tiles, preview...)
function K([string]$chord, [string]$want, [string]$what, [switch]$Held) {
  $line = Send "--press $chord$(if ($Held) { ' --repeat' })" -Log "Test press $chord$(if ($Held) { ' (held)' }):" -Seconds 8
  if ($line -and $line -notlike 'FAIL*') { Check ($line -match $want) $what $line }
}
function Focus($part) { Send "--focus $part" -Log "Test focus $($part.Trim([char]34))" -Seconds 8 | Out-Null }
function Drag([string]$how) { Send "--viewer $how" }   # the pointer hooks log no line of their own
function V([string]$cmd) { Send "--viewer $cmd" -Log "Test viewer $($cmd.Split(' ')[0]):" -Seconds 8 | Out-Null }
function State { Remove-Item "$S\state.json" -ErrorAction SilentlyContinue; Send "--viewer-state `"$S\state.json`"" -NoWait; [void](Wait-Until { (Test-Path "$S\state.json") -and (Get-Content "$S\state.json" -Raw) -match '\}\s*$' } 'the state' 8); Get-Content "$S\state.json" -Raw | ConvertFrom-Json }
function Is([scriptblock]$ok, [string]$what) { $got = Wait-Until $ok $what 5 -Try; $s = State; Check $got $what "state=$($s.state) shown=$($s.shown) stage=$($s.stage)" }
function Go($folder) { Send "--address `"$folder`"" | Out-Null }
function Sel($names) { V "select $names" }

# a small PDF: three pages of text; with -Form a text field and a tick box on the first
function New-Pdf($path, [switch]$Form, [switch]$Locked) {
  $o = New-Object Collections.Generic.List[string]
  $o.Add("<< /Type /Catalog /Pages 2 0 R $(if ($Form) { '/AcroForm << /Fields [10 0 R 11 0 R] /DA (/Helv 12 Tf 0 g) /DR << /Font << /Helv 9 0 R >> >> /NeedAppearances true >>' }) >>")
  $o.Add('<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 >>')
  foreach ($p in 0..2) { $o.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 9 0 R >> >> /Contents $(6 + $p) 0 R $(if ($Form -and !$p) { '/Annots [10 0 R 11 0 R]' }) >>") }
  foreach ($p in 1..3) { $t = "BT /F1 24 Tf 72 720 Td (Page $p of the keys test) Tj 0 -400 Td (Page $p lower down) Tj ET"; $o.Add("<< /Length $($t.Length) >>`nstream`n$t`nendstream") }
  $o.Add('<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>')
  if ($Form) {
    $o.Add('<< /Type /Annot /Subtype /Widget /FT /Tx /T (name) /Rect [72 620 320 644] /DA (/Helv 12 Tf 0 g) /P 3 0 R /F 4 >>')
    $o.Add('<< /Type /Annot /Subtype /Widget /FT /Btn /T (tick) /Rect [72 570 90 588] /V /Off /AS /Off /AP << /N << /Yes 12 0 R /Off 13 0 R >> >> /P 3 0 R /F 4 >>')
    foreach ($s in '0 0 18 18 re f', ' ') { $o.Add("<< /Type /XObject /Subtype /Form /BBox [0 0 18 18] /Length $($s.Length) >>`nstream`n$s`nendstream") }
  }
  $lock = ''
  if ($Locked) { $z = '0' * 64; $o.Add("<< /Filter /Standard /V 1 /R 2 /O <$z> /U <$z> /P -4 >>"); $lock = "/Encrypt $($o.Count) 0 R /ID [<01> <01>]" }
  $b = New-Object Text.StringBuilder "%PDF-1.7`n"; $at = @()
  for ($i = 0; $i -lt $o.Count; $i++) { $at += $b.Length; [void]$b.Append("$($i + 1) 0 obj`n$($o[$i])`nendobj`n") }
  $x = $b.Length; [void]$b.Append("xref`n0 $($o.Count + 1)`n0000000000 65535 f `n")
  foreach ($a in $at) { [void]$b.Append(('{0:D10} 00000 n ' -f $a) + "`n") }
  [void]$b.Append("trailer`n<< /Size $($o.Count + 1) /Root 1 0 R $lock >>`nstartxref`n$x`n%%EOF`n")
  [IO.File]::WriteAllText($path, $b.ToString(), [Text.Encoding]::ASCII)
}

# a real video with no encoder: a minute of black 64x48 frames, uncompressed, with an index to seek by
function New-Avi($path) {
  $w = 64; $h = 48; $fps = 5; $count = 60 * $fps; $size = $w * $h * 3
  $b = New-Object IO.BinaryWriter (New-Object IO.MemoryStream)
  function Tag([string]$t) { $b.Write([Text.Encoding]::ASCII.GetBytes($t)) }
  function Nums { foreach ($v in $args) { $b.Write([int]$v) } }
  Tag 'RIFF'; Nums 0; Tag 'AVI '; Tag 'LIST'; Nums 192; Tag 'hdrl'
  Tag 'avih'; Nums 56 (1000000 / $fps) ($size * $fps) 0 16 $count 0 1 $size $w $h 0 0 0 0
  Tag 'LIST'; Nums 116; Tag 'strl'; Tag 'strh'; Nums 56; Tag 'vids'; Tag 'DIB '; Nums 0 0 0 1 $fps 0 $count $size -1 0; foreach ($v in 0, 0, $w, $h) { $b.Write([int16]$v) }
  Tag 'strf'; Nums 40 40 $w $h; $b.Write([int16]1); $b.Write([int16]24); Nums 0 $size 0 0 0 0
  Tag 'LIST'; Nums (4 + $count * (8 + $size)); Tag 'movi'
  $black = New-Object byte[] $size
  for ($i = 0; $i -lt $count; $i++) { Tag '00db'; Nums $size; $b.Write($black) }
  Tag 'idx1'; Nums (16 * $count); for ($i = 0; $i -lt $count; $i++) { Tag '00db'; Nums 16 (4 + $i * (8 + $size)) $size }
  [void]$b.Seek(4, 'Begin'); Nums ($b.BaseStream.Length - 8); $b.Flush()
  [IO.File]::WriteAllBytes($path, $b.BaseStream.ToArray())
}

Test-App 1 {
  $sorts = @{ Name = 'Ctrl+Alt+1'; Size = 'Ctrl+Alt+2' }
  $more = @{ Index = @{ GetLibrary = $false }; Explorer = @{ ShowPreviewPane = $true; SortHotkeys = $sorts } }
  # -Bad: the same keys mean something else
  if ($Bad) { $more.General = @{ HubHotkey = ''; Shortcuts = @{ newtab = 'Ctrl+J'; viewerfull = 'G'; delete = 'Ctrl+Delete'; viewerleave = 'Q'; rename = 'F3' } } }
  New-Data $more
  $P = "$T\pics"; $M = "$T\vids"; $D2 = "$T\docs"
  foreach ($f in $P, "$P\sub", $M, $D2) { [void][IO.Directory]::CreateDirectory($f) }
  Add-Type -AssemblyName System.Drawing
  $n = 0; foreach ($f in 'a.png', 'b.png', 'c.png', 'd.png', 'e.png') { $n += 16; $bmp = New-Object Drawing.Bitmap (2400 + $n), 1800; $bmp.Save("$P\$f"); $bmp.Dispose() }
  [IO.File]::WriteAllText("$P\my file.txt", 'x')
  New-Avi "$M\v1.avi"; Copy-Item "$M\v1.avi" "$M\v2.avi"
  New-Pdf "$D2\plain.pdf"; New-Pdf "$D2\form.pdf" -Form; New-Pdf "$D2\locked.pdf" -Locked; New-Pdf "$D2\note.pdf"
  # a library of its own without the subtitle search helper (and none is downloaded), so nothing is asked over the network
  [void][IO.Directory]::CreateDirectory("$S\lib")
  foreach ($piece in 'mpv', 'pdfium') { Copy-Item "$Library\$piece" "$S\lib\$piece" -Recurse }
  $env:FILEHUB_LIBRARY = "$S\lib"
  Start-Copy; Send "`"$P`""; Send '--window-command size=1200x800'

  # ------------------------------------------------------------ the list
  Sel 'a.png'; Focus list
  K Enter 'used \| state=Full shown=a.png' '53 Enter opens the file'
  # ------------------------------------------------------------ a picture, Full window and fullscreen
  Focus viewer
  K Right 'used \|.*shown=b.png' '21 Full: Right steps on'
  K Left 'used \|.*shown=a.png' '21 Full: Left steps back'
  K Right 'used \|.*shown=b.png' 'held arrow: the first step'
  K Right 'used \|.*shown=c.png' 'held arrow: it goes on' -Held
  K Left 'used \|' 'back'
  K Left 'used \|.*shown=a.png' 'back'
  K 1 'used \|' '21 1 is 100%'
  Is { [Math]::Abs((State).zoom - 100) -lt 1 } '21 the picture is at 100%'
  K Num0 'used \|' '21 Num0 is fit'
  Is { (State).zoom -lt 99 } '21 fitted again'
  K Ctrl+C 'used \|' '27 Full: Ctrl+C copies the image'
  Check ((Show-Log 'Test clipboard: copy image a.png' 1).Count -eq 1) '27 it is the image that is copied'
  K T 'used \|' '23 Full: T is frameless'
  K T 'used \|' '23 Full: T again, with a frame'
  K F 'used \| state=Fullscreen' '22 Full: F is fullscreen'
  K F 'used \| state=Full ' '22 F again is Full'
  K F11 'used \| state=Fullscreen' '22 F11 is fullscreen'
  K Esc 'used \| state=Full ' '25 Esc leaves fullscreen'
  K Esc 'used \| state=Full ' 'B1 held Esc goes no further' -Held
  K Esc 'used \| state=Split' '25 Esc again leaves Full window'
  Is { (State).listFocused } 'the list has the keys again'   # it takes them back a moment after the viewer goes
  Focus viewer
  K Right 'passed \| state=Split shown=a.png' '20 Split, image: Right is not the viewer''s'
  K Esc 'passed \| state=Split shown=a.png' '20 Split: Esc is not the viewer''s'
  K T 'passed \| state=Split' '23 Split: T is not taken'
  K F 'used \| state=Full ' '19 F in Split is Full window'
  K Alt+Left 'used \| state=Split.*at=pics' '24 Full: Alt+Left leaves the viewer, same folder'
  V full; Focus viewer
  K BrowserBack 'used \| state=Split.*at=pics' '24 Full: the Back key leaves the viewer'
  V full; Focus viewer
  K Ctrl+T 'used \|.*tabs=2' '15 Ctrl+T from the viewer is a new tab'
  K Ctrl+1 'used \|.*tabs=2' '26 Ctrl+1 is tab 1'
  K Ctrl+Num1 'used \|.*tabs=2' 'B8 Ctrl+numpad 1 is tab 1 too'
  K Ctrl+T 'used \|.*tabs=3' 'a new tab'
  K Ctrl+T 'used \|.*tabs=3' 'held Ctrl+T opens no more' -Held
  K Ctrl+W 'used \|.*tabs=2' 'closed'
  K Ctrl+W 'used \|' 'Ctrl+W closes a tab'
  # snap drag: any key ends it, Esc does only that
  Send "`"$P`""; Sel 'a.png'; V full; Focus viewer
  Drag 'holddrag 0.5 0.5 0.95 0.5 150'
  K Esc 'used \| state=Full shown=a.png' '1 snap drag, Esc: only the drag ends'
  Drag 'holddrag 0.5 0.5 0.95 0.5 150'
  K F5 'used \| state=Full' '1 snap drag, F5: ends it and refreshes'
  # slideshow (it starts fullscreen)
  V 'slideshow time=30'
  K P 'used \| state=Fullscreen' '8 P starts the slideshow'
  K Space 'used \|' '8 slideshow: Space pauses'
  Check ((Show-Log 'Slideshow: paused' 1).Count -eq 1) '8 paused'
  K Right 'used \| state=Fullscreen shown=b.png' '8 slideshow: Right steps'
  K Num0 'used \| state=Fullscreen shown=b.png' '9 slideshow: Num0 is the picture''s fit'
  K Esc 'used \| state=Full ' '8 Esc ends the slideshow'
  Check ((Show-Log 'Slideshow: ended' 1).Count -eq 1) '8 ended'
  # crop
  Sel 'c.png'; V full; Focus viewer
  Is { (State).stage -in 'sharp', 'full' } 'the picture is there'
  V 'crop start'
  Is { (State).crop } '6 cropping'
  Focus viewer
  K Right 'used \|.*shown=c.png' '6 crop: Right does nothing'
  $copies = @(Show-Log 'Test clipboard:' 50).Count
  K Ctrl+C 'used \|' '7 crop: Ctrl+C is swallowed'
  Check (@(Show-Log 'Test clipboard:' 50).Count -eq $copies) '7 crop: nothing copied'
  Focus '"Cancel crop"'
  K Enter 'used \|' '6 crop: Enter on the Cancel button presses it'
  Is { !(State).crop } '6 cancelled by it'
  V 'crop start'; Focus viewer
  K Esc 'used \| state=Full ' '6 crop: Esc cancels'
  Is { !(State).crop } '6 cancelled'
  V split

  # ------------------------------------------------------------ quick preview
  Sel 'a.png'; Focus list
  K Space 'used \| state=Split.*preview=True' '10 Space opens the quick preview'
  K Space 'used \|.*preview=True' '11 held Space: opened once, stays' -Held
  K Right 'used \|.*sel=b.png.*preview=True' '12 preview: Right is the next file'
  K Left 'used \|.*sel=a.png' '12 preview: Left the one before'
  K Space 'used \|.*preview=False' '10 Space closes it'
  K Space 'used \|.*preview=True' 'open again'
  K Esc 'used \| state=Split.*preview=False' '10 Esc closes it'
  K Esc 'used \|.*state=Split|passed \| state=Split' '11 held Esc does nothing more' -Held
  K Space 'used \|.*preview=True' 'open again'
  K Enter 'used \| state=Full.*shown=a.png.*preview=False' '14 preview: Enter closes it and opens the file'
  V split; Focus list
  K Space 'used \|.*preview=True' 'open again'
  K F2 'used \|.*preview=False.*keys=TextBox RenameBox' '14 preview: F2 closes it and renames'
  K Esc 'used \|' '42 rename: Esc cancels'
  Sel 'a.png|b.png'; Focus list
  K Space 'used \|.*preview=True' 'two selected: preview'
  K Right 'used \|.*picked=2.*preview=True' '12 two selected: Right does nothing'
  K Esc 'used \|.*preview=False' 'closed'
  Sel 'a.png|b.png|c.png'; Focus list
  K Space 'used \|.*preview=True' 'three selected: preview'
  K Delete 'used \|.*preview=False' '13 three selected, Delete only closes'
  Check ((Test-Path "$P\a.png") -and (Test-Path "$P\b.png") -and (Test-Path "$P\c.png")) '13 nothing deleted'
  Sel 'e.png'; Focus list
  K Space 'used \|.*preview=True' 'one selected: preview'
  K Delete 'used \|' '13 one selected, Delete'
  Check (Wait-Until { !(Test-Path "$P\e.png") } 'e.png recycled' 8 -Try) '13 one selected: recycled'
  K Esc '.' 'preview shut'

  # ------------------------------------------------------------ the list's own keys and the window's
  Sel 'a.png'; Focus list
  K M '.' 'type-ahead m'
  K Y '.' 'type-ahead y'
  K Space '.*preview=False' '16 typing ahead: Space is not the preview'
  K F 'sel=my file.txt' '16 "my f" finds the file'
  Sel 'd.png'; Focus list
  K F2 'used \|.*keys=TextBox RenameBox' '54 F2 renames in place'
  K Delete '.*keys=TextBox RenameBox' '42 rename: Delete is the box''s'
  K Ctrl+Z '.*keys=TextBox RenameBox' '42 rename: Ctrl+Z is the box''s'
  K Ctrl+C '.*keys=TextBox RenameBox' '42 rename: Ctrl+C is the box''s'
  K Alt+Enter '.*keys=TextBox RenameBox' '43 rename: Alt+Enter is not the list''s properties'
  K F5 'used \|' '43 rename: F5 refreshes'
  K Esc '.' '42 rename: Esc'
  Check (Test-Path "$P\d.png") '42 the file is still there'
  Focus list
  Sel 'a.png|b.png|c.png'; Focus list
  K Ctrl+C 'used \|' '53 list Ctrl+C'
  Check ((Show-Log 'Test clipboard: copy of 3' 1).Count -eq 1) '53 copies the three files'
  K Ctrl+A 'used \|.*picked=(5|6)' 'Ctrl+A selects all'
  K Ctrl+Shift+N 'used \|' '53 Ctrl+Shift+N new folder'
  Check (Wait-Until { @(Get-ChildItem $P -Directory).Count -eq 2 } 'the new folder' 8 -Try) '53 the folder is made'
  K Esc '.' 'the new folder''s name box shut'
  Focus list
  K Ctrl+Z 'used \|' 'Ctrl+Z undoes'
  Check (Wait-Until { @(Get-ChildItem $P -Directory).Count -eq 1 } 'the undo' 8 -Try) 'the new folder is undone'
  Sel 'sub'; Focus list
  K Enter 'used \|.*at=sub' '53 Enter opens a folder'
  Focus list
  K Backspace 'used \|.*at=pics' '53 Backspace goes up'
  Focus list
  K Alt+Left 'used \|.*at=sub' '24 Split: Alt+Left goes back a folder'
  K Alt+Up 'used \|.*at=pics' 'Alt+Up goes up'
  Focus list
  K Ctrl+Shift+6 'used \|.*view=Details' 'Ctrl+Shift+6 is Details'
  K Ctrl+Alt+2 'used \|.*sort=Size' '45 list: a sort hotkey sorts'
  K Ctrl+Alt+1 'used \|.*sort=Name' 'back to Name'

  # ------------------------------------------------------------ text boxes
  Focus search
  K Ctrl+Alt+E '.*keys=TextBox SearchBox' '44 search box: AltGr+E stays'
  K Ctrl+Alt+2 '.*sort=Name.*keys=TextBox SearchBox' '45 search box: a Ctrl+Alt sort hotkey does nothing'
  K Alt+D 'used \|.*keys=TextBox AddressBox' '44 Alt+D goes to the address'
  K Esc '.*keys=ListView' '46 address: Esc leaves it for the list'
  K Ctrl+F 'used \|.*keys=TextBox SearchBox' '44 Ctrl+F goes to search'
  K Ctrl+F 'used \|.*keys=TextBox SearchBox' '44 Ctrl+F refocuses search'
  K Ctrl+Z '.*keys=TextBox SearchBox' 'search box: Ctrl+Z is the box''s'
  K Alt+Z '.*keys=TextBox SearchBox' 'B7 search box: Alt+Z undoes no file'
  Check (!(Test-Path "$P\e.png")) 'B7 the deleted file stays deleted'
  K Esc '.' 'search box: Esc'

  # ------------------------------------------------------------ video
  Go $M
  Sel 'v1.avi'; Focus list
  V split
  Wait-Quiet; $was = (State).windowMpv.pause   # empty while no player is up yet
  K Space 'used \|.*preview=False' '17 list, video: Space is play/pause'
  Check (Wait-Until { $null -ne (State).windowMpv.pause -and (State).windowMpv.pause -ne $was } 'the toggle' 8 -Try) '17 played or paused' "was '$was', now '$((State).windowMpv.pause)' stage=$((State).stage)"
  K K 'passed \|' '18 list, video: K is not a media key'
  K M 'passed \|' '18 list, video: M is type-ahead'
  Focus viewer
  [void](Wait-Until { V 'seek 20'; [double]((State).windowMpv.'time-pos') -ge 19 } 'the player takes a seek' 10 -Try)   # a seek before the file is loaded is dropped
  K Right 'used \|.*shown=v1.avi' '19 viewer, video: Right seeks'
  Check (Wait-Until { [double]((State).windowMpv.'time-pos') -gt 24 } 'the seek' 5 -Try) '19 5 s on' "$((State).windowMpv | ConvertTo-Json -Compress -Depth 1) app said: $((Show-Log 'mpv|[Vv]ideo|WARN|ERROR' 10) -join ' / ')"
  K Left 'used \|' '19 Left seeks back'
  K Ctrl+Right 'used \|.*shown=v2.avi' '19 Ctrl+Right is the next file'
  K F 'used \| state=Full ' '19 F is Full window'
  Check (Wait-Until { $null -ne (State).mpv.pause } 'mpv' 8 -Try) 'the video is there'
  # uosc's subtitle search
  V 'input "script-binding uosc/download-subtitles"'
  Check (Wait-Until { (State).mpv.menu -eq 'download-subtitles' } 'the search menu' 8 -Try) '2 subtitle search opens'
  K A 'used|passed' '2 search: a letter goes to it'
  K Ctrl+Alt+E '.*tabs=1' '2 search: AltGr is no shortcut'
  K Backspace 'used \|.*at=vids' '3 search: Backspace is its own'
  K F11 'used \| state=Fullscreen' '4 search: F11 still toggles fullscreen'
  K F11 'used \| state=Full ' 'and back'
  K Ctrl+T 'used \|.*tabs=2' '4 search: Ctrl+T is a new tab'
  K Ctrl+W 'used \|.*tabs=1' 'closed again'
  V split; Focus list; Wait-Quiet
  # asking again closes a menu that is still open: only ask when the new tab took it away
  if ((State).mpv.menu -ne 'download-subtitles') { V 'input "script-binding uosc/download-subtitles"' }
  Check (Wait-Until { (State).mpv.menu -eq 'download-subtitles' } 'the search menu' 8 -Try) '5 search beside the list'
  K Enter 'used \| state=Full ' '5 search open beside the list, list focused: Enter opens the file'
  Go $P

  # ------------------------------------------------------------ PDF
  Go $D2
  Sel 'plain.pdf'; V full
  Check (Wait-Until { (State).pdf.pages -eq 3 } 'the PDF' 15 -Try) 'the PDF is open'
  Focus viewer
  K PageDown 'used \|' '28 PDF: Page Down scrolls'
  Check ((State).pdf.offset -ne '0,0') '28 it scrolled' "$((State).pdf.offset)"
  K Home 'used \|' '28 Home'
  K Ctrl+A 'used \|' '28 Ctrl+A selects page text'
  K Ctrl+F 'used \|.*keys=MediaPane' '31 viewer: Ctrl+F is the PDF''s'
  Check (Wait-Until { (State).pdf.find } 'the find bar' 5 -Try) '31 the find bar opens'
  V 'pdf find Page'
  Focus viewer
  Check (Wait-Until { (State).pdf.find.hits -ge 3 } 'the hits' 8 -Try) 'found'
  $was = (State).pdf.find.count
  K F3 'used \|' '30 F3 is the next hit'
  Check (Wait-Until { (State).pdf.find.count -ne $was } 'the next hit' 5 -Try) '30 moved on'
  Focus PdfFindBox
  K Ctrl+F 'used \|' '32 find box: Ctrl+F refocuses it'
  K F5 'used \| state=Full' '32 F5 from the find box refreshes'
  Focus PdfFindBox
  K Ctrl+Shift+Left 'tiles=0.*keys=TextBox PdfFindBox' '52 text box: Ctrl+Shift+Left is not snap'
  K Alt+Left 'used \| state=Split' 'B11 Full, text box: Alt+Left leaves the viewer'
  V full; V 'pdf find Page'
  Focus viewer
  K Esc 'used \| state=Full ' '30 Esc closes find, stays Full'
  Check (!(State).pdf.find) '30 find closed'
  # marks: redact tool, then a box and Delete
  V 'pdf markup'; V 'pdf tool Redact'; Focus viewer
  K Delete 'used \| state=Full' '34 redact tool: Delete is not the file''s'
  Check (Test-Path "$D2\plain.pdf") '34 the file is kept'
  V 'pdf tool Box'
  K Esc 'used \| state=Full' '35 Esc drops the tool'
  Check (!(State).pdf.markup.tool -and (State).state -eq 'Full') '35 tool dropped, still Full'
  V 'pdf tool Box'; Drag 'drag 0.3 0.3 0.6 0.5 120'
  Check (Wait-Until { (State).pdf.markup.marks -match 'Box' } 'the mark' 8 -Try) 'a box mark is made'
  V 'pdf tool Box'; Focus viewer; K Esc 'used \|' 'tool off'
  V 'pdf comments'; V 'pdf comment 0'; Focus viewer
  Check (Wait-Until { (State).pdf.markup.selected } 'a selected mark' 8 -Try) 'the mark is selected'
  K Delete 'used \| state=Full' '33 Delete takes the mark'
  Check ((Wait-Until { !((State).pdf.markup.marks -match 'Box') } 'the mark gone' 8 -Try) -and (Test-Path "$D2\plain.pdf")) '33 the mark goes, the file stays'
  V 'pdf discard'; V 'pdf discard'
  V 'pdf tab'   # the sidebar is open already, on the notes
  $f = Send '--focus PdfThumbs' -Log 'Test focus PdfThumbs' -Seconds 8; Check ($f -match 'ListBox') '29 the thumbnails take the keys' $f
  $was = (State).pdf.offset
  K Space 'state=Full.*keys=ListBox' '29 sidebar focused: Space is the sidebar''s'
  Check ((State).pdf.offset -eq $was) '29 the page did not scroll' "$was to $((State).pdf.offset)"
  K Down 'state=Full' '29 Down is the sidebar''s'
  K Enter 'state=Full' '29 Enter is the sidebar''s'
  V 'pdf sidebar'
  V close

  # a note being typed
  Sel 'note.pdf'; V full
  Check (Wait-Until { (State).pdf.pages -eq 3 } 'the PDF' 15 -Try) 'the note PDF is open'
  V 'pdf markup'; V 'pdf tool Note'; Drag 'pointer down 0.4 0.4'; Drag 'pointer up 0.4 0.4'
  Focus PdfMarkText
  K X 'keys=TextBox PdfMarkText' '40 note box: a letter is typed'
  K Shift+Enter 'keys=TextBox PdfMarkText' '40 Shift+Enter does not commit'
  K Enter 'used \| state=Full' '40 Enter commits'
  Check (Wait-Until { (State).pdf.markup.marks -match 'Note' } 'the note' 8 -Try) '40 the note is there'
  V 'pdf tool Note'; Drag 'pointer down 0.6 0.6'; Drag 'pointer up 0.6 0.6'
  Focus PdfMarkText
  K Y 'keys=TextBox PdfMarkText' 'typed'
  K Esc 'used \| state=Full' '40 Esc drops the note being typed'
  Check (@((State).pdf.markup.marks -split '; ' | Where-Object { $_ -match 'Note' }).Count -eq 1) '40 only the committed one' "$((State).pdf.markup.marks)"
  V 'pdf discard'; V 'pdf discard'; V close

  # a password box
  Sel 'locked.pdf'; V split
  Check (Wait-Until { (State).pdf.problem -match 'Password' } 'the password box' 15 -Try) '41 the locked PDF asks' "$((State).pdf.problem)"
  Focus PdfPassword
  K X 'keys=PasswordBox PdfPassword' '41 typed'
  K Esc 'used \| state=Split' '41 password box: Esc is the box''s, the viewer stays'
  V close

  # fillable form: undo keys are the form's while the viewer has them
  Sel 'form.pdf'; Focus list
  K F2 'used \|.*keys=TextBox RenameBox' 'rename for something to undo'
  K Q 'keys=TextBox RenameBox' '42 rename: a letter replaces the name'
  K Enter 'used \|' '42 rename: Enter commits'
  Check (Wait-Until { Test-Path "$D2\q.pdf" } 'the rename' 8 -Try) 'renamed'
  Sel 'q.pdf'; V full
  Check (Wait-Until { (State).pdf.form.fields -eq 2 } 'the form' 15 -Try) 'the form is open'
  Focus viewer
  K Ctrl+Z 'used \|' '36 form: Ctrl+Z with nothing to undo is the form''s'
  K Alt+Z 'used \|' '36 form: Alt+Z too'
  Check (Test-Path "$D2\q.pdf") '36 no file was undone'
  V 'pdf field name'; Check (Wait-Until { (State).pdf.form.editor } 'the field' 10 -Try) 'in the text field'
  Focus PdfField
  K Ctrl+Z 'used \|' '37 fresh form field: Ctrl+Z is the form''s undo'
  V 'pdf field name'; Focus PdfField
  K A '.*keys=TextBox' '38 form field: a letter is typed'
  K Ctrl+Z 'passed \|' '37 typed field: Ctrl+Z is left to the box'
  K Delete '.*tabs=1.*keys=TextBox' '38 form field: Delete is the field''s'
  K F11 '.*state=Full ' '38 form field: F11 does nothing'
  V 'pdf escape'; V 'pdf field tick'
  Check (Wait-Until { (State).pdf.form.editor -match '^tick ' } 'the tick box' 8 -Try) 'on the tick box' "$((State).pdf.form.editor)"
  $was = (State).pdf.form.values
  Focus PdfCheck
  K Space 'used \|' '39 tick box: Space'
  Check (Wait-Until { (State).pdf.form.values -ne $was } 'the toggle' 8 -Try) '39 Space toggled it' "$was / $((State).pdf.form.values)"
  V 'pdf discard'; V 'pdf discard'
  V close; Focus list
  K Ctrl+Z 'used \|' '36 list focused: Ctrl+Z is the file undo'
  Check (Wait-Until { Test-Path "$D2\form.pdf" } 'the rename undone' 8 -Try) '36 the rename is undone'

  # ------------------------------------------------------------ tiles
  Go $P
  Sel 'a.png'; V full; Drag 'drag 0.5 0.5 0.95 0.5 150'
  Check (Wait-Until { @((State).windows[0].tiles).Count -eq 2 } 'two tiles' 8 -Try) 'two tiles'
  Send '--window-command tile=1' | Out-Null; Focus list
  K Space '.*preview=False' '51 tiles: Space opens no preview'
  K Ctrl+2 'used \|.*tiles=2' '51 Ctrl+2 picks a tile'
  K Ctrl+Tab 'used \|.*tiles=2' '51 Ctrl+Tab goes round the tiles'
  Send '--window-command tile=1' | Out-Null; Focus list
  K F11 'used \|.*tiles=2' '50 folder tile: F11 is window fullscreen'
  Check (Wait-Until { (State).windows[0].fullscreen } 'fullscreen' 5 -Try) '50 fullscreen'
  K F11 'used \|' 'and back'
  Send '--window-command tile=2' | Out-Null; Focus divider
  K Right 'shown=a.png.*tiles=2' 'B6 a focused divider keeps its arrows'
  Focus viewer
  K Esc 'used \|.*tiles=2' '48 viewer tile: Esc is back to its folder'
  K Esc 'used \|.*tiles=2' '48 held Esc: one step only' -Held
  Send '--window-command tile=1' | Out-Null; Focus list
  K Esc 'used \|.*tiles=0' '48 folder tile: Esc closes it'
  # snap with a key, and a tiled PDF's find bar
  Send '--window-command size=1200x800' | Out-Null
  Sel 'a.png'; V full; Focus viewer
  K Ctrl+Shift+Left 'used \|.*tiles=2' '52 Full: Ctrl+Shift+Left snaps'
  Send '--window-command tile=2' | Out-Null
  Go $D2; Sel 'plain.pdf'; V full   # a PDF can't snap itself: it opens in the folder tile
  Check (Wait-Until { (State).pdf.pages -eq 3 } 'the PDF tile' 15 -Try) 'the PDF in its tile'
  V 'pdf find Page'; Focus viewer
  K Esc 'used \| state=Full.*tiles=2' '49 tiled, PDF find open: Esc closes find only'
  Check (!(State).pdf.find) '49 find closed'
  Send '--window-command closetile' | Out-Null
  V split

  # a "Pick in FileHub" window
  $n = @((State).windows).Count
  Send "--pick `"$P`"" | Out-Null
  Check (Wait-Until { @((State).windows).Count -eq $n + 1 } 'the pick window' 8 -Try) 'a pick window is open'
  Focus address
  K Esc 'keys=ListView' '46 pick window: Esc leaves the address box'
  Check (@((State).windows).Count -eq $n + 1) '46 the window stays'
  Sel 'a.png'; V full; Focus viewer
  K Esc 'used \| state=Split' '47 pick window, Full: the first Esc leaves the viewer'
  Focus list
  K Esc 'used \|' '47 pick window, list focused: Esc closes it'
  Check (Wait-Until { @((State).windows).Count -eq $n } 'the window gone' 8 -Try) '47 it closed'
  Check $true 'ran to the end'
  Get-ChildItem "$D\logs\stall*" -ErrorAction SilentlyContinue | Select-Object -First 1 | ForEach-Object { "STALL:"; Get-Content $_.FullName -TotalCount 40 }
}
"KEYS: $($script:failed.Count) bad"
