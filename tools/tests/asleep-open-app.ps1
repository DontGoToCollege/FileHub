# Opening a picture, video, sound file and PDF on a sleeping drive (--test-asleep): the viewer comes up and loads each by itself,
# by the menu's Open and by Enter in the list (as a double-click), also when the preview pane already showed the asleep card;
# each open logs its "Open:" line (was asleep, how long), and a PDF that can't open logs that, not a time.
# -Bad opens the viewer without opening the file (the asleep card stays), to show the checks notice a viewer that never loads.
param([string]$Library = "$PSScriptRoot\..\..\FileHub-Library", [switch]$Bad)
$ErrorActionPreference = 'Stop'
$lib = (Resolve-Path -LiteralPath $Library).ProviderPath
. "$PSScriptRoot\lib.ps1" -Name asleep -Library $lib
Clear-Test
New-Data @{ Explorer = @{ ShowPreviewPane = $false; OpenMediaInFileHub = $true; OpenPdfInFileHub = $true }; Viewer = @{ Mute = $true } }
Add-Type -AssemblyName System.Drawing
$b = New-Object Drawing.Bitmap 1600, 1000; $g = [Drawing.Graphics]::FromImage($b); $g.Clear('Red'); $g.Dispose(); $b.Save("$T\a.jpg", [Drawing.Imaging.ImageFormat]::Jpeg); $b.Dispose()
$ff = "$lib\ffmpeg\ffmpeg.exe"
& $ff -v error -f lavfi -i testsrc=duration=20:size=320x240:rate=10 -pix_fmt yuv420p "$T\b.mp4"
& $ff -v error -f lavfi -i anullsrc -t 20 "$T\c.wav"
# a one-page PDF with a correct cross-reference table
$objs = '<</Type/Catalog/Pages 2 0 R>>', '<</Type/Pages/Kids[3 0 R]/Count 1>>', '<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]>>'
$pdf = "%PDF-1.4`n"; $at = @()
for ($i = 0; $i -lt 3; $i++) { $at += $pdf.Length; $pdf += "$($i + 1) 0 obj`n$($objs[$i])`nendobj`n" }
$x = $pdf.Length; $pdf += "xref`n0 4`n0000000000 65535 f `n"; foreach ($o in $at) { $pdf += "{0:D10} 00000 n `n" -f $o }
$pdf += "trailer`n<</Size 4/Root 1 0 R>>`nstartxref`n$x`n%%EOF"
[IO.File]::WriteAllText("$T\d.pdf", $pdf, [Text.Encoding]::ASCII)
[IO.File]::WriteAllText("$T\e.pdf", "%PDF-1.4`nnot a pdf", [Text.Encoding]::ASCII)
function State { Remove-Item "$S\state.json" -ErrorAction SilentlyContinue; Send "--viewer-state `"$S\state.json`""; Wait-Until { Test-Path "$S\state.json" } 'the viewer state'; Get-Content "$S\state.json" -Raw | ConvertFrom-Json }
function Opens([string]$name) { @(Log | Select-String "Open: $([regex]::Escape($name)) on .*, was asleep: .*full \d+ ms \(viewer\)").Count }
# -Enter: Enter in the list, the path a double-click takes; else the menu's Open
function Open-It([string]$name, [scriptblock]$ok, [switch]$Enter) {
  $n = Opens $name
  if ($Bad) { Send '--viewer full' }
  elseif ($Enter) { Send '--focus list' -Log 'Test focus list' | Out-Null; Send '--press Enter' -Log 'Test press Enter:' | Out-Null }
  else { Send '--pane-command open' }
  Opened $name $ok
  Check (Wait-Until { (Opens $name) -gt $n } 'the Open: line' $(if ($Bad) { 3 } else { 10 }) -Try) "$name`: how long it took is logged" (Show-Log '\] Open: ' 3)
}
function Opened([string]$name, [scriptblock]$ok) {
  $script:st = $null
  [void](Wait-Until { $script:st = State; $script:st.shown -and (Split-Path $script:st.shown -Leaf) -eq $name -and (& $ok $script:st) } $name $(if ($Bad) { 4 } else { 20 }) -Try)
  $good = $script:st.shown -and (Split-Path $script:st.shown -Leaf) -eq $name -and (& $ok $script:st)
  Check ($good -and $script:st.state -ne 'Closed') "$name opens on a sleeping drive and loads by itself" "$($script:st.state) $($script:st.stage) $($script:st.audio)"
}
Test-App 15 {
  Start-Copy '--test-asleep', $T[0]; Send "`"$T`""
  foreach ($c in @('a.jpg', { param($s) $s.stage -eq 'sharp' }), @('b.mp4', { param($s) $s.stage -eq 'video' }), @('c.wav', { param($s) $s.stage -eq 'audio' -and $s.audio.stage -eq 'playing' }), @('d.pdf', { param($s) $s.stage -eq 'pdf' })) {
    Send "--viewer select `"$($c[0])`""; Open-It $c[0] $c[1]
    "    stage $($st.stage) state $($st.state) audio $($st.audio | ConvertTo-Json -Compress -Depth 3)"
    Send '--viewer close'
  }
  # right after a picture: its time must not be taken for the PDF's
  Send '--viewer select "a.jpg"'; Send '--viewer full'; Send '--viewer close'
  Send '--viewer select "e.pdf"'; if ($Bad) { Send '--viewer full' } else { Send '--pane-command open' }
  Opened 'e.pdf' { param($s) $s.stage -eq 'pdf' }
  Check ((Wait-Until { @(Log | Select-String '\] Open: e\.pdf .*was asleep: can''t open after').Count } 'the failed Open: line' $(if ($Bad) { 3 } else { 10 }) -Try) -and !(Log | Select-String '\] Open: e\.pdf .*full \d+ ms')) 'e.pdf: logged as not opening, with no made-up time' (Show-Log '\] Open: e' 3)
  Send '--viewer close'
  # as a real double-click does it: the preview pane already shows the asleep card when the file is opened
  Send '--viewer split'
  foreach ($c in @('a.jpg', { param($s) $s.stage -eq 'sharp' }), @('b.mp4', { param($s) $s.stage -eq 'video' })) {
    Send "--viewer select `"$($c[0])`""; $before = (State).stage
    Open-It $c[0] $c[1] -Enter
    "    in the pane before opening: $before; after: $($st.stage) $($st.state)"
    Send '--viewer split'
  }
  Check (!(Log | Select-String '\[ERROR\]')) 'no errors in the log' (Show-Log 'ERROR|xception' 3)
  Show-Log 'Woke|\] Open: ' 12
}
'ASLEEP OPEN: 0 bad'
