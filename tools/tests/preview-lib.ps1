# Quick preview tests, on top of lib.ps1: what the preview shows, as text. Dot-source it; $S is the throwaway folder.
param([string]$S = "$env:TEMP\filehub-tests\preview-$PID", [string]$Library = "$PSScriptRoot\..\..\FileHub-Library")
. "$PSScriptRoot\lib.ps1" -Name preview -Folder $S -Library $Library
$PSDefaultParameterValues['Wait-Quiet:Seconds'] = 0.8   # a video or sound is playing in most steps, so it never goes quiet
function State { Remove-Item "$S\state.json" -ErrorAction SilentlyContinue; Send "--viewer-state `"$S\state.json`""; Wait-Until { Test-Path "$S\state.json" } 'the viewer state'; Get-Content "$S\state.json" -Raw | ConvertFrom-Json }
function Key($g, $focus = 'list') { Send "--viewer key $g $focus" }
function Say($what) { $s = State; $q = $s.quickPreview
  "$what | open=$($q.open) $($q.openMs) ms sel=$(if ($s.selected) { Split-Path $s.selected -Leaf }) side=$(if ($s.shown) { Split-Path $s.shown -Leaf })"
  foreach ($c in $q.cards) { "    $(Split-Path $c.file -Leaf): $($c.as)/$($c.part) stage=$($c.stage) content=$($c.contentMs) sharp=$($c.sharpMs) text=$($c.textLength) rows=$($c.rows) note='$($c.note)' view=$($c.viewButton) mpv=$($c.mpv.stage),pause=$($c.mpv.pause),mute=$($c.mpv.mute),first=$($c.mpv.firstFrameMs) audio=$($c.audio.stage) pdf=$($c.pdf.pages) err=$($c.error)" } }
function Mpvs { @(Get-CimInstance Win32_Process -Filter "Name='mpv.exe'" | Where-Object { $_.CommandLine -match "filehub-mpv-$($script:app.Id)-" }).Count }
function PdfHosts { @(Get-CimInstance Win32_Process -Filter "Name='FileHub.exe'" | Where-Object { $_.ParentProcessId -eq $script:app.Id -and $_.CommandLine -match '--pdf-host' }).Count }
