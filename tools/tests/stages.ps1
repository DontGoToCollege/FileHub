. C:\Test\guest.ps1
"other drive: $other"
$bad = 0; $n = 0
foreach ($how in '--stop-at', '--cancel-at') { foreach ($stage in 'planned','recorded','folders','copied:1','copied:9','flushed:5','verified:5','placed:1','placed:9','synced','before source binned','source binned') {
    Clear-All; New-Tree C:\Test\src 24 1; $want = Hashes 'C:\Test\src'; $n++
    $code = Run @($how, $stage, '--filework', 'move', "$other\dst", 'skip', 'C:\Test\src')
    $lost = Lost $want @('C:\Test\src', "$other\dst"); if ($lost) { $bad++ }
    # the stage was really reached: killed (-1), cancelled (1), or too late to cancel (0)
    if ($code -ne $(if ($how -eq '--stop-at') { -1 } elseif ($stage -eq 'source binned') { 0 } else { 1 })) { $bad++; '   wrong exit code' }
    $parts = @(Get-ChildItem "$other\dst" -Recurse -Force -Filter *.fhpart -ErrorAction SilentlyContinue).Count
    $left = ''; if ($how -eq '--stop-at') { [void](Run @('--filework-left')); $left = ((Report) -split "`r`n")[0] }
    "{0} {1,-22} lost {2} of {3}, exit {4}, temp files {5} {6}" -f $how, $stage, $lost, $want.Count, $code, $parts, $left
    if ($how -eq '--cancel-at' -and $parts) { $bad++; '   temp files left after a cancel' }
} }
foreach ($how in '--stop-at', '--cancel-at') { foreach ($stage in 'verified', 'synced', 'before old binned', 'old binned', 'replaced') {
    Clear-All; New-Tree C:\Test\src 12 1; New-Tree "$other\dst\src" 12 1; $n++
    Get-ChildItem "$other\dst\src" -Recurse -Force -File | ForEach-Object { $_.Attributes = 'Normal'; [IO.File]::AppendAllText($_.FullName, 'OLD') }
    $want = Hashes @('C:\Test\src', "$other\dst")
    $code = Run @($how, $stage, '--filework', 'move', "$other\dst", 'replace', 'C:\Test\src')
    $lost = Lost $want @('C:\Test\src', "$other\dst"); if ($lost) { $bad++ }
    if ($code -ne $(if ($how -eq '--stop-at') { -1 } else { 1 })) { $bad++; '   wrong exit code' }
    "REPLACE {0} {1,-18} lost {2} of {3}, exit {4}" -f $how, $stage, $lost, $want.Count, $code
} }
"STAGES: $n runs, $bad bad"
