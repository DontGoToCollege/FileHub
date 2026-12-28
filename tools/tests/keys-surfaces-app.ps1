# The keys of the Hub, both Start menus, the PDF page manager, a taskbar flyout, the Open/Save strip and a clicked quick
# preview, sent through the app's own handlers with --press (background test mode, hidden desktop). -Bad rebinds a few
# keys, to show the checks notice a key that lands somewhere else.
param([string]$Library, [string]$Exe, [switch]$Bad)
if (!$Library) { $Library = "$(if ($env:TESTS_PROJECT) { $env:TESTS_PROJECT } else { "$PSScriptRoot\..\.." })\FileHub-Library" }
# an agent's copy has no library of its own: the project's
if (!(Test-Path "$Library\pdfium") -and $PSScriptRoot -match '^(.+?)\\\.claude\\worktrees\\') { $Library = "$($Matches[1])\FileHub-Library" }
if (!(Test-Path "$Library\pdfium")) { "CANNOT TEST: no pdfium in $Library"; exit 1 }
. "$PSScriptRoot\lib.ps1" -Name keys2 -Library (Resolve-Path -LiteralPath $Library).ProviderPath -Exe $Exe

function K([string]$chord, [string]$want, [string]$what, [switch]$Held) {
  $line = Send "--press $chord$(if ($Held) { ' --repeat' })" -Log "Test press $chord$(if ($Held) { ' (held)' }):" -Seconds 8
  if ($line -and $line -notlike 'FAIL*') { Check ($line -cmatch $want) $what $line }
}
function Focus($part) { Send "--focus `"$part`"" -Log "Test focus $part" -Seconds 8 | Out-Null }
function Text($box, $text) { Send "--set-text `"$box`" `"$text`"" }
function V([string]$cmd) { Send "--viewer $cmd" -Log "Test viewer $($cmd.Split(' ')[0]):" -Seconds 8 | Out-Null }
function Ran([string]$gesture, [string]$place, [string]$id, [string]$what) { Check ((Show-Log "Keys: $([regex]::Escape($gesture)) -> $place -> $id$" 1).Count -eq 1) $what "no '$gesture -> $place -> $id' in the log" }
function Captured($key, $want, $what) { $line = Send "--start-captured $key" -Log "Test captured $($key):" -Seconds 8; Check ($line -cmatch $want) $what $line }
# a posted key goes through the text box's own handling first, as a real one does
function Down($want, $what) { $line = Send '--post-key Down' -Log 'Test post Down:' -Seconds 8; Check ($line -cmatch $want) $what $line }
function Go($folder) { Send "--address `"$folder`"" | Out-Null }
function No($type) { "windows=(?![^;]*$type)" }

# three pages of text
function New-Pdf($path) {
  $o = New-Object Collections.Generic.List[string]
  $o.Add('<< /Type /Catalog /Pages 2 0 R >>'); $o.Add('<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 >>')
  foreach ($p in 0..2) { $o.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 9 0 R >> >> /Contents $(6 + $p) 0 R >>") }
  foreach ($p in 1..3) { $t = "BT /F1 24 Tf 72 720 Td (Page $p) Tj ET"; $o.Add("<< /Length $($t.Length) >>`nstream`n$t`nendstream") }
  $o.Add('<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>')
  $b = New-Object Text.StringBuilder "%PDF-1.7`n"; $at = @()
  for ($i = 0; $i -lt $o.Count; $i++) { $at += $b.Length; [void]$b.Append("$($i + 1) 0 obj`n$($o[$i])`nendobj`n") }
  $x = $b.Length; [void]$b.Append("xref`n0 $($o.Count + 1)`n0000000000 65535 f `n")
  foreach ($a in $at) { [void]$b.Append(('{0:D10} 00000 n ' -f $a) + "`n") }
  [void]$b.Append("trailer`n<< /Size $($o.Count + 1) /Root 1 0 R >>`nstartxref`n$x`n%%EOF`n")
  [IO.File]::WriteAllText($path, $b.ToString(), [Text.Encoding]::ASCII)
}

Test-App 75 {
  $more = @{ Index = @{ GetLibrary = $false }; Explorer = @{ ShowPreviewPane = $true }; StartMenu = @{ Style = 'Tiles' } }
  if ($Bad) { $more.General = @{ HubHotkey = ''; Shortcuts = @{ search = 'Ctrl+J'; search2 = 'Ctrl+Shift+J'; help = 'F4'; openfolder = 'Ctrl+J'; viewerrotate = 'T'; quickpreview = 'Q'; rename = 'F3'; delete = 'Ctrl+Delete'; viewerdelete = 'Ctrl+D' } } }
  New-Data $more
  # a settings file with no version is brought up to date, which picks the Classic menu
  [IO.File]::WriteAllText("$D\settings.json", ([IO.File]::ReadAllText("$D\settings.json") -replace '^\{', '{"Version":99,'))
  $G = "$T\stuff"; $P = "$T\pics"; $D2 = "$T\docs"
  foreach ($f in "$T\rep-one", "$T\rep-two", $G, $P, $D2) { [void][IO.Directory]::CreateDirectory($f) }
  [void][IO.Directory]::CreateDirectory("$G\zzgone")   # a folder: a key gone wrong must not open another program
  Add-Type -AssemblyName System.Drawing
  foreach ($f in 'a.png', 'b.png') { $bmp = New-Object Drawing.Bitmap 320, 200; $bmp.Save("$P\$f"); $bmp.Dispose() }
  [IO.File]::WriteAllText("$P\words.txt", "one two`r`nthree")
  New-Pdf "$D2\plain.pdf"
  Start-Copy

  # ------------------------------------------------------------ the Hub
  Send '--hub rep' | Out-Null
  Focus 'File Hub:SearchBox'
  K Ctrl+Alt+E 'passed \|.*box=rep;' 'B3 Hub box: AltGr+E types, no jump'
  K Ctrl+Alt+F 'passed \|.*box=rep;' 'B3 Hub box: AltGr+F types'
  K F1 'used \|' '55 F1 is help, from a box'
  Ran F1 hub hubhelp '55 help by the Hub''s action'
  Focus 'File Hub:window'
  K Ctrl+F 'used \|' '55 Ctrl+F is search'
  Ran Ctrl+F hub hubsearch '55 search by the Hub''s action'
  Focus 'File Hub:window'
  K F1 'used \|' 'help again'
  Focus 'File Hub:window'
  K Ctrl+E 'passed \|' '55 Ctrl+E is Open now, not search: with no result picked it does nothing'
  Send '--press Ctrl+F' -Log 'Test press Ctrl+F:' -Seconds 8 | Out-Null   # still on Help: back to the search page
  Text 'File Hub:SearchBox' rep
  Focus 'File Hub:SearchBox'
  K Esc 'used \|.*box=;' '56 Esc clears the search, from its box'
  K Esc 'passed \|' '56 Esc with nothing typed passes'
  Text 'File Hub:SearchBox' zzgone
  Focus 'File Hub:SearchBox'
  K Enter 'used \|.*keys=ListView' '57 search box: Enter focuses the results'
  Focus 'File Hub:SearchBox'
  Down 'keys=ListView' 'Hub search box: Down goes into the results'
  K Down 'used|passed' 'Hub results: the first one'
  K Space '.' '56 Hub results: Space'
  Check ((Show-Log 'Keys: Space -> ' 1).Count -eq 0) '56 Space is no action there (type-ahead)'
  K F2 'used \|.*keys=TextBox RenameBox' 'Hub results: F2 renames'
  K Enter 'used \|' 'the name kept'
  Focus 'File Hub:SearchBox'; K Enter 'used \|.*keys=ListView' 'the results again'
  K Down 'used|passed' 'the first one'
  Check (Test-Path "$G\zzgone") 'Hub results: there before Delete'
  K Delete 'used \|' 'Hub results: Delete'
  Check (Wait-Until { !(Test-Path "$G\zzgone") } 'the file recycled' 8 -Try) 'Hub results: the file is recycled'
  Text 'File Hub:SearchBox' rep-one
  Focus 'File Hub:SearchBox'; K Enter 'used \|.*keys=ListView' 'results'
  K Down 'used|passed' 'the first one'
  K Ctrl+Enter 'used \|.*windows=[^;]*ExplorerWindow' '56 Ctrl+Enter opens the result''s folder'
  Send '--window-command closewindow' | Out-Null
  # the settings search
  Focus 'File Hub:SearchBox'; K Esc 'used \|.*box=;' 'the search cleared'
  Text 'File Hub:SettingsSearch' 'dual'
  Focus 'File Hub:SettingsSearch'
  K Down 'used \|.*keys=ListBoxItem' 'settings box: Down into the results'
  K Esc 'used \|.*box=;.*keys=TextBox SettingsSearch' 'settings results: Esc goes back to the box'
  Ran Esc settingsresults settingsback 'settings results: Esc by the Hub''s action'
  Text 'File Hub:SettingsSearch' 'dual'
  Focus 'File Hub:SettingsSearch'; K Down 'used \|' 'down'
  K Enter 'used \|' 'settings results: Enter opens the setting'
  Ran Enter settingsresults settingsopen 'by the Hub''s action'

  # ------------------------------------------------------------ Springboard
  Send '--start' | Out-Null
  Text 'Start:SearchBox' rep
  Focus 'Start:ResultsList'
  K Up 'used \|.*keys=TextBox SearchBox' 'start: Up on the first is the box'
  Down 'keys=ListBoxItem' 'start box: Down goes into the results'
  Focus 'Start:ResultsList'
  K B 'passed \|.*box=repb;.*keys=TextBox SearchBox' '58 results: a letter goes back to the box'
  Text 'Start:SearchBox' rep
  Focus 'Start:ResultsList'
  # B13 with a real posted key: Windows makes the character after the keys have moved
  $line = Send '--post-key B' -Log 'Test post B:' -Seconds 8
  Check ($line -cmatch 'box=repb;.*keys=TextBox SearchBox') 'B13 the first letter lands in the box' $line
  Text 'Start:SearchBox' rep
  Focus 'Start:ResultsList'
  K Esc "used \|.*$(No StartMenuWindow)" '58 Esc hides, with text typed'

  # ------------------------------------------------------------ PDF page manager
  Send "`"$D2`""; Send '--window-command size=1200x800' | Out-Null
  V 'select plain.pdf'; V full
  Check (Wait-Until { Send "--viewer-state `"$S\state.json`""; (Get-Content "$S\state.json" -Raw) -match '"pages": 3' } 'the PDF' 15 -Try) 'the PDF is open'
  V 'pdf pages open'
  Focus 'Pages - :PagesList'
  K Ctrl+A 'used \|' '63 pages: Ctrl+A'
  K R 'used \|' '63 pages: R rotates'
  Ran R pdfpages pagesrotate '63 by the page manager''s action'
  K Ctrl+Z 'used \|' '63 pages: Ctrl+Z'
  Ran Ctrl+Z pdfpages pagesundo '63 undone'
  Focus 'Pages - :PagesSplitBox'
  K R 'passed \|.*keys=TextBox PagesSplitBox' '63 pages box: R is typed'
  K Esc "used \|.*$(No PdfPagesWindow)" '63 Esc from the box closes'
  V split

  # ------------------------------------------------------------ flyout and Open/Save strip
  Send '--flyout' | Out-Null
  Focus 'Calendar:window'
  K Esc "used \|.*$(No CalendarFlyout)" 'flyout: Esc hides'
  Send '--open-save-strip' | Out-Null
  Text 'FileHub Open:StripSearch' rep
  Focus 'FileHub Open:StripSearch'
  [void](Wait-Until { Send "--snap `"FileHub Open`" `"$S\strip.png`""; $true } 'the rows' 3 -Try)
  K Down 'used \|' 'strip: Down picks'
  K Up 'used \|' 'strip: Up picks'
  K Enter 'used \|' 'strip: Enter goes to the pick'
  Check (Wait-Until { (Show-Log 'Open/Save window of a test to .*rep-' 1).Count -eq 1 } 'the jump' 8 -Try) 'strip: it went for the picked folder'
  Text 'FileHub Open:StripSearch' rep
  K Esc 'used \|.*box=;' 'strip: Esc clears'

  # ------------------------------------------------------------ a clicked quick preview (B12)
  Go $P; V 'select a.png'; Focus search
  Down 'keys=ListView' 'Explorer search box: Down goes into the files'
  Focus list
  K Space 'used \|.*preview=True' 'preview'
  Focus preview
  K F2 'used \|.*preview=False.*keys=TextBox RenameBox' 'B12 clicked preview: F2 renames'
  Start-Sleep -Milliseconds 300   # a queued hand-back would commit the box: it must still be there
  K Esc '.*keys=ListView' 'B12 the box stayed, Esc cancels'
  V 'select b.png'; Focus list
  K Space 'used \|.*preview=True' 'preview'
  Focus preview
  K Delete 'used \|' 'B12 clicked preview: Delete'
  Check (Wait-Until { !(Test-Path "$P\b.png") } 'recycled' 8 -Try) 'B12 the file is recycled'
  K Esc '.' 'shut'
  V 'select words.txt'; Focus list
  K Space 'used \|.*preview=True' 'preview of a text file'
  Focus QuickPreviewText
  K Delete 'used \|' 'B12 preview text: Delete'
  Check (Wait-Until { !(Test-Path "$P\words.txt") } 'recycled' 8 -Try) 'B12 the text file is recycled'
  K Esc '.' 'shut'
  Go $D2; V 'select plain.pdf'; Focus list
  K Space 'used \|.*preview=True' 'preview of a PDF'
  Focus preview
  K Ctrl+F 'used \|.*preview=True' 'B12 preview PDF: Ctrl+F is its own find'
  Ran Ctrl+F pdf pdffind 'B12 by the PDF''s action'
  K Ctrl+A 'used \|' 'preview PDF: Ctrl+A selects its text'
  K Esc 'used \|.*preview=False' 'Esc closes the preview'

  # ------------------------------------------------------------ Classic Start
  Stop-Copy
  $more.StartMenu = @{ Style = 'Classic'; Pinned = @(@{ Label = 'rep-one'; Path = "$T\rep-one" }) }
  New-Data $more
  Start-Copy
  Send '--start' | Out-Null
  Focus 'Start:SearchBox'
  K Down 'used \|' 'classic box: Down picks the first pin'
  Focus 'Start:PinnedList'
  K Enter "used \|.*windows=(?![^;]*ClassicStartMenu)[^;]*ExplorerWindow" 'classic list: Enter opens the pin'
  Send '--window-command closewindow' | Out-Null
  Send '--start' | Out-Null
  Text 'Start:SearchBox' rep
  Focus 'Start:SearchBox'
  K Esc 'used \|.*box=;.*windows=[^;]*ClassicStartMenu' '59 classic: Esc clears the text'
  K Esc "used \|.*$(No ClassicStartMenu)" '59 and again closes'
  Send '--start' | Out-Null
  Captured R 'box=r; open=True' '60 passive: a letter'
  Captured Escape 'box=; open=True' '60 passive: Esc clears'
  Captured Escape 'open=False' '60 passive: Esc closes'
}
"SURFACE KEYS: $($script:failed.Count) bad"
