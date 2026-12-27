# An update waits for unfinished work. With a new version ready and a copy, a conversion, a video crop or an unsaved PDF form under way, neither
# "Restart to update" nor starting FileHub again may install it; the work ends whole. Told to close, FileHub finishes the copy and keeps the
# form's changes, and only then does the next start install.
param([string]$Library = "$PSScriptRoot\..\..\FileHub-Library")   # an agent's copy of the project has none: the owner's
. "$PSScriptRoot\update-lib.ps1" -Name updatebusy -Library $Library
$ffmpeg = "$Library\ffmpeg\ffmpeg.exe"
function State { Remove-Item "$S\state.json" -ErrorAction SilentlyContinue; Send "--viewer-state `"$S\state.json`"" -NoWait; if (Wait-Until { Test-Path "$S\state.json" } 'its answer' 15 -Try) { Start-Sleep -Milliseconds 100; Get-Content "$S\state.json" -Raw | ConvertFrom-Json } }
# files being written: a conversion (.fhpart) or a crop (~name.cropping-)
function Temps { @(Get-ChildItem $T -Recurse -Force -File | Where-Object Name -match "\.fhpart|\.cropping-").Count }
# the button, then one more launch; the answer to State comes after both were dealt with
function Waits([string]$What, [scriptblock]$Going) {
  $before = & $Going
  Send '--click RestartToUpdate' -NoWait; Send '--tray' -NoWait; $answer = State
  $ok = $answer -and !$script:app.HasExited -and !(Mine | Where-Object Name -like '*previous*') -and (Hash $Exe) -eq $sum[$OldV] -and (Note) -like "ready $NewV*"
  $after = & $Going
  Check ($before -and $after) "$What was under way when it was asked" "before: $before, after: $after"
  Check $ok "${What}: Restart to update and another start leave it alone" "closed: $($script:app.HasExited), note: $(Note), left: $(Left)"
}
# a copy that stands still at the question about a name that is taken, until it is answered
function Start-Copying([string]$to) {
  [void][IO.Directory]::CreateDirectory("$T\$to\from"); [IO.File]::WriteAllText("$T\$to\from\f1.bin", "old"); $script:copies = Count "Test file work:"
  Remove-Item "$S\ask.png" -ErrorAction SilentlyContinue; Send "--file-op copy `"$T\$to`" `"$T\from`"" -NoWait
  Wait-Until { Send "--snap `"name is taken`" `"$S\ask.png`"" -NoWait; Test-Path "$S\ask.png" } "the question about the name"
}
function Copying { (Count "Test file work:") -eq $script:copies }
function Answer-Copy { Send "--click ClashReplaceAll" -NoWait; Send "--click ClashOk" -NoWait }
# pauses the job whose progress window is up (it comes after half a second)
function Pause-Job { Remove-Item "$S\job.png" -ErrorAction SilentlyContinue; Wait-Until { Send "--snap `"File work`" `"$S\job.png`"" -NoWait; Test-Path "$S\job.png" } 'the progress window'; Send '--click JobPause' -NoWait }

Test-Update 16 {
  New-Case; New-Data @{ Index = @{ GetLibrary = $false }; Explorer = @{ ShowPreviewPane = $true } }; Set-Release $NewV
  [void][IO.Directory]::CreateDirectory("$T\from")
  $b = New-Object byte[] 3000; $r = New-Object Random 5; foreach ($i in 1..300) { $r.NextBytes($b); [IO.File]::WriteAllBytes("$T\from\f$i.bin", $b) }
  & $ffmpeg -y -nostdin -v error -f lavfi -i testsrc2=s=1280x720:r=25:d=240 -c:v mpeg4 -q:v 8 "$T\v.avi"
  & $ffmpeg -y -nostdin -v error -f lavfi -i testsrc2=s=1920x1080:r=25:d=40 -c:v libopenh264 -b:v 8M "$T\w.mp4"
  # a form with one text field
  $o = '<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] /DR << /Font << /Helv 5 0 R >> >> /DA (/Helv 0 Tf 0 g) >> >>', '<< /Type /Pages /Kids [3 0 R] /Count 1 >>', '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Annots [4 0 R] >>',
    '<< /Type /Annot /Subtype /Widget /F 4 /P 3 0 R /FT /Tx /T (name) /Rect [100 700 300 720] /DA (/Helv 12 Tf 0 g) >>', '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>'
  $pdf = "%PDF-1.7`n"; $offsets = foreach ($i in 0..4) { $pdf.Length; $pdf += "$($i + 1) 0 obj`n$($o[$i])`nendobj`n" }; $xref = $pdf.Length
  $pdf += "xref`n0 6`n0000000000 65535 f `n" + (($offsets | ForEach-Object { '{0:D10} 00000 n ' -f $_ }) -join "`n") + "`ntrailer`n<< /Size 6 /Root 1 0 R >>`nstartxref`n$xref`n%%EOF`n"
  [IO.File]::WriteAllText("$T\form.pdf", $pdf, [Text.Encoding]::ASCII)
  $form = Hash "$T\form.pdf"; $want = (Get-ChildItem "$T\from" | Get-FileHash).Hash
  function Whole([string]$to) { $h = (Get-ChildItem "$T\$to\from" -File -ErrorAction SilentlyContinue | Get-FileHash).Hash; "$h" -eq "$want" }

  Launch '--page general'; Send "`"$T`""
  Wait-Until { (Note) -like "ready $NewV*" } 'the update to be ready' 60

  # (a) a copy
  Start-Copying "to"; Waits "a copy" { Copying }
  Answer-Copy; Wait-Until { !(Copying) } "the copy to end" 60
  Check (Whole 'to') 'the copy: every file is there and right'

  # (c) a conversion, then a crop
  $n = Count 'Test pane files convert'; Send "--pane-files convert `"$T\v.avi`" mp4" -NoWait; Pause-Job
  Waits 'a conversion' { (Count 'Test pane files convert') -eq $n }
  Send '--click JobPause' -NoWait; Wait-Until { (Count 'Test pane files convert') -gt $n } "the conversion to end" 180
  $long = & "$Library\ffmpeg\ffprobe.exe" -v error -show_entries format=duration -of csv=p=0 "$T\v.mp4"; Check ("$long" -match "^(239\.9|240)") "the conversion: the whole video" "$long s"
  Send '--viewer select w.mp4'
  Wait-Until { Send '--viewer crop start'; "$(Show-Log 'Test viewer crop start:' 1)" -notmatch 'not cropping' } 'the crop to open' 30
  Send '--viewer crop box=100,100,1600,800' -NoWait; Send '--viewer crop copy=1' -NoWait; Send '--viewer crop save' -NoWait
  Wait-Until { (Temps) -ge 1 } 'the crop to be written' 30
  Waits 'a video crop' { (Temps) -ge 1 }
  Wait-Until { !(Temps) } 'the crop to end' 120
  $crop = @(Get-ChildItem $T -File -Filter *.mp4 | Where-Object Name -notmatch "^[vw]\.mp4$")
  Check ($crop.Count -eq 1 -and "$(& "$Library\ffmpeg\ffprobe.exe" -v error -select_streams v:0 -show_entries stream=width,height -of csv=p=0 $crop[0].FullName)" -eq '1600,800') 'the crop: finished' "$($crop.Name)"

  # (b) a form being filled in: typed, and not even left yet. The list goes to the finished crop first: a file picked before that wouldn't stay
  Wait-Until { (State).shown -eq $crop[0].FullName } 'the crop to be selected' 30
  Send '--viewer select form.pdf'
  Wait-Until { Send '--viewer pdf field name' -NoWait; [bool]((State).pdf.form.editor) } 'the field to open' 30
  Send '--viewer pdf type hello' -NoWait
  Waits 'an unsaved PDF' { $true }
  $f = (State).pdf.form
  Check ($f.dirty -and $f.values -match 'name=hello' -and (Hash "$T\form.pdf") -eq $form) 'the form: still open, still unsaved' ($f | ConvertTo-Json -Compress)

  # told to close with a copy going on and the form unsaved, and started again meanwhile
  Start-Copying "to2"
  Send '--exit' -NoWait; Send '--tray' -NoWait
  Check ((State) -and !$script:app.HasExited -and (Hash $Exe) -eq $sum[$OldV]) 'closing waits for the copy, and a start meanwhile installs nothing' "closed: $($script:app.HasExited)"
  Answer-Copy
  Check ($script:app.WaitForExit(60000) -and (Whole 'to2')) 'the copy ends whole, then FileHub closes'
  Exit-Turn; Launch
  Check-Clean $NewV 'the next start installs the update'
  Send "`"$T`""; Send '--viewer select form.pdf'
  [void](Wait-Until { $script:f = (State).pdf.form; $script:f.values -match 'name=hello' } 'the form' 20 -Try)
  Check ($script:f.dirty -and $script:f.values -match 'name=hello' -and (Hash "$T\form.pdf") -eq $form) 'and what was typed in the form is still there' ($script:f | ConvertTo-Json -Compress)
  Stop-Copy
}
"UPDATE BUSY: 0 bad"
