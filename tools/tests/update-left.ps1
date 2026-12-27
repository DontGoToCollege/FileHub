# Nothing of an update left behind, nothing typed lost: a version that can't be kept after its download (as on a full drive) goes altogether, text still
# being typed in a PDF form survives closing FileHub at once, and a picture taken out of an archive never gets its thumbnail stored.
param([string]$Library = "$PSScriptRoot\..\..\FileHub-Library")
. "$PSScriptRoot\update-lib.ps1" -Name updateleft -Library $Library
function State { Remove-Item "$S\state.json" -ErrorAction SilentlyContinue; Send "--viewer-state `"$S\state.json`""; Wait-Until { Test-Path "$S\state.json" } 'the viewer state'; Get-Content "$S\state.json" -Raw | ConvertFrom-Json }
function Stored([string]$text) {
  foreach ($x in "$D\thumbs.db", "$D\thumbs.db-wal") { if (Test-Path $x) {
    $r = New-Object IO.FileStream $x, 'Open', 'Read', 'ReadWrite,Delete'; $m = New-Object IO.MemoryStream; $r.CopyTo($m); $r.Dispose()
    if ([Text.Encoding]::GetEncoding(28591).GetString($m.ToArray()).Contains($text)) { return $true } } }
  $false
}

Test-Update 6 {
  # a folder in the way of FileHub.previous.exe: the last step after the download fails, as on a drive that is just full
  New-Case; [void][IO.Directory]::CreateDirectory("$A\FileHub.previous.exe"); Set-Release $NewV; Launch
  Check (Wait-Until { (Count "The update wasn't installed") -gt 0 } 'the failure' 60 -Try) 'the version before could not be kept' (Show-Log 'Update' 4)
  Check (!(Left) -and $server.Asked -eq 1) 'and nothing of the download stays' (Left)
  Stop-Copy; [IO.Directory]::Delete("$A\FileHub.previous.exe")

  New-Case; New-Data @{ Index = @{ GetLibrary = $false }; Explorer = @{ ShowPreviewPane = $true } }; Set-Release $OldV
  # a form with one text field
  $o = '<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] /DR << /Font << /Helv 5 0 R >> >> /DA (/Helv 0 Tf 0 g) >> >>', '<< /Type /Pages /Kids [3 0 R] /Count 1 >>', '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Annots [4 0 R] >>',
    '<< /Type /Annot /Subtype /Widget /F 4 /P 3 0 R /FT /Tx /T (name) /Rect [100 700 300 720] /DA (/Helv 12 Tf 0 g) >>', '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>'
  $pdf = "%PDF-1.7`n"; $offsets = foreach ($i in 0..4) { $pdf.Length; $pdf += "$($i + 1) 0 obj`n$($o[$i])`nendobj`n" }; $xref = $pdf.Length
  $pdf += "xref`n0 6`n0000000000 65535 f `n" + (($offsets | ForEach-Object { '{0:D10} 00000 n ' -f $_ }) -join "`n") + "`ntrailer`n<< /Size 6 /Root 1 0 R >>`nstartxref`n$xref`n%%EOF`n"
  [IO.File]::WriteAllText("$T\form.pdf", $pdf, [Text.Encoding]::ASCII); $form = Hash "$T\form.pdf"
  # two pictures: one where archives' files go, one beside it
  $zip = "$T\FileHub-zip\ab12cd34"; $plain = "$T\plain"; Add-Type -AssemblyName System.Drawing
  foreach ($f in "$zip\secret.jpg", "$plain\open.jpg") { [void][IO.Directory]::CreateDirectory((Split-Path $f)); $b = New-Object Drawing.Bitmap 300, 200; $b.Save($f, 'Jpeg'); $b.Dispose(); [IO.File]::SetLastWriteTimeUtc($f, [DateTime]::UtcNow.AddHours(-1)) }

  # typed, the field not left, and closed at once
  Launch; Send "`"$T`""; Send '--viewer select form.pdf'
  Wait-Until { Send '--viewer pdf field name'; [bool]((State).pdf.form.editor) } 'the field to open' 30
  Send '--viewer pdf type hello' -NoWait; Send '--exit' -NoWait
  Check ($script:app.WaitForExit(30000)) 'FileHub closes with a field being typed in'
  Exit-Turn; Launch; Send "`"$T`""; Send '--viewer select form.pdf'
  [void](Wait-Until { $script:f = (State).pdf.form; $script:f.values -match 'name=hello' } 'the form' 20 -Try)
  Check ($script:f.dirty -and $script:f.values -match 'name=hello' -and (Hash "$T\form.pdf") -eq $form) 'and what was typed is there at the next start' ($script:f | ConvertTo-Json -Compress)

  Send "`"$zip`""; Send '--pane-command view:LargeIcons'; Send '--viewer select secret.jpg'; $shown = Wait-Until { (State).stage -eq 'sharp' } 'the picture from the archive' 20 -Try; Wait-Quiet
  Send "`"$plain`""; Send '--pane-command view:LargeIcons'; Send '--viewer select open.jpg'
  Check ($shown -and (Wait-Until { Stored 'open.jpg' } 'the ordinary thumbnail' 30 -Try)) "an ordinary picture's thumbnail is stored" "secret shown: $shown"
  Check (!(Stored 'secret.jpg')) 'one from an archive is not'
  Stop-Copy
}
'UPDATE LEFT: 0 bad'
