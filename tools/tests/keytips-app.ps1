# Key tips (a tap of Alt badges every clickable thing; typing a badge presses it), sent with --press in background test
# mode on a hidden desktop. Nothing here opens a file or a program: rows are only selected, Start tiles never pressed.
# -Look keeps a picture of the badged Explorer window.
param([string]$Library, [string]$Exe, [switch]$Look)
if (!$Library) { $Library = "$(if ($env:TESTS_PROJECT) { $env:TESTS_PROJECT } else { "$PSScriptRoot\..\.." })\FileHub-Library" }
# an agent's copy has no library of its own: the project's
if (!(Test-Path "$Library\pdfium") -and $Library -match '^(.+?)\\\.claude\\worktrees\\') { $Library = "$($Matches[1])\FileHub-Library" }
if (!(Test-Path "$Library\pdfium")) { "CANNOT TEST: no pdfium in $Library"; exit 1 }
. "$PSScriptRoot\lib.ps1" -Name keytips -Library (Resolve-Path -LiteralPath $Library).ProviderPath -Exe $Exe

function Count([string]$what) { @(Log | Select-String $what -SimpleMatch).Count }
function P([string]$chord) { $line = Send "--press $chord" -Log "Test press $($chord):" -Seconds 8; $line }
function Focus($part) { Send "--focus `"$part`"" -Log "Test focus $part" -Seconds 8 | Out-Null }
# what a harmless key says the window is like now
function Now { P F24 }
# taps Alt (or $with): the badges as "code=type name", or nothing when none came up
function Tips([string]$with = 'Alt') {
  $n = Count 'KeyTips: shown'
  P $with | Out-Null
  $all = @(Log | Select-String 'KeyTips: shown' -SimpleMatch)
  if ($all.Count -le $n) { $script:shown = @(); $script:head = ''; return }
  $script:head = $all[-1].Line -replace '^.*KeyTips: ', ''
  $script:shown = @(($script:head -replace '^.*? ms: ', '' -replace ' \|\s*$', '') -split ' \| ')
}
function Has([string]$name) { [bool]($script:shown -match "=$name") }
function Code([string]$name) { "$($script:shown -match "=$name" | Select-Object -First 1)" -replace '=.*' }
# types a badge's code and waits for its control to be pressed
function Press([string]$name, [string]$what) {
  $code = Code $name
  if (!$code) { Check $false $what "no badge for $name in: $($script:shown -join ' | ')"; return }
  $n = Count "KeyTips: $code -> "
  # an action's badge is its key, typed whole ("Shift+D", "F5"); any other is one or two letters
  if ($code -match '\+|^(F\d+|Enter|Delete|Space|Oem\d)$') { P $code | Out-Null } else { foreach ($c in $code.ToCharArray()) { P "$c" | Out-Null } }
  $ok = Wait-Until { (Count "KeyTips: $code -> ") -gt $n } $what 5 -Try
  Wait-Quiet
  Check $ok $what "typed $code"
}
# every name has its badge
function Badged([string[]]$names, [string]$what) {
  $missing = @($names | Where-Object { !(Has $_) })
  Check (!$missing) $what "no badge for: $($missing -join ', ')  --  $($script:shown -join ' | ')"
}
function Gone([string]$chord, [string]$what) { $n = Count 'KeyTips: gone'; P $chord | Out-Null; Check ((Count 'KeyTips: gone') -gt $n) $what }

# a PDF of two pages: on the first a link to the second and a tick box
function New-Pdf($path) {
  $text = 'BT /F1 24 Tf 72 760 Td (Key tips test) Tj ET'
  $o = @('<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [8 0 R] /DA (/Helv 12 Tf 0 g) /DR << /Font << /Helv 9 0 R >> >> >> >>', '<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>',
    '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 9 0 R >> >> /Contents 10 0 R /Annots [7 0 R 8 0 R] >>', '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>',
    "<< /Type /XObject /Subtype /Form /BBox [0 0 18 18] /Length 14 >>`nstream`n0 0 18 18 re f`nendstream", "<< /Type /XObject /Subtype /Form /BBox [0 0 18 18] /Length 1 >>`nstream`n `nendstream",
    '<< /Type /Annot /Subtype /Link /Rect [72 700 300 730] /Border [0 0 0] /Dest [4 0 R /Fit] >>',
    '<< /Type /Annot /Subtype /Widget /FT /Btn /T (tick) /Rect [72 620 92 640] /V /Off /AS /Off /AP << /N << /Yes 5 0 R /Off 6 0 R >> >> /P 3 0 R /F 4 >>',
    '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>', "<< /Length $($text.Length) >>`nstream`n$text`nendstream")
  $b = New-Object Text.StringBuilder "%PDF-1.7`n"; $at = @()
  for ($i = 0; $i -lt $o.Count; $i++) { $at += $b.Length; [void]$b.Append("$($i + 1) 0 obj`n$($o[$i])`nendobj`n") }
  $x = $b.Length; [void]$b.Append("xref`n0 $($o.Count + 1)`n0000000000 65535 f `n")
  foreach ($a in $at) { [void]$b.Append(('{0:D10} 00000 n ' -f $a) + "`n") }
  [void]$b.Append("trailer`n<< /Size $($o.Count + 1) /Root 1 0 R >>`nstartxref`n$x`n%%EOF`n")
  [IO.File]::WriteAllText($path, $b.ToString(), [Text.Encoding]::ASCII)
}

Test-App 39 -Keep:$Look {
  $more = @{ Index = @{ GetLibrary = $false }; Explorer = @{ ShowPreviewPane = $true }; StartMenu = @{ Style = 'Tiles'; Pinned = @(@{ Label = 'pin-one'; Path = "$T\pics" }) } }
  New-Data $more
  # a settings file with no version is brought up to date, which picks the Classic menu
  [IO.File]::WriteAllText("$D\settings.json", ([IO.File]::ReadAllText("$D\settings.json") -replace '^\{', '{"Version":99,'))
  $P = "$T\pics"; $M = "$T\many"
  foreach ($f in $P, "$P\sub", $M) { [void][IO.Directory]::CreateDirectory($f) }
  Add-Type -AssemblyName System.Drawing
  foreach ($f in 'a.png', 'b.png') { $bmp = New-Object Drawing.Bitmap 640, 480; $bmp.Save("$P\$f"); $bmp.Dispose() }
  [IO.File]::WriteAllText("$P\words.txt", 'one two')
  New-Pdf "$P\z.pdf"
  foreach ($i in 10..45) { [IO.File]::WriteAllText("$M\file$i.txt", 'x') }
  Start-Copy; Send "`"$P`""; Send '--window-command size=1200x800'
  Focus list

  # ------------------------------------------------------------ Explorer: what gets a badge
  Tips
  Badged @('Button New', 'Button Sort', 'Button View', 'Button Hub', 'Button RefreshBtn', 'Button UpBtn', 'ToggleButton NavToggle', 'ToggleButton PauseToggle', 'ToggleButton DualToggle',
    'TextBox SearchBox', 'Border AddressBorder', 'Border bd', 'Button Close tab', 'ListViewItem b.png', 'TreeViewItem', 'GridViewColumnHeader') 'every kind of control in the Explorer window has a badge'
  if (!$script:shown) { throw 'a tap of Alt shows no badges: the rest depends on them' }
  $codes = $script:shown -replace '=.*'
  Check ($codes.Count -gt 30 -and ($codes | Sort-Object -Unique).Count -eq $codes.Count -and $script:head -match "shown $($codes.Count) of $($codes.Count) ") 'a code each, all different' $script:head
  Check (!(Has 'Grid ') -and !(Has 'ItemsControl') -and !(Has 'Button BackBtn')) 'no badge on drag handles, the tab strip or a greyed button' ($script:shown -join ' | ')
  Check ($script:head -match ' in (\d+) ms' -and [int]$Matches[1] -lt 300) 'the badges are instant' $script:head
  if ($Look) { Send "--snap pics `"$S\badges.png`"" | Out-Null }
  # ------------------------------------------------------------ not a wall: an action's key closes them and runs
  $n = Count 'KeyTips: gone'
  $line = P Ctrl+T
  Check ($line -match 'used \|.*tabs=2 ' -and (Count 'KeyTips: gone') -gt $n) 'up, an action key still works: Ctrl+T closes them and opens a tab' $line
  P Ctrl+W | Out-Null
  Check ((Now) -match 'state=Split.*tabs=1 ') 'and Ctrl+W closes it'
  Tips; Gone Esc 'Esc leaves'
  Tips; Gone Alt 'Alt leaves too'
  # ------------------------------------------------------------ what is not a tap
  $n = Count 'KeyTips: shown'
  P AltDown | Out-Null; $line = P Alt+P; P AltUp | Out-Null
  Check ($line -match 'used \|' -and (Count 'KeyTips: shown') -eq $n) 'Alt+P is the preview pane, not a tap' $line
  P Alt+P | Out-Null
  P AltGr | Out-Null
  Check ((Count 'KeyTips: shown') -eq $n) 'AltGr is not a tap'
  # ------------------------------------------------------------ pressing
  Tips; Press 'ListViewItem b.png' 'a row: its badge presses it'
  Check ((Now) -match 'sel=b.png') 'the row is selected'
  Tips; Press 'TextBox SearchBox' 'the search box'
  Check ((Now) -match 'keys=TextBox SearchBox') 'it has the keys'
  Tips; Check (Has 'Button Sort') 'a tap from a text box works too'; Gone Esc 'and Esc leaves it'
  Focus list
  Tips; Press 'Border AddressBorder' 'the address bar (a Border that listens for clicks)'
  $line = Now; Check ($line -match 'keys=TextBox AddressBox') 'it is being typed in' $line
  Focus list
  Tips; Press 'Button New tab' 'the new tab button'
  Check ((Now) -match 'tabs=2 ') 'two tabs'
  Send "--address `"$M`"" | Out-Null
  Focus list
  # ------------------------------------------------------------ more than 36: pairs
  Tips
  $pair = @($script:shown -cmatch '^[HJKLUIOPNMY][A-Z]=ListViewItem file') | Select-Object -First 1
  Check ([bool]$pair) 'with many controls some badges are two keys' ($script:shown -join ' | ')
  if ($pair) {
    $code = $pair -replace '=.*'; $file = $pair -replace '^.*ListViewItem ' -replace ' \[[^\]]*\]$'   # a badge ends in its action's [id]
    P "$($code[0])" | Out-Null; P Backspace | Out-Null
    Press "ListViewItem $([regex]::Escape($file))" 'a pair, after a first letter taken back'
    Check ((Now) -match "sel=$([regex]::Escape($file))") 'that row is selected'
  }
  Tips; Press 'Border bd' 'the first tab (a click, as routed events)'
  Check ((Now) -match 'at=pics ') 'back on the first tab'
  # ------------------------------------------------------------ covered things, the viewer and a PDF
  Focus list; Send '--viewer select a.png' -Log 'Test viewer select:' | Out-Null
  $line = P Space
  Tips
  Check ($line -match 'preview=True' -and $script:shown -and !(Has 'ListViewItem')) 'the quick preview covers the list: no badge under it' ($script:shown -join ' | ')
  Gone Esc 'Esc leaves the badges'
  P Esc | Out-Null
  Send '--viewer select z.pdf' -Log 'Test viewer select:' | Out-Null
  Send '--viewer full' -Log 'Test viewer full:' | Out-Null
  Focus viewer
  $found = Wait-Until { Tips; if ((Has 'field tick') -and (Has 'link to page 2')) { $true } else { if ($script:shown) { P Esc | Out-Null }; $false } } 'the PDF to show' 15 -Try
  Check ($found -and (Has 'link to page 2') -and !(Has 'ListViewItem')) 'a PDF: its link and its tick box have badges, the hidden list none' ($script:shown -join ' | ')
  Press 'field tick' 'the tick box'
  Tips; Press 'link to page' 'the link'
  Check ((Wait-Until { Send "--viewer-state `"$S\v.json`""; (Test-Path "$S\v.json") -and (Get-Content "$S\v.json" -Raw) -match '"page":\s*2' } 'page 2' 8 -Try)) 'the link went to page 2'
  Send '--viewer split' -Log 'Test viewer split:' | Out-Null
  # ------------------------------------------------------------ the Hub
  Send '--hub pin' | Out-Null
  Focus 'File Hub:SearchBox'
  Tips
  Check ($script:head -match 'in HubWindow' -and (Has 'TextBox SearchBox') -and (Has '\w*Button')) 'the Hub has badges' "$($script:head)"
  Gone Esc 'Esc leaves them'
  # ------------------------------------------------------------ Start, tiles (no tile is pressed: it would open)
  Send '--start' | Out-Null
  Focus 'Start:ResultsList'
  Tips
  Check ($script:head -match 'in StartMenuWindow' -and (Has 'Button .*\\pics')) 'the Start menu: its tiles have badges' "$($script:head)"
  Gone Esc 'Esc leaves them'

  # ------------------------------------------------------------ rebound to a key, and the Classic Start menu
  Stop-Copy
  $more.StartMenu.Style = 'Classic'
  $more.General = @{ HubHotkey = ''; Shortcuts = @{ keytips = 'F9' } }
  New-Data $more
  Start-Copy
  Send "`"$P`""; Focus list
  Tips Alt
  Check (!$script:shown) 'rebound: Alt no longer shows them'
  Tips F9
  Check (Has 'Button Sort') 'the new key does' "$($script:head)"
  Gone F9 'and leaves them'
  Send '--start' | Out-Null
  Focus 'Start:SearchBox'
  Tips F9
  Check ($script:head -match 'in ClassicStartMenu' -and (Has 'ListBoxItem') -and (Has 'TextBox SearchBox') -and (Has 'Button')) 'the Classic menu has badges' "$($script:head) $($script:shown -join ' | ')"
}
"KEY TIPS: $($script:failed.Count) bad"
