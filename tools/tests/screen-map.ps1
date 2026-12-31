# Makes the pictures and box positions for screen-map\index.html (a local page, not in git): a test copy of the debug build on
# lib.ps1's hidden desktop, made-up files, boxes from the app's own UI Automation rectangles. Nothing shows or sounds.
#   screen-map.ps1 -Work D:\Claude-Tests\screen-map     a throwaway folder whose path shows nothing personal, on an awake drive
# -Keep leaves it; -Again rebuilds the page from a kept run without starting FileHub.
param([Parameter(Mandatory)][string]$Work, [switch]$Keep, [switch]$Again)
$here = $PSScriptRoot
. "$here\lib.ps1" -Name screen-map -Folder $Work
$PSDefaultParameterValues['Wait-Quiet:Seconds'] = 1.5
$cap = "$S\cap"
$out = "$here\..\..\screen-map"
if (!(Test-Path "$out\index.html")) { throw "No page to fill: $out\index.html" }

# ------------------------------------------------------------------ capture

function Read-Map([string]$size = 'none=1x1') {
  $r = "$S\r"; Remove-Item $r -Recurse -Force -ErrorAction SilentlyContinue
  [void][TestDesk]::Run("$PSHOME\powershell.exe", "-NoProfile -ExecutionPolicy Bypass -File `"$here\screen-map-read.ps1`" -AppId $($script:app.Id) -Out `"$r`" -Size `"$size`"", $S, 60000)
  if (Test-Path "$r\error.txt") { Write-Host (Get-Content "$r\error.txt" -Raw) }
  $list = Get-Content "$r\windows.json" -Raw | ConvertFrom-Json
  foreach ($w in $list) { $w }
}
function Keep-Window($key, $w, [switch]$Printed) {
  $png = "$cap\$key.png"
  if ($Printed) { Copy-Item "$S\r\$($w.file)" $png }
  else { Send "--snap `"$($w.title)`" `"$png`""; Wait-Until { Test-Path $png } "the picture of $key" 10 }
  $w | ConvertTo-Json -Depth 6 -Compress | Out-File "$cap\$key.json" -Encoding utf8
  Write-Host "  $key '$($w.title)' $($w.w)x$($w.h)"
}
# the window whose title is like $title; a shot that fails is told and the others still happen
function Shot($key, [string]$title, [string]$size, [switch]$Printed) {
  try {
    $list = @(if ($size) { Read-Map "$title=$size" } else { Read-Map })
    $w = $list | Where-Object { $_.title -like "*$title*" } | Select-Object -First 1
    if (!$w) { Write-Host "  MISSING $key (windows: $(($list | ForEach-Object title) -join ' | '))"; return }
    Keep-Window $key $w -Printed:$Printed
  } catch { Write-Host "  MISSING ${key}: $_" }
}
# a popup or flyout that wasn't there before: PrintWindow is the only thing that sees it
function Popup($key, [scriptblock]$Open, [string]$Close) {
  try {
    $before = @(Read-Map | ForEach-Object { "$($_.title)|$($_.w)x$($_.h)" })
    . $Open
    $w = Read-Map | Where-Object { "$($_.title)|$($_.w)x$($_.h)" -notin $before } | Select-Object -First 1
    if ($w) { Keep-Window $key $w -Printed } else { Write-Host "  MISSING $key" }
  } catch { Write-Host "  MISSING ${key}: $_" }
  if ($Close) { Send $Close }
}

function New-Files {
  $demo = "$T\Demo"
  foreach ($f in 'Holiday photos', 'Projects', 'Recipes') { [void][IO.Directory]::CreateDirectory("$demo\$f") }
  $hill = "r='if(gt(Y,H*0.72+40*sin(X/170)),20,if(lt(hypot(X-W*0.5,Y-H*0.55),H*0.13),255,40+210*Y/H))':g='if(gt(Y,H*0.72+40*sin(X/170)),30,if(lt(hypot(X-W*0.5,Y-H*0.55),H*0.13),214,50+90*Y/H))':b='if(gt(Y,H*0.72+40*sin(X/170)),60,if(lt(hypot(X-W*0.5,Y-H*0.55),H*0.13),120,130-70*Y/H))'"
  $field = "r='if(gt(Y,H*0.6+30*sin(X/120)),60+40*sin(X/37),110+80*Y/H)':g='if(gt(Y,H*0.6+30*sin(X/120)),140+30*sin(Y/11),170+60*Y/H)':b='if(gt(Y,H*0.6+30*sin(X/120)),50,235)'"
  foreach ($p in @(@('sunset.jpg', $hill), @('meadow.jpg', $field), @('Holiday photos\beach.jpg', $hill), @('Holiday photos\forest.jpg', $field))) {
    & ffmpeg -v error -y -f lavfi -i color=black:s=1200x800 -vf "format=rgb24,geq=$($p[1])" -frames:v 1 "$demo\$($p[0])"
  }
  & ffmpeg -v error -y -f lavfi -i mandelbrot=s=1200x800 -frames:v 1 "$demo\spiral.png"
  & ffmpeg -v error -y -f lavfi -i mandelbrot=s=1280x720:r=30 -t 40 -c:v libx264 -preset ultrafast -pix_fmt yuv420p "$demo\clip.mp4"   # no sound track
  & ffmpeg -v error -y -f lavfi -i anullsrc -i "$demo\meadow.jpg" -t 40 -map 0 -map 1 -c:v mjpeg -disposition:v attached_pic -id3v2_version 3 -metadata title="Quiet test tune" -metadata artist="Demo" "$demo\song.mp3"
  'Shopping list', '- apples', '- bread', '- coffee' | Set-Content "$demo\notes.txt"
  'item,cost', 'paint,24', 'brushes,9' | Set-Content "$demo\budget.csv"
  'plan' | Set-Content "$demo\Projects\plan.txt"; 'soup' | Set-Content "$demo\Recipes\soup.txt"
  Compress-Archive "$demo\notes.txt", "$demo\budget.csv" "$demo\backup.zip" -Force
  # a three page PDF with bookmarks
  $heads = 'Welcome', 'Getting started', 'Questions'
  $o = New-Object Collections.Generic.List[string]
  $o.Add('<</Type/Catalog/Pages 2 0 R/Outlines 3 0 R>>'); $o.Add('<</Type/Pages/Kids[8 0 R 10 0 R 12 0 R]/Count 3>>'); $o.Add('<</Type/Outlines/First 4 0 R/Last 6 0 R/Count 3>>')
  foreach ($i in 0..2) { $o.Add("<</Title($($heads[$i]))/Parent 3 0 R/Dest[$(8 + 2 * $i) 0 R/Fit]$(if ($i) { "/Prev $(3 + $i) 0 R" })$(if ($i -lt 2) { "/Next $(5 + $i) 0 R" })>>") }
  $o.Add('<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>')
  foreach ($i in 0..2) {
    $text = "BT /F1 34 Tf 60 720 Td ($($heads[$i])) Tj /F1 13 Tf 0 -40 Td " + ((1..18 | ForEach-Object { '(This is a made-up page for testing. Nothing here is real.) Tj 0 -22 Td' }) -join ' ') + ' ET'
    $o.Add("<</Type/Page/Parent 2 0 R/MediaBox[0 0 612 792]/Contents $(9 + 2 * $i) 0 R/Resources<</Font<</F1 7 0 R>>>>>>")
    $o.Add("<</Length $($text.Length)>>stream`n$text`nendstream")
  }
  $pdf = "%PDF-1.4`n"; $at = @()
  for ($i = 0; $i -lt $o.Count; $i++) { $at += $pdf.Length; $pdf += "$($i + 1) 0 obj`n$($o[$i])`nendobj`n" }
  $x = $pdf.Length
  $pdf += "xref`n0 $($o.Count + 1)`n0000000000 65535 f `n" + (($at | ForEach-Object { '{0:d10} 00000 n ' -f $_ }) -join "`n") + "`ntrailer<</Size $($o.Count + 1)/Root 1 0 R>>`nstartxref`n$x`n%%EOF"
  [IO.File]::WriteAllText("$demo\guide.pdf", $pdf, [Text.Encoding]::ASCII)
}

function Capture {
  $demo = "$T\Demo"
  New-Data @{
    Explorer = @{ QuickAccess = @("$demo\Projects", "$demo\Holiday photos") }
    Search = @{ Saved = @(@{ Name = 'Large videos'; Query = 'ext:mp4 size:>100mb' }) }
    ContextMenu = @{ ShellMode = 'Submenu' }
    Viewer = @{ Autoplay = 'Muted' }
    Taskbar = @{ Enabled = $true; Pins = @("$env:WINDIR\System32\notepad.exe", "$env:WINDIR\System32\calc.exe") }
  }
  New-Files
  [IO.File]::WriteAllText("$D\tags.json", (@{ "$demo\sunset.jpg" = 'Green'; "$demo\notes.txt" = 'Red' } | ConvertTo-Json))
  [void][IO.Directory]::CreateDirectory($cap)
  if (!(Test-Path "$D\settings.json")) { throw "Settings are not in $D" }
  Start-Copy
  if ((Get-Content "$D\settings.json" -Raw | ConvertFrom-Json).Index.IndexAllFixedDrives) { throw 'The test copy did not take its settings' }
  Send "`"$demo`""
  Send '--viewer split'; Send '--viewer select sunset.jpg'
  Shot explorer 'Demo' '1280x800'
  Send '--focus list'; Send '--press Space'; Start-Sleep -Milliseconds 700
  Shot quick 'Demo'
  Send '--press Space'
  Send '--click Demo:DualToggle'; Start-Sleep -Milliseconds 700
  Shot dual 'Demo'
  Send '--click DualToggle'

  Send '--viewer select sunset.jpg'
  Popup menu-file { Send '--menu open' 'Test menu' } '--menu close'
  Send '--viewer select "Holiday photos"'
  Popup menu-folder { Send '--menu open' 'Test menu' } '--menu close'
  Popup menu-space { Send '--menu open background' 'Test menu' } '--menu close'

  Send '--viewer select sunset.jpg'; Send '--viewer full'; Send '--viewer pointer move 0.03 0.5'; Start-Sleep -Milliseconds 600
  Shot picture 'FileHub'
  Popup menu-picture { Send '--menu open picture' 'Test menu' } '--menu close'
  Send '--viewer select clip.mp4'; Start-Sleep 3
  Send '--viewer seek 6'; Send '--viewer pause'; Send '--viewer pointer move 0.5 0.93'; Start-Sleep 1
  $mpv = "$cap\video-mpv.png"
  Send "--viewer input `"screenshot-to-file $($mpv -replace '\\','/') window`"" 'Test viewer input'
  Wait-Until { Test-Path $mpv } 'the video picture' 8 -Try | Out-Null
  Shot video 'FileHub'
  Send '--viewer split'; Send '--viewer select song.mp3'; Start-Sleep 1
  Shot audio 'Demo'
  Send '--viewer select guide.pdf'; Send '--viewer full'; Start-Sleep 1
  Send '--viewer pdf sidebar'; Send '--viewer pdf markup'; Send '--viewer pdf find made-up'; Start-Sleep 1
  Shot pdf 'FileHub'
  Send '--viewer split'

  Send '--hub ext:jpg;png;mp4;mp3;pdf;txt;csv;zip'
  Send '--click "File Hub:PreviewToggle"'; Send '--focus search'; Send '--press Down'; Start-Sleep 1
  Shot hub 'File Hub' '1280x820'

  Send '--start'; Start-Sleep 1
  Shot start 'Start'
  Send '--start'

  Shot taskbar 'taskbar'
  Popup calendar { Send '--flyout'; Start-Sleep -Milliseconds 700 }
  Popup menu-bar { Send '--menu open "FileHub taskbar:Root"' 'Test menu' } '--menu close'
  Popup menu-tray { Send '--global traymenu'; Start-Sleep -Milliseconds 700 } '--menu close'
}

# ------------------------------------------------------------------ the page: private text painted over, boxes worked out

Add-Type -AssemblyName System.Drawing
function Load($key) {
  if (!(Test-Path "$cap\$key.json")) { return }
  $win = Get-Content "$cap\$key.json" -Raw | ConvertFrom-Json
  if ($key -ne 'hub') { return $win }
  # File Hub has a Windows title bar: --snap draws its content without it, so the rectangles move up and the empty edge goes.
  # What is scrolled out of the rail or the list still has a rectangle: dropped.
  $list = @($win.els | Where-Object id -eq 'List')[0]; $bar = @($win.els | Where-Object id -eq 'VerticalScrollBar')[0]
  $win.els = @($win.els | Where-Object { !($list -and $_.t -eq 'Text' -and $_.x -ge $list.x + $list.w -and $_.y -ge $list.y -and $_.id -ne 'Placeholder') -and !($bar -and $_.x -lt $bar.x -and $_.w -le 172 -and $_.y -ge $bar.y -and $_.y + $_.h -gt $bar.y + $bar.h -and $_.y -lt $bar.y + $bar.h + 80 -and $_.id -eq '' -and $_.n -in '', 'Search syntax', 'Shortcuts') })
  foreach ($e in $win.els) { $e.x -= 8; $e.y -= 31 }
  $win.w -= 16; $win.h -= 39
  $win
}

function Card($win) {
  $name = @($win.els | Where-Object id -eq 'QuickPreviewName')[0]; $x = @($win.els | Where-Object id -eq 'QuickPreviewClose')[0]; if (!$name -or !$x) { return }
  $img = @($win.els | Where-Object { $_.t -eq 'Image' -and $_.w -gt 400 -and $_.y -gt $name.y })[0]
  $bottom = if ($img) { $img.y + $img.h + 16 } else { $win.h - 50 }
  New-Object Drawing.Rectangle ($name.x - 16), ($x.y - 8), ($x.x + $x.w - $name.x + 24), ($bottom - $x.y + 8)
}

# drive labels, phone names and the user name become generic words, drawn over the original in its own colours
function Save-Picture($key, $w) {
  $src = [Drawing.Image]::FromFile("$cap\$key.png"); $b = New-Object Drawing.Bitmap $src; $src.Dispose()
  if ($b.Width -gt $w.w) { $cut = $b.Clone((New-Object Drawing.Rectangle 0, 0, $w.w, $w.h), $b.PixelFormat); $b.Dispose(); $b = $cut }
  $g = [Drawing.Graphics]::FromImage($b); $g.TextRenderingHint = 'ClearTypeGridFit'
  if ((Test-Path "$cap\$key-mpv.png") -and $w.mpv.Count) { $v = [Drawing.Image]::FromFile("$cap\$key-mpv.png"); $m = $w.mpv[0]; $g.DrawImage($v, [int]$m.x, [int]$m.y, [int]$m.w, [int]$m.h); $v.Dispose() }
  $card = Card $w
  if ($card) { $g.ExcludeClip((New-Object Drawing.Rectangle $card.x, $card.y, $card.w, $card.h)) }
  # in each Navigation pane, what hangs under This PC and isn't a drive is a phone, by its owner's name
  $phones = @(foreach ($tree in @($w.els | Where-Object { $_.id -eq 'NavTree' })) {
    $in = @($w.els | Where-Object { $_.t -eq 'Text' -and $_.x -ge $tree.x -and $_.x -lt $tree.x + $tree.w -and $_.y -ge $tree.y -and $_.y -lt $tree.y + $tree.h -and $_.n -match '\w' })
    $pc = @($in | Where-Object n -eq 'This PC')[0]; if (!$pc) { continue }
    $net = @($in | Where-Object n -eq 'Network')[0]
    $in | Where-Object { $_.y -gt $pc.y -and (!$net -or $_.y -lt $net.y) -and $_.x -gt $pc.x + 8 }
  })
  # a file type's name tells which programs are installed
  $types = @{ 'WinRAR ZIP archive' = 'ZIP archive'; 'Brave PDF Document' = 'PDF document'; 'MP4 Video File (VLC)' = 'MP4 video'; 'MP3 Audio File (VLC)' = 'MP3 audio' }
  foreach ($e in @($w.els | Where-Object { $_.t -eq 'Text' -and $_.n -and $_.x -ge 0 -and $_.y -ge 0 -and $_.x -lt $w.w -and $_.y + $_.h -le $w.h })) {
    $new = $null
    if ($e.n -match '^.+ \(([A-Z]):\)$') { $new = "Disk ($($Matches[1]):)" }
    elseif ($e.n -eq $env:USERNAME) { $new = 'User' }
    elseif ($phones | Where-Object { $_.x -eq $e.x -and $_.y -eq $e.y }) { $new = 'Phone' }
    elseif ($types[$e.n]) { $new = $types[$e.n] }
    elseif ($e.n -like 'Microsoft Excel*') { $new = 'CSV file' }
    elseif ($e.n -like 'MP? * File (*') { $new = ($e.n -replace ' File \(.*$') }
    elseif ($e.n -match '^(.+?) (?:File |Document )?(?:\([^)]*\) )?(\W \d.*)$' -and $e.n -match 'VLC|Brave|WinRAR|Excel') { $new = "$($Matches[1] -replace '^(Brave|WinRAR|Microsoft Excel) ') $($Matches[2])" }
    # scrolled out of the Navigation pane: not on the picture, so nothing to paint over
    if ($new -and @($w.els | Where-Object { $_.id -eq 'NavTree' -and $e.x -ge $_.x -and $e.x -lt $_.x + $_.w -and $e.y + $e.h -gt $_.y + $_.h }).Count) { continue }
    if (!$new) { if ($e.n -like "*\Users\*" -or $e.n -like "*$env:COMPUTERNAME*") { Write-Host "  CHECK $key shows: $($e.n)" }; continue }
    $bg = $b.GetPixel([Math]::Max(0, $e.x - 2), $e.y + [int]($e.h / 2))
    $fg = if ($bg.GetBrightness() -lt 0.5) { [Drawing.Color]::FromArgb(240, 240, 240) } else { [Drawing.Color]::FromArgb(30, 30, 30) }
    $g.FillRectangle((New-Object Drawing.SolidBrush $bg), $e.x - 1, $e.y - 1, $e.w + 3, $e.h + 2)
    $font = New-Object Drawing.Font 'Segoe UI', ([single]($e.h * 0.74)), ([Drawing.GraphicsUnit]::Pixel)
    $g.DrawString($new, $font, (New-Object Drawing.SolidBrush $fg), [single]($e.x - 2), [single]($e.y - 1))
  }
  $g.Dispose(); $b.Save("$out\$key.png", [Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
}

# the elements of the current window: by x:Name, else by their name
function I([string[]]$id) { $script:w.els | Where-Object { $_.id -in $id } }
function N([string[]]$name, [string]$type = '') { $script:w.els | Where-Object { $_.n -in $name -and (!$type -or $_.t -eq $type) } }
function New-Rect($x, $y, $wide, $high) { [pscustomobject]@{ x = $x; y = $y; w = $wide; h = $high } }
# one box around all the elements given
function Box([string]$name, $els, [string]$in = '', [int]$pad = 0) {
  $els = @($els | Where-Object { $_ })
  if (!$els.Count) { Write-Host "  no box: $($script:key) > $name"; return }
  $l = ($els | ForEach-Object x | Measure-Object -Minimum).Minimum - $pad; $top = ($els | ForEach-Object y | Measure-Object -Minimum).Minimum - $pad
  $r = ($els | ForEach-Object { $_.x + $_.w } | Measure-Object -Maximum).Maximum + $pad; $bt = ($els | ForEach-Object { $_.y + $_.h } | Measure-Object -Maximum).Maximum + $pad
  $l = [Math]::Max(0, $l); $top = [Math]::Max(0, $top); $r = [Math]::Min($script:w.w, $r); $bt = [Math]::Min($script:w.h, $bt)
  [void]$script:boxes.Add([ordered]@{ n = $name; p = $in; x = [Math]::Round(100 * $l / $script:w.w, 3); y = [Math]::Round(100 * $top / $script:w.h, 3); w = [Math]::Round(100 * ($r - $l) / $script:w.w, 3); h = [Math]::Round(100 * ($bt - $top) / $script:w.h, 3) })
}
function Picture($tab, [string]$key, [string]$title, [scriptblock]$Marks, [string]$note = '') {
  $script:w = Load $key; $script:key = $key
  if (!$script:w) { Write-Host "  no picture: $key"; return }
  $script:boxes = New-Object Collections.ArrayList
  . $Marks
  Save-Picture $key $script:w
  [void]$tab.pics.Add([ordered]@{ file = "$key.png"; title = $title; note = $note; w = $script:w.w; h = $script:w.h; boxes = @($script:boxes) })
}
function Tab($id, $name) { $made = [ordered]@{ id = $id; name = $name; pics = (New-Object Collections.ArrayList) }; [void]$script:tabs.Add($made); $made }
# a menu's entries: on-screen text -> the name in FEATURES.md where that differs
function Menu-Boxes {
  foreach ($e in @($script:w.els | Where-Object { $_.t -eq 'MenuItem' })) {
    $text = @($script:w.els | Where-Object { $_.t -eq 'Text' -and $_.y -ge $e.y -and $_.y -lt $e.y + $e.h -and $_.n -match '[A-Za-z]{2}' } | Sort-Object x)[0].n
    if (!$text) { $text = $e.n }
    $name = switch -Wildcard ($text) { 'Compress to *' { "Compress to $([char]0x2026)" } 'Show more options' { "Windows' own entries (Show more options)" } default { $text } }
    Box $name $e
  }
}

function Build {
  Remove-Item "$out\*.png" -ErrorAction SilentlyContinue
  $script:tabs = New-Object Collections.ArrayList
  $dots = [string][char]0x2026; $more = [string][char]0x203A

  $tab = Tab explorer 'Explorer window'
  Picture $tab explorer 'Explorer window with the Preview pane open' {
    $top = (I DualToggle)
    Box 'Title text' ($w.els | Where-Object { $_.n -like 'FileHub *' -and $_.y -lt 30 }) '' 3
    $strip = @($w.els | Where-Object { $_.y -ge 36 -and $_.y -lt 72 -and $_.id -ne 'DualToggle' -and $_.t -in 'List', 'Button' -and $_.x -lt 700 })
    Box 'Tab strip' $strip
    Box 'Close tab' ($strip | Where-Object { $_.t -eq 'Button' -and $_.w -lt 26 }) 'Tab strip'
    Box 'New tab' ($strip | Where-Object { $_.t -eq 'Button' -and $_.w -ge 26 }) 'Tab strip'
    Box 'Dual pane' (I DualToggle)
    Box 'Back, Forward, Up, Refresh' (I BackBtn, FwdBtn, UpBtn, RefreshBtn)
    Box 'Address bar' (I CrumbScroll) '' 3
    Box 'Search' (I SearchBox)
    $cmd = @(I NewMenuBtn) + @(N 'Recycle Bin' Button)
    $row = @($w.els | Where-Object { $_.t -eq 'Button' -and $_.y -ge $cmd[0].y -and $_.y -le $cmd[0].y + 4 -and $_.x -lt $cmd[-1].x + 4 })
    Box 'Command bar' $row
    Box 'New' (I NewMenuBtn) 'Command bar'
    Box "Cut, Copy, Paste, Rename, Delete" ($row | Where-Object { $_.w -eq 36 }) 'Command bar'
    foreach ($pair in @(@('Sort', 'SortMenuBtn'), @('Group', 'GroupMenuBtn'), @('View', 'ViewMenuBtn'), @('History', 'HistoryMenuBtn'), @('Settings', 'SettingsMenuBtn'))) { Box $pair[0] (I $pair[1]) 'Command bar' }
    Box 'Terminal' (N 'Terminal' Button) 'Command bar'
    Box 'Recycle Bin' (N 'Recycle Bin' Button) 'Command bar'
    Box 'Navigation pane button' (I NavToggle)
    Box 'Preview pane button' (I PreviewToggle)
    Box 'Hub button' (N 'Hub' Button)
    $nav = @(I NavTree)[0]
    Box 'Navigation pane' $nav
    $inNav = { param($names) $w.els | Where-Object { $_.t -eq 'Text' -and $_.n -in $names -and $_.x -lt $nav.x + $nav.w -and $_.y -gt $nav.y } }
    Box 'user folders' (& $inNav 'Desktop', 'Documents', 'Downloads', 'Pictures', 'Music', 'Videos') 'Navigation pane' 2
    Box 'Quick access folders' (& $inNav 'Projects', 'Holiday photos') 'Navigation pane' 2
    foreach ($n in 'Saved searches', 'Tags', 'This PC') { Box $n (& $inNav $n) 'Navigation pane' 2 }
    Box 'File list' (I FileList)
    Box 'Preview pane' (I Media)
    $status = @(I StatusText, SelectionText, IndexStatusText, RealTimeToggle, PauseToggle)
    if ($status.Count) { $sy = ($status | ForEach-Object y | Measure-Object -Minimum).Minimum; Box 'Status bar' (New-Rect 4 $sy ($w.w - 8) 22) }
    Box 'Real-time' (I RealTimeToggle) 'Status bar'
    Box 'Pause indexing' (I PauseToggle) 'Status bar'
  }
  Picture $tab dual 'Dual pane' {
    Box 'Dual pane' (I DualToggle)
  }
  Picture $tab quick 'Quick preview (Space)' {
    $c = Card $w; if ($c) { Box 'Quick preview' (New-Rect $c.X $c.Y $c.Width $c.Height) }
  }

  $tab = Tab menu 'Right-click menu'
  Picture $tab menu-file 'On a file (a picture)' { Menu-Boxes }
  Picture $tab menu-folder 'On a folder' { Menu-Boxes }
  Picture $tab menu-space 'On empty space' { Menu-Boxes }

  $tab = Tab hub 'File Hub'
  Picture $tab hub 'Search page and the left rail' {
    $find = @(I SettingsSearch)[0]
    $side = @($w.els | Where-Object { $_.x + $_.w -le $find.x + $find.w + 16 -and $_.y -ge $find.y })
    Box 'Left rail' (New-Rect 0 32 ($find.x + $find.w + 8) ($w.h - 32))
    Box 'Find a setting' $find 'Left rail'
    foreach ($n in 'Search', 'Index & database', 'Context menu', 'File types', 'Default apps', 'Dependencies', 'Media viewer', 'Folder views', 'Start menu', 'Taskbar', 'Migration', 'Settings', 'Search syntax', 'Shortcuts') {
      $label = @($side | Where-Object { $_.n -eq $n -and $_.t -eq 'Text' })[0]
      if ($label) { Box $n (@($side | Where-Object { $_.t -eq 'Button' -and $_.w -eq 172 -and $_.y -le $label.y -and $_.y + $_.h -ge $label.y + $label.h })) 'Left rail' }
    }
    Box 'Open Explorer' (@($side | Where-Object { $_.n -eq 'Open Explorer' })) 'Left rail'
    Box 'Real-time indexing' (I RealTimeToggle) 'Left rail'
    Box 'Pause indexing' (I PauseToggle) 'Left rail'
    Box 'indexing status' (I IndexStatus, ContentStatus) 'Left rail' 2
    Box 'search box' (I SearchBox)
    foreach ($pair in @(@('Query builder', 'BuilderBtn'), @('Advanced sort', 'SortBtn'), @('.* regex', 'RegexToggle'), @('Aa match case', 'CaseToggle'), @('W whole word', 'WordToggle'), @('\ full path', 'PathToggle'), @('recent/saved searches', 'HistoryBtn'), @('find duplicates/export', 'ToolsBtn'))) { Box $pair[0] (I $pair[1]) }
    $chips = @(N 'All', 'Folders', 'Pictures', 'Videos', 'Audio', 'Documents', 'Code', 'Archives', 'Apps' | Where-Object { $_.t -in 'Button', 'RadioButton' -and $_.x -gt $find.x + $find.w })
    Box 'filter chips' $chips
    Box 'Sort list and view buttons' (I SortCombo, DescToggle, ViewDetails, ViewMedium, ViewLarge, ViewXL, PreviewToggle)
    $list = @(I List, Results)[0]
    Box 'results list' $list
    Box 'Preview pane' (I Preview)
    Box 'status line' (I StatusText, SelText) '' 3
  }

  $tab = Tab start 'Classic Start menu'
  Picture $tab start 'Classic Start menu' {
    Box 'pinned and recent programs' (I PinnedList)
    Box "All Programs $more" (I AllButton)
    Box 'Search programs and files' (I SearchBox)
    Box 'user name' (I UserName) '' 3
    $places = @(N 'Documents', 'Pictures', 'Music', 'Downloads', 'This PC', 'Control Panel', 'Settings', 'Run...', 'File Hub', 'Explorer' Button | Where-Object { $_.x -gt $w.w / 2 })
    Box 'places' $places
    Box 'Shut down' (I ShutDownButton)
    Box $more (I PowerMore)
  }

  $tab = Tab viewers 'Viewers'
  Picture $tab explorer 'Picture in the Preview pane' {
    $m = @(I Media)[0]
    $inside = @($w.els | Where-Object { $_.x -ge $m.x -and $_.y -ge $m.y })
    $head = @($inside | Where-Object { $_.t -eq 'Button' -and $_.y -lt $m.y + 40 })
    if ($head.Count) { Box 'Viewer header' (New-Rect $m.x $m.y $m.w 40) }
    Box 'Picture info' (I InfoBtn) 'Viewer header'
    Box 'Full window' (I ExpandBtn) 'Viewer header'
    $name = @($inside | Where-Object { $_.t -eq 'Text' -and $_.n -eq 'sunset.jpg' })[0]
    if ($name) {
      Box 'Picture viewer' (New-Rect $m.x ($m.y + 40) $m.w ($name.y - $m.y - 48))
      Box 'File details' (New-Rect $m.x ($name.y - 6) $m.w ($m.y + $m.h - $name.y + 6))
    }
  }
  Picture $tab picture 'Picture in Full window, pointer at the left edge' {
    $m = @(I Media)[0]
    $back = @($w.els | Where-Object { $_.t -eq 'Button' -and ($_.id -like 'Back*' -and $_.id -ne 'BackBtn' -or $_.n -eq 'Back to files') })
    if ($m) {
      Box 'Viewer header' (New-Rect $m.x $m.y $m.w 40)
      Box 'Picture viewer' (New-Rect $m.x ($m.y + 40) $m.w ($m.h - 40))
      Box 'Edge arrows' (New-Rect $m.x ($m.y + $m.h * 0.4) 75 ($m.h * 0.2))
      Box 'Edge arrows' (New-Rect ($m.x + $m.w - 75) ($m.y + $m.h * 0.4) 75 ($m.h * 0.2))
    }
    Box 'Back to files' (I BackToFiles) 'Viewer header'
    Box 'Picture info' (I InfoBtn) 'Viewer header'
    Box 'Picture controls' (@($w.els | Where-Object { $_.t -eq 'Button' -and $m -and $_.y -gt $m.y + $m.h - 70 })) '' 4
  }
  Picture $tab menu-picture "Picture viewer's right-click menu" { Menu-Boxes }
  Picture $tab video 'Video in Full window, paused' {
    if ($w.mpv.Count) { $v = $w.mpv[0]; Box 'Video player control bar' (New-Rect $v.x ($v.y + $v.h - 84) $v.w 84) }
    Box 'Back to files' (I BackToFiles)
    Box 'Picture info' (I InfoBtn)
  }
  Picture $tab audio 'Audio player' {
    Box 'Audio player' (@($w.els | Where-Object { $_.c -eq 'FileHubVideoHost' }))
    Box 'File details' (@($w.els | Where-Object { $_.t -eq 'Text' -and $_.n -eq 'song.mp3' -and $_.x -gt $w.w / 2 }))
  }

  $tab = Tab pdf 'PDF viewer'
  Picture $tab pdf 'PDF with the Sidebar, Markup row and Find bar open' {
    $pdf = @($w.els | Where-Object { $_.c -eq 'PdfView' })[0]
    if (!$pdf) { $pdf = @(I Media)[0] }
    $from = { param($first, $last) $a = @(I $first)[0]; $z = @(I $last)[0]; if ($a -and $z) { $w.els | Where-Object { $_.t -in 'Button', 'Edit' -and $_.id -like 'Pdf*' -and [Math]::Abs(($_.y + $_.h / 2) - ($a.y + $a.h / 2)) -lt 14 } } }
    Box 'Toolbar' (& $from PdfSidebarToggle PdfFlatten)
    Box 'Markup row' (& $from PdfHighlight PdfReduce)
    Box 'Find bar' (& $from PdfFindBox PdfFindClose) '' 3
    $tabs3 = @(N 'Pages', 'Outline', 'Notes' | Where-Object { $_.x -lt $pdf.x + 320 })
    if ($tabs3.Count) {
      $top = ($tabs3 | ForEach-Object y | Measure-Object -Minimum).Minimum
      $right = ($tabs3 | ForEach-Object { $_.x + $_.w } | Measure-Object -Maximum).Maximum
      Box 'Sidebar' (New-Rect $pdf.x ($top - 4) ($right - $pdf.x + 8) ($pdf.y + $pdf.h - $top + 4))
      foreach ($n in 'Pages', 'Outline', 'Notes') { Box $n ($tabs3 | Where-Object n -eq $n) 'Sidebar' 2 }
    }
  }

  $tab = Tab taskbar 'Taskbar'
  Picture $tab taskbar 'FileHub taskbar (bottom)' {
    Box 'Start button' (I StartButton)
    Box 'Window buttons and pinned apps' (I Tasks)
    Box 'Clock' (I ClockButton)
    Box 'Show the desktop' (New-Rect ($w.w - 8) 0 8 $w.h)
  }
  Picture $tab menu-bar 'Bar menu (right-click empty bar)' { Menu-Boxes }
  Picture $tab menu-tray "FileHub's tray icon menu" { Menu-Boxes }

  $json = ConvertTo-Json -InputObject @($script:tabs) -Depth 7 -Compress
  $page = [IO.File]::ReadAllText("$out\index.html")
  $a = $page.IndexOf('/*MAP*/') + 7; $z = $page.IndexOf('/*END*/')
  [IO.File]::WriteAllText("$out\index.html", $page.Substring(0, $a) + $json + $page.Substring($z), (New-Object Text.UTF8Encoding $false))
  Write-Host "page written: $((Get-ChildItem $out -Filter *.png).Count) pictures"
}

if ($Again) { Build; if (!$Keep) { Clear-Test }; return }
Test-App 1 {
  . Capture
  Check (Test-Path "$cap\explorer.png") 'pictures taken'
} -Keep
Build
if (!$Keep) { Clear-Test }
