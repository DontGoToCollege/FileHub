. C:\Test\guest.ps1
if (!(Test-Path N:\)) { 'select vdisk file=C:\Test\n.vhdx', 'attach vdisk' | Set-Content C:\Test\dp2.txt -Encoding ascii; [void](diskpart /s C:\Test\dp2.txt); Start-Sleep 2 }
foreach ($how in 'move', 'copy') {
    Clear-All; Get-ChildItem N:\ -Force -Filter dst* | Remove-Item -Recurse -Force; Remove-Item N:\late.tmp -ErrorAction SilentlyContinue
    [void][IO.Directory]::CreateDirectory('C:\Test\src'); $r = New-Object Random 5
    for ($i = 0; $i -lt 150; $i++) { $b = New-Object byte[] 100KB; $r.NextBytes($b); [IO.File]::WriteAllBytes("C:\Test\src\m$i.bin", $b) }
    $want = Hashes 'C:\Test\src'
    # another program eats the room as soon as the job has made its folder
    $eat = Start-Job { while (!(Test-Path N:\dst\src)) { Start-Sleep -Milliseconds 2 }; $f = [IO.File]::Create('N:\late.tmp'); $z = New-Object byte[] 1MB; try { for ($k = 0; $k -lt 18; $k++) { $f.Write($z, 0, 1MB); $f.Flush($true) } } catch { } ; $f.Dispose() }
    Start-Sleep 3; "free before: $([math]::Round((Get-PSDrive N).Free/1MB,1)) MB"
    $code = Run @('--filework', $how, 'N:\dst', 'skip', 'C:\Test\src'); [void](Wait-Job $eat -Timeout 20); Remove-Job $eat -Force
    $rep = (Report) -split "`r`n"; $lost = Lost $want @('C:\Test\src', 'N:\dst')
    "{0}: exit {1}, lost {2} of {3}, still at the old place {4}, temp files {5} | {6} | {7}" -f $how, $code, $lost, $want.Count, @(Get-ChildItem C:\Test\src).Count, @(Get-ChildItem N:\dst -Recurse -Filter *.fhpart).Count, $rep[1], ($rep[3..5] -join ' | ')
}
