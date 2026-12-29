# One key per action per area (docs\plans\one-key-per-action.md), on the running app: every area's real buttons (the Alt
# badges, uosc's too) and real menus are dumped and compared with the table below, a button or entry that names no action
# or an action the table doesn't know fails, and the keys are pressed. Background test mode, hidden desktop. Nothing opens
# a program: badge presses are only harmless ones. -Bad rebinds one key in each area: it fails only if every area noticed.
# -Only Start,Taskbar runs just those areas (a repair rerun); -Keep leaves the copy's folder and log to be read.
param([string]$Library, [string]$Exe, [switch]$Bad, [string]$Only, [switch]$Keep)
function Want([string]$area) { !$Only -or ($Only -split '[, ]') -contains $area }
if (!$Library) { $Library = "$(if ($env:TESTS_PROJECT) { $env:TESTS_PROJECT } else { "$PSScriptRoot\..\.." })\FileHub-Library" }
# an agent's copy has no library of its own: the project's
if (!(Test-Path "$Library\mpv") -and $PSScriptRoot -match '^(.+?)\\\.claude\\worktrees\\') { $Library = "$($Matches[1])\FileHub-Library" }
foreach ($piece in 'mpv', 'pdfium') { if (!(Test-Path "$Library\$piece")) { "CANNOT TEST: no $piece in $Library"; exit 1 } }
. "$PSScriptRoot\lib.ps1" -Name onekey -Library (Resolve-Path -LiteralPath $Library).ProviderPath -Exe $Exe

# ------------------------------------------------------------ the table: a button's shortcut id and a menu's entry id to the key it says
# (an id may start with "=": a fixed key, "=G=G"; "-" is a button that says it has no action)
function Table([string]$pairs) { $h = @{}; foreach ($p in -split $pairs) { if ($p -match '^(=?[^=]+)=(.*)$') { $h[$Matches[1]] = $Matches[2] } }; $h }
$viewer = 'viewerfull=F viewerfullscreen=Shift+F viewerleave=Esc viewerinfo=Shift+Q vieweropenwith=Shift+T viewerfolder=Shift+B '
$zoom = 'viewerprev=Z viewernext=X viewerzoomout=Q viewerzoomin=W viewerfit=Oem3 viewer100=1 viewerrotate=R viewerrotateleft=Shift+R '
$viewerEntries = 'fullwindow=F fullscreen=Shift+F leavefullscreen=Shift+F backtofiles=Esc openwith=Shift+T showinfolder=Shift+B snapleft=Ctrl+Shift+Q snapright=Ctrl+Shift+E '
$Buttons = @{
  Explorer = Table 'cut=X copy=C paste=V rename=R delete=D back=Alt+A forward=Alt+S up=Alt+W refresh=F5 openterminal=G preview=Alt+V newtab=T closetab=W dual=Shift+D collapsegroups=Shift+W expandgroups=Shift+X search=F address=Alt+D'
  Picture  = Table "$viewer $zoom viewercrop=C viewerfliph=Shift+G viewerflipv=Shift+V viewercopy=Ctrl+C"
  Video    = Table "$viewer viewerplay=K viewermute=B viewerprevfile=Shift+A viewernextfile=Shift+D viewervideocrop=R =G=G =Shift+G=Shift+G"
  Pdf      = Table "$viewer $zoom viewerfitpage=Shift+Oem3 search=Ctrl+F viewermarkup=E viewerprint=Ctrl+R viewersave=Ctrl+S viewersaveas=Ctrl+Shift+S pdfhighlight=G pdfunderline=V pdfstrike=Shift+V"
  Pages    = Table 'viewerrotate=R viewerrotateleft=Shift+R viewerdelete=Delete undo=Ctrl+Z viewerredo=Ctrl+Shift+Z viewersaveas=Ctrl+Shift+S =Esc=Esc'
  Hub      = Table 'search=F help=F1 =Esc=Esc'
  Start    = @{}
  Taskbar  = Table 'bardesktop=D'
}
$Buttons.Picture['=Enter'] = 'Enter'; $Buttons.Picture['=Esc'] = 'Esc'   # the crop bar's
$Buttons.Video['=D'] = 'D'   # the speed button: its menu letter is its badge
$Entries = @{
  Explorer = Table 'open=E newtab=Shift+E newwindow=Shift+R openwith=Shift+Q openterminal=G openhub=Shift+G cut=X copy=C paste=V pasteinto=V rename=R delete=D selectall=A compress=B copypath=Shift+C showinexplorer=Shift+A pin=Shift+S properties=Q undo=Z redo=Shift+Z newfolder=Shift+F win:newfolder=Shift+F refresh=F5 view1=Shift+1 view2=Shift+2 view3=Shift+3 view4=Shift+4 view5=Shift+5 view6=Shift+Oem3 collapsegroups=Shift+W expandgroups=Shift+X compare=Shift+F2'
  Picture  = Table "$viewerEntries copyimage=Ctrl+C rotateright=R rotateleft=Shift+R crop=C slideshow=G"
  Video    = Table "$viewerEntries play=K pause=K mute=B screenshot=S crop=R properties=Shift+R subtitles=G audiotrack=Shift+G speed=D"
  Pdf      = Table "$viewerEntries copy=Ctrl+C selectall=Ctrl+A find=Ctrl+F markuptools=E print=Ctrl+R documentproperties=Shift+Q highlight=G underline=V strikethrough=Shift+V edittext=Shift+E deletemarkup=Delete copylinkaddress=Shift+C save=Ctrl+S undo=Ctrl+Z redo=Ctrl+Shift+Z"
  Hub      = Table 'open=E cut=X copy=C paste=V pasteinto=V rename=R delete=D copypath=Shift+C properties=Q openfolder=Shift+E opencontainingfolder=Shift+E'
  Start    = Table 'open=E openfilelocation=Shift+A pin=Shift+S pintostart=Shift+S unpinfromstart=Shift+S copy=C copypath=Shift+C openterminal=G openwith=Shift+Q properties=Q'
  Taskbar  = Table 'restore=E minimize=Z maximize=A closewindow=C closeallwindows=Shift+C pintotaskbar=Shift+S unpinfromtaskbar=Shift+S taskmanager=T showthedesktop=D taskbarsettings=S'
}

function P([string]$chord) { Send "--press $chord" -Log "Test press $($chord):" -Seconds 8 }
function K([string]$chord, [string]$want, [string]$what) { $line = P $chord; if ($line -and $line -notlike 'FAIL*') { Check ($line -cmatch $want) $what $line } }
function Focus($part) { Send "--focus `"$part`"" -Log "Test focus $part" -Seconds 8 | Out-Null }
function V([string]$cmd) { Send "--viewer $cmd" -Log "Test viewer $($cmd.Split(' ')[0]):" -Seconds 8 | Out-Null }
function Count([string]$what) { @(Log | Select-String $what -SimpleMatch).Count }
function Go($folder) { Send "--address `"$folder`"" | Out-Null; Wait-Quiet }
function Stage { Remove-Item "$S\state.json" -ErrorAction SilentlyContinue; Send "--viewer-state `"$S\state.json`"" -NoWait; [void](Wait-Until { (Test-Path "$S\state.json") -and (Get-Content "$S\state.json" -Raw) -match '\}\s*$' } 'the state' 8 -Try); Get-Content "$S\state.json" -Raw -ErrorAction SilentlyContinue }

# taps Alt, checks every badge against the area's table, and leaves the badges up unless -Close
function Badges([string]$area, [string]$where, [string[]]$must, [switch]$Close, [string[]]$taken) {
  $n = Count 'KeyTips: shown'
  P Alt | Out-Null
  $all = @(Log | Select-String 'KeyTips: shown' -SimpleMatch)
  if ($all.Count -le $n) { Check $false "$where badges" 'none came up'; return }
  $head = $all[-1].Line
  $shown = @(($head -replace '^.*? ms: ', '' -replace ' \|\s*$', '') -split ' \| ')
  $wrong = @(); $seen = @{}
  foreach ($b in $shown) {
    if ($b -notmatch '^([^=]*)=(.*) \[(.*)\]$') { $wrong += "unreadable: $b"; continue }
    $code, $name, $id = $Matches[1], $Matches[2], $Matches[3]
    if (!$id) { if ($name -match '^(Button|ToggleButton|RepeatButton|CheckBox|uosc)\b') { $wrong += "names no action: $name" }; continue }
    if ($id -eq '-') { continue }
    if ($Buttons[$area].ContainsKey($id)) {
      if ($code -ceq $Buttons[$area][$id]) { $seen[$id] = $true }
      elseif ($seen[$id] -ne $true) { $seen[$id] = "$code on $name" }
    }
    # round a viewer beside the list stand the Explorer's own buttons, on leftover letters; any other unknown id is wrong
    # and in the Explorer, the side pane's Full window button stands beside the list
    elseif (!($area -in 'Picture', 'Video', 'Pdf' -and $Buttons.Explorer.ContainsKey($id)) -and !($area -eq 'Explorer' -and $id -eq 'viewerfull')) { $wrong += "$id isn't in the $area table ($code on $name)" }
  }
  # a second button of an action in another pane has a leftover letter: one with the action's key is enough
  $wrong += @($seen.Keys | Where-Object { $seen[$_] -ne $true -and $_ -notin $taken } | ForEach-Object { "$_ is $($seen[$_]), not $($Buttons[$area][$_])" })
  $wrong += @($must | Where-Object { $seen[$_] -ne $true } | ForEach-Object { "no $_ badge" })
  Verdict ($head -match " area $area " -and !$wrong) "$where badges say the table's keys" "$($wrong -join '; ')  --  $($shown -join ' | ')"
  if ($Close) { P Esc | Out-Null }
}
# opens a menu, checks every entry of every level, closes it
function Menu([string]$area, [string]$open, [string]$where, [string[]]$must) {
  $file = "$S\menu.txt"; Remove-Item $file -ErrorAction SilentlyContinue
  if ($open -ne '-') { Send $(if ($open) { "--menu open `"$open`"" } else { '--menu open' }) | Out-Null; Wait-Quiet }
  $n = Count 'Test menu dump:'
  Send "--menu dump `"$file`"" | Out-Null
  [void](Wait-Until { (Count 'Test menu dump:') -gt $n } "$where menu dump" 15 -Try)
  if (!(Test-Path $file)) { Check $false "$where menu" "it did not open: $(P F24)"; return }   # says where the pane and the keys are
  $wrong = @(); $ids = @{}
  foreach ($line in Get-Content $file -Encoding UTF8) {
    $level, $id, $letter, $on, $label, $in, $kind = $line -split "`t"
    if ($kind -eq 'UNDECLARED') { $wrong += "names no action: $id '$label'" }
    if ($in -ne $area) { $wrong += "$id is in $in" }
    if ($kind -eq 'action') { $ids[$id] = $true; if (!$Entries[$area].ContainsKey($id)) { $wrong += "$id isn't in the table" } elseif ($letter -cne $Entries[$area][$id]) { $wrong += "$id is $letter, not $($Entries[$area][$id])" } }
    elseif ($Entries[$area].ContainsKey($id)) { $wrong += "$id has no action, though the table gives it $($Entries[$area][$id])" }
  }
  $wrong += @($must | Where-Object { !($ids.Keys -like $_) } | ForEach-Object { "no $_ entry" })
  if ($wrong) { $wrong += "app said: $((Show-Log 'Test menu|Test focus|WARN|ERROR|stall|froze' 8) -join ' / ')" }
  Verdict (!$wrong) "$where menu says the table's keys" "$($wrong -join '; ')  --  $((Get-Content $file | ForEach-Object { ($_ -split "`t")[1] }) -join ' ')"
  Send '--menu close' | Out-Null
}
# a failed check's words, kept for -Bad
function Verdict($ok, [string]$what, [string]$more) { if (!$ok) { $script:why += "$what $more" }; Check $ok $what $more }
# new log lines only: the same key may have run the same action somewhere else before
function Ran([string]$chord, [string]$id, [string]$what) {
  $line = "Keys: $([regex]::Escape($chord)) -> \w+ -> $id$"; $n = @(Show-Log $line 9999).Count
  P $chord | Out-Null
  Verdict (@(Show-Log $line 9999).Count -gt $n) $what "no '$chord -> $id' in the log"
}

# a real video with no encoder: black 64x48 frames, uncompressed, with an index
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
# two seconds of silence: in 8-bit sound silence is 128, and 0 is a full-volume pop on the owner's headphones
function New-Wav($path) {
  $b = New-Object IO.BinaryWriter (New-Object IO.MemoryStream)
  function Tag([string]$t) { $b.Write([Text.Encoding]::ASCII.GetBytes($t)) }
  Tag 'RIFF'; $b.Write([int]16036); Tag 'WAVE'; Tag 'fmt '; $b.Write([int]16); $b.Write([int16]1); $b.Write([int16]1); $b.Write([int]8000); $b.Write([int]8000); $b.Write([int16]1); $b.Write([int16]8)
  Tag 'data'; $b.Write([int]16000); $b.Write([byte[]](,128 * 16000)); $b.Flush()
  [IO.File]::WriteAllBytes($path, $b.BaseStream.ToArray())
}
# two pages of text
function New-Pdf($path) {
  $text = 'BT /F1 24 Tf 72 400 Td (One key test) Tj ET'
  $o = @('<< /Type /Catalog /Pages 2 0 R >>', '<< /Type /Pages /Kids [3 0 R 6 0 R] /Count 2 >>', '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>',
    '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>', "<< /Length $($text.Length) >>`nstream`n$text`nendstream",
    '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>')
  $b = New-Object Text.StringBuilder "%PDF-1.7`n"; $at = @()
  for ($i = 0; $i -lt $o.Count; $i++) { $at += $b.Length; [void]$b.Append("$($i + 1) 0 obj`n$($o[$i])`nendobj`n") }
  $x = $b.Length; [void]$b.Append("xref`n0 $($o.Count + 1)`n0000000000 65535 f `n")
  foreach ($a in $at) { [void]$b.Append(('{0:D10} 00000 n ' -f $a) + "`n") }
  [void]$b.Append("trailer`n<< /Size $($o.Count + 1) /Root 1 0 R >>`nstartxref`n$x`n%%EOF`n")
  [IO.File]::WriteAllText($path, $b.ToString(), [Text.Encoding]::ASCII)
}

$why = @()
Test-App 1 -Keep:$Keep {
  $more = @{ Viewer = @{ Mute = $true }; Index = @{ GetLibrary = $false }; Explorer = @{ ShowPreviewPane = $true; SortHotkeys = @{ Name = 'Ctrl+Alt+1'; Ascending = 'Ctrl+Alt+PageUp' } }; StartMenu = @{ Style = 'Tiles' }
             Taskbar = @{ Enabled = $true; Pins = @(); GroupWindows = $false; WindowsShown = 'AllMonitors'; TrayIcons = @{ 'FileHub-Network' = $false } } }
  # -Bad: one key of each area means something else
  if ($Bad) { $more.General = @{ HubHotkey = ''; Shortcuts = @{ copy = 'Ctrl+K'; viewercrop = 'K'; viewermute = 'N'; pdfhighlight = 'H'; openfolder = 'Ctrl+J'; pin = 'Ctrl+K'; barclose = 'X'; viewersaveas = 'Ctrl+J' } } }
  New-Data $more
  [IO.File]::WriteAllText("$D\settings.json", ([IO.File]::ReadAllText("$D\settings.json") -replace '^\{', '{"Version":99,'))
  $G = "$T\stuff"; $P = "$T\pics"; $M = "$T\vids"; $D2 = "$T\docs"
  foreach ($f in $G, "$G\zzsub", $P, $M, $D2) { [void][IO.Directory]::CreateDirectory($f) }
  [IO.File]::WriteAllText("$G\words.txt", 'one two')
  Add-Type -AssemblyName System.Drawing
  foreach ($f in 'a.png', 'b.png') { $bmp = New-Object Drawing.Bitmap 1600, 1200; $bmp.Save("$P\$f"); $bmp.Dispose() }
  New-Avi "$M\v1.avi"; New-Wav "$M\s1.wav"; New-Pdf "$D2\plain.pdf"
  [void][IO.Directory]::CreateDirectory("$S\lib")
  foreach ($piece in 'mpv', 'pdfium') { Copy-Item "$Library\$piece" "$S\lib\$piece" -Recurse }
  $env:FILEHUB_LIBRARY = "$S\lib"
  Start-Copy; Send "`"$G`""; Send '--window-command size=1500x900'

  # ------------------------------------------------------------ File Explorer
  if (Want 'Explorer') {
  V 'select words.txt'; Focus list
  Badges Explorer 'Explorer' @('cut', 'copy', 'paste', 'rename', 'delete', 'refresh', 'openterminal', 'preview', 'newtab', 'closetab', 'dual', 'search', 'address')
  # a bare letter with no badge must not be an action: Z is Undo only with Ctrl
  $undo = Count '-> undo'; P Z | Out-Null; Check ((Count '-> undo') -eq $undo) 'Explorer badges: a bare Z undoes nothing'
  # Shift+R is nobody's key: it mustn't press R's badge (Rename), as Shift+W mustn't close the tab or Shift+X cut
  $n = Count 'KeyTips: R -> '; P Shift+R | Out-Null; Wait-Quiet
  Verdict ((Count 'KeyTips: R -> ') -eq $n) 'Explorer badges: Shift+R presses no badge'
  Ran Ctrl+A selectall 'an action key works while the badges are up'
  V 'select words.txt'; Focus list   # Ctrl+A above picked them all
  Menu Explorer '' 'Explorer file' @('open', 'openwith', 'cut', 'copy', 'rename', 'delete', 'compress', 'copypath', 'showinexplorer', 'pin', 'properties')
  Menu Explorer 'background' 'Explorer background' @('refresh', 'paste', 'view1', 'view6', 'openterminal', 'openhub')
  foreach ($b in 'New', 'Sort', 'Group', 'View', 'History', 'Settings') {
    Send "--click $($b)MenuBtn" | Out-Null; Wait-Quiet
    Menu Explorer '-' "toolbar $b" @()
  }
  Focus tree; Menu Explorer 'tree' 'tree' @('open', 'rename', 'delete')
  Go $G
  Focus list; V 'select zzsub'
  K Ctrl+E 'used \|.*at=zzsub' 'Ctrl+E opens'
  K Alt+A 'used \|.*at=stuff' 'Alt+A is Back'
  V 'select zzsub'; Focus list
  K Ctrl+Shift+E 'used \|.*tabs=2' 'Ctrl+Shift+E opens in a new tab'
  K Ctrl+W 'used \|.*tabs=1' 'close it'
  V 'select words.txt'; Focus list
  K Ctrl+R 'used \|.*keys=TextBox' 'Ctrl+R renames'
  P Esc | Out-Null; Focus list
  Ran Ctrl+Shift+C copypath 'Ctrl+Shift+C copies the path'
  Ran Ctrl+B compress 'Ctrl+B compresses'
  Check (Wait-Until { @(Get-ChildItem $G -Filter *.zip).Count -eq 1 } 'the zip' 10 -Try) 'Ctrl+B makes one zip beside the file'

  }

  # ------------------------------------------------------------ pictures: Full window, then the side pane
  if (Want 'Picture') {
  Go $P; V 'select a.png'; Focus list; P Enter | Out-Null; Wait-Quiet; Focus viewer
  Badges Picture 'picture, Full window:' @('viewerprev', 'viewernext', 'viewerzoomin', 'viewerzoomout', 'viewerrotate', 'viewercrop', 'viewercopy', 'vieweropenwith', 'viewerfolder', 'viewerleave')
  K X 'used \|.*shown=b.png' 'typing the Next badge steps on'
  Wait-Quiet; K Z 'used \|.*shown=a.png' 'Z steps back'
  Menu Picture 'picture' 'picture' @('copyimage', 'openwith', 'showinfolder', 'rotateright', 'crop')
  Ran R viewerrotate 'R rotates'
  Ran Shift+R viewerrotateleft 'Shift+R rotates back'
  Ran C viewercrop 'C crops'
  Check (Wait-Until { (Stage) -match '"crop":\s*\{' } 'the crop box' 8 -Try) 'C shows the crop box'
  Badges Picture 'picture, cropping:' @('=Enter', '=Esc') -Close -taken viewerleave   # Esc is Cancel crop here, so Back to files has a leftover letter
  P Esc | Out-Null; Wait-Quiet
  P Esc | Out-Null; Wait-Quiet; Focus viewer
  Badges Picture 'picture, side pane:' @('viewerinfo', 'viewerfull') -Close
  V full; Focus viewer
  K Shift+B 'used \| state=Split' 'Shift+B shows it in its folder'

  # ------------------------------------------------------------ a clicked preview card: its buttons' keys work there
  V 'select a.png'; Focus list; K Space 'used \|.*preview=True' 'preview'
  Focus preview
  $n = Count 'Test open with: a.png'; P Shift+T | Out-Null; Wait-Quiet
  Verdict ((Count 'Test open with: a.png') -gt $n) 'preview card: Shift+T is Open with'
  Focus preview
  K Shift+B 'used \|.*preview=False' 'preview card: Shift+B shows it in its folder'

  }

  # ------------------------------------------------------------ video
  if (Want 'Video') {
  Go $M; V 'select v1.avi'; Focus list; P Enter | Out-Null
  Check (Wait-Until { (Stage) -match '"stage":\s*"video"' } 'the video' 30 -Try) 'the video plays'
  Focus viewer
  Badges Video 'video buttons:' @('=D', 'viewerplay', 'viewervideocrop', 'viewerfolder', 'vieweropenwith', 'viewerprevfile', 'viewernextfile', 'viewerfullscreen')
  Check (Wait-Until { (Stage) -match '"badges":\s*"[^"]*pause=K[^"]*crop=R' } 'uosc badged' 8 -Try) 'uosc draws the badges on its own buttons'
  P Esc | Out-Null
  # Crop is offered only with FFmpeg, which this copy has none of
  Menu Video 'video' 'video' @('pause', 'mute', 'screenshot', 'showinfolder', 'openwith', 'properties', 'speed')
  Ran K viewerplay2 'K plays and pauses'
  Ran R viewervideocrop 'R crops a video'
  Wait-Quiet; P Esc | Out-Null; Wait-Quiet
  P Esc | Out-Null; Wait-Quiet
  V 'select v1.avi'; Check (Wait-Until { (Stage) -match '"stage":\s*"video"' } 'the video beside the list' 30 -Try) 'the video plays beside the list'
  Focus viewer
  Badges Video 'video, side pane:' @('viewerplay', 'viewerfullscreen') -Close
  Menu Video 'video' 'video, side pane' @('mute', 'fullwindow')
  V 'select s1.wav'; Check (Wait-Until { (Stage) -match '"stage":\s*"audio"' } 'the sound' 20 -Try) 'the sound plays'
  Wait-Quiet; Focus viewer
  Badges Video 'audio, side pane:' @('viewerplay', 'viewermute', 'viewerprevfile', 'viewernextfile') -Close
  Focus list; P Enter | Out-Null; Wait-Quiet; Focus viewer
  Badges Video 'audio, Full window:' @('viewerplay', 'viewermute', 'viewerprevfile', 'viewernextfile') -Close
  P Esc | Out-Null; Wait-Quiet

  }

  # ------------------------------------------------------------ PDF
  if (Want 'Pdf') {
  Go $D2; V 'select plain.pdf'; Focus list; P Enter | Out-Null
  Check (Wait-Until { (Stage) -match '"stage":\s*"pdf"' } 'the PDF' 20 -Try) 'the PDF opens'
  Wait-Quiet; Focus viewer
  Badges Pdf 'PDF' @('viewerzoomin', 'viewerzoomout', 'viewerrotate', 'search', 'viewermarkup', 'viewerprint', 'viewerinfo') -Close
  Menu Pdf 'pdf' 'PDF' @('selectall', 'find', 'markuptools', 'print', 'documentproperties')
  Ran G pdfhighlight 'G highlights (arms the tool with nothing selected)'
  Ran V pdfunderline 'V underlines'
  Badges Pdf 'PDF with markup tools' @('pdfhighlight', 'pdfunderline', 'pdfstrike') -Close
  Ran Ctrl+A pdfselectall 'Ctrl+A selects the text'
  Menu Pdf 'pdf' 'PDF with a selection' @('copy', 'highlight', 'underline', 'strikethrough')
  P Esc | Out-Null; P Esc | Out-Null; P Esc | Out-Null; Wait-Quiet
  V 'select plain.pdf'; Check (Wait-Until { (Stage) -match '"stage":\s*"pdf"' } 'the PDF beside the list' 20 -Try) 'the PDF shows beside the list'
  Wait-Quiet; Focus viewer
  Badges Pdf 'PDF, side pane:' @('viewerzoomin', 'viewerzoomout', 'viewermarkup', 'search') -Close
  Check ((Show-Log 'KeyTips: shown' 1) -notmatch '\| Ctrl\+F=TextBox') 'PDF: Ctrl+F is the PDF''s Find, not the search box''s too'
  Menu Pdf 'pdf' 'PDF, side pane' @('selectall', 'find')

  # ------------------------------------------------------------ the page manager
  V 'pdf pages open'
  Check (Wait-Until { (Stage) -match '"pages": 2' } 'the page manager' 15 -Try) 'the page manager opens'
  Wait-Quiet; Focus 'Pages:PagesList'; P Ctrl+A | Out-Null   # Rotate is greyed with no page picked
  Badges Pages 'page manager' @('viewerrotate', 'viewerrotateleft', 'viewersaveas', '=Esc') -Close
  Focus 'Pages:PagesList'
  Ran Ctrl+Shift+S pagessaveas 'page manager: Ctrl+Shift+S is Save as'
  P Esc | Out-Null; Wait-Quiet

  }

  # ------------------------------------------------------------ the Hub
  if (Want 'Hub') {
  Send '--hub zzsub' | Out-Null
  Focus 'File Hub:SearchBox'
  [void](Wait-Until { (Send '--post-key Down' -Log 'Test post Down:' -Seconds 8) -match 'keys=ListView' } 'Hub results' 15 -Try)
  Menu Hub 'hub' 'Hub results' @('open', 'rename', 'delete')
  Badges Hub 'Hub' @('search') -Close
  Focus 'File Hub:Results'
  Ran Ctrl+Shift+C copypath 'Hub: Ctrl+Shift+C copies the path'
  Ran Ctrl+Shift+E openfolder 'Hub: Ctrl+Shift+E opens the folder'
  }

  # ------------------------------------------------------------ the Start menu
  if (Want 'Start') {
  Send '--start' | Out-Null
  Menu Start 'Start:tile' 'Start tile' @('open', 'unpinfromstart')
  Menu Start 'Start:folder' 'Start folder tile' @('open')
  Send '--click Start:PowerBtn' | Out-Null
  Menu Start '-' 'Start power' @()
  Focus 'Start:SearchBox'
  Badges Start 'Start menu, home' @() -Close
  Send '--set-text Start:SearchBox zzsub' | Out-Null
  [void](Wait-Until { (Send '--post-key Down' -Log 'Test post Down:' -Seconds 8) -match 'keys=ListBox' } 'Start results' 15 -Try)
  P Up | Out-Null   # back to the found folder: Down went on to "Search the web", which has no menu and no location
  Focus 'Start:ResultsList'
  $n = Count 'Test menu: Windows entries loaded'
  Menu Start 'start' 'Start results' @('open', 'openfilelocation')
  Check ((Count 'Test menu: Windows entries loaded') -gt $n) 'a right-click there has Windows'' entries'
  Focus 'Start:ResultsList'
  Badges Start 'Start menu' @() -Close
  Focus 'Start:ResultsList'
  $n = Count 'Test menu: Windows entries loaded'
  Ran Ctrl+Shift+A startlocation 'Start: Ctrl+Shift+A opens the file location'
  Verdict ((Count 'Test menu: Windows entries loaded') -eq $n) 'Start: a key loads none of Windows'' entries'

  }

  # ------------------------------------------------------------ the taskbar (its closes and programs are only logged in test mode)
  if (Want 'Taskbar') {
  Go $G
  Send '--global focus' -Log ': has the keys' -Seconds 15 | Out-Null
  P Home | Out-Null
  # any window's button: its title may be stale here (the hidden desktop sends no title changes)
  Check (Wait-Until { P Right | Out-Null; @(Log | Select-String 'Test taskbar on:' -SimpleMatch)[-1].Line -notmatch ': (StartButton|TrayChevron|ClockButton|DesktopButton|FileHub-\S+)$' } 'the window button' 20 -Try) 'taskbar: the outline reaches a window'
  Badges Taskbar 'taskbar' @() -Close
  P Apps | Out-Null; Wait-Quiet
  # one window: Close window; after the other areas FileHub has several up: Close all windows
  Menu Taskbar '-' 'taskbar app' @('pintotaskbar', 'close*')
  P Shift+Apps | Out-Null; Wait-Quiet
  Menu Taskbar '-' 'taskbar window' @('restore', 'minimize', 'maximize', 'closewindow')
  Menu Taskbar 'FileHub taskbar:Root' 'taskbar background' @('taskmanager', 'showthedesktop', 'taskbarsettings')
  Ran T bartaskmgr 'taskbar: T is Task Manager'
  Ran C barclose 'taskbar: C closes the window'
  Check ((Count 'Test taskbar: barclose') -eq 1) 'the close went to the outlined window'

  }

  # ------------------------------------------------------------ Classic Start
  if (Want 'Start') {
  Stop-Copy
  if ($Keep) { Get-Content "$D\logs\*.log" | Set-Content "$S\first.log" }
  $more.StartMenu = @{ Style = 'Classic'; Pinned = @(@{ Label = 'stuff'; Path = $G }) }
  New-Data $more
  [IO.File]::WriteAllText("$D\settings.json", ([IO.File]::ReadAllText("$D\settings.json") -replace '^\{', '{"Version":99,'))
  Start-Copy
  Send '--start' | Out-Null
  Focus 'Start:SearchBox'
  Badges Start 'Classic Start' @() -Close
  Menu Start 'Start:PinnedList' 'Classic Start pin' @('unpinfromstart', 'openfilelocation')
  Menu Start 'Start:PowerMore' 'Classic Start power' @()

  }

  # -Bad is a failure only when every area saw its rebound key; one that didn't makes this run pass, which -Prove refuses
  if ($Bad -and !$Only) {
    $areas = @{ Explorer = '^Explorer.*\bcopy is '; picture = '^picture.*viewercrop is '; video = '^(video|audio).*mute is '; PDF = '^PDF.*highlight is '; 'page manager' = '^page manager.*viewersaveas is '
                Hub = '^Hub.*(openfolder|opencontainingfolder) is '; Start = '^Start.*\bpin\w* is '; taskbar = '^taskbar.*(barclose|closewindow)' }
    $missed = @($areas.Keys | Where-Object { !($why -match $areas[$_]) })
    if ($missed) { "BAD NOT NOTICED in: $($missed -join ', ')"; $script:passed += $script:failed.Count; $script:failed.Clear() }
  }
}
