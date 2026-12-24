# "Convert to" in the running app, in background test mode: the menu's entries, what's selected afterwards, undo and redo, Cancel and Pause in the progress window, telling FileHub to close in mid-conversion.
# Needs ffmpeg for its two files. Made files that Undo binned: the caller removes them from the Recycle Bin by their own record.
. "$PSScriptRoot\lib.ps1" -Name convert
$PSDefaultParameterValues['Send:NoWait'] = $true   # most steps here act while a conversion runs
New-Data; $box = $T
$ffmpeg = "$Library\ffmpeg\ffmpeg.exe"
& $ffmpeg -y -nostdin -v error -f lavfi -i testsrc2=s=3000x2000 -frames:v 1 "$S\p1.png"
& $ffmpeg -y -nostdin -v error -f lavfi -i testsrc2=s=1280x720:r=25:d=60 -c:v mpeg4 -q:v 5 "$S\v.avi"
function There { (Get-ChildItem $box -Force | sort Name | % Name) -join ', ' }
function Must($what, $ok, $more) { Check $ok $what "$more" }
Copy-Item "$S\v.avi" $box; foreach ($k in 1..60) { Copy-Item "$S\p1.png" "$box\p$k.png" }
$hashes = Get-ChildItem $box | Get-FileHash | % Hash
$start = There
Test-App 15 {
    Start-Copy "`"$box`""
    # listed yet? its menu is empty until then
    for ($i = 0; $i -lt 60; $i++) { Send "--selected `"$S\sel0.txt`""; Send "--viewer select p1.png"; Send "--selected `"$S\sel0.txt`""; Start-Sleep -m 300; if ((Test-Path "$S\sel0.txt") -and (Get-Content "$S\sel0.txt" -Raw) -match 'p1') { break } }
    Must 'three pictures' ((Send "--pane-files convert `"$box\p1.png`" jpg `"$box\p2.png`" `"$box\p3.png`"" 'Test pane files convert') -match 'Converted 3 files to JPEG') (Log | select -Last 5)
    'menu: ' + (Log | sls 'Test convert menu' | select -Last 1).Line
    Start-Sleep 1; $out = "$S\selected.txt"; Send "--selected `"$out`""; $sel = @(Get-Content $out -Encoding UTF8 | ? { $_ } | Split-Path -Leaf | sort); Must 'the new files are selected' (($sel -join ' ') -eq 'p1.jpg p2.jpg p3.jpg') ($sel -join ' ')
    $after = There
    foreach ($round in 1, 2) {
        $u = Send '--undo' 'Test undo:'; Must "undo $round" ((There) -eq $start) "$u $(There)"
        $q = Send '--redo' 'Test redo:'; Must "redo $round" ((There) -eq $after) "$q $(There)"
    }
    [void](Send '--undo' 'Test undo:')
    # Cancel in the progress window
    $n = @(Log | sls 'Test pane files convert' -SimpleMatch).Count
    Send ("--pane-files convert `"$box\p1.png`" webp " + ((2..60 | % { "`"$box\p$_.png`"" }) -join ' ')); for ($i = 0; $i -lt 200 -and !(Get-ChildItem $box -Filter *.webp); $i++) { Start-Sleep -m 100 }; Send ('--snap "File work" "' + "$S\job.png" + '"'); Send '--click JobCancel'
    for ($i = 0; $i -lt 100 -and @(Log | sls 'Test pane files convert' -SimpleMatch).Count -eq $n; $i++) { Start-Sleep -m 100 }; Start-Sleep 1
    $made = @(Get-ChildItem $box -Filter *.webp).Count; (Log | sls 'Converting 60' | select -Last 1).Line | % { $_.Substring(0, [Math]::Min(200, $_.Length)) }
    Must "cancelled: $made made, no temporary files" ($made -gt 0 -and $made -lt 60 -and !(Get-ChildItem $box -Filter *.fhpart -Force)) (There)
    [void](Send '--undo' 'Test undo:'); Must 'undo of what was made by then' ((There) -eq $start) (There)
    # paused: FFmpeg stands still, then goes on
    $n = @(Log | sls 'Test pane files convert' -SimpleMatch).Count
    Send "--pane-files convert `"$box\v.avi`" mp4"; Start-Sleep -m 1000; Send '--click JobPause'; Start-Sleep -m 700
    $size = { $f = [IO.File]::Open((Get-ChildItem $box -Filter *.fhpart -Force).FullName, 'Open', 'Read', 'ReadWrite,Delete'); $f.Length; $f.Dispose() }; $a = & $size; Start-Sleep 2; $b = & $size; Send '--click JobPause'
    for ($i = 0; $i -lt 200 -and @(Log | sls 'Test pane files convert' -SimpleMatch).Count -eq $n; $i++) { Start-Sleep -m 100 }
    Must "paused at $a, still $b, then finished" ($a -eq $b -and (Test-Path "$box\v.mp4")) (Log | select -Last 4)
    [void](Send '--undo' 'Test undo:')
    # another file chosen meanwhile keeps the list; a made file changed since isn't undone
    $n = @(Log | sls 'Test pane files convert' -SimpleMatch).Count
    Send "--pane-files convert `"$box\v.avi`" mp4"; Start-Sleep -m 800; Send '--viewer select p5.png'
    for ($i = 0; $i -lt 200 -and @(Log | sls 'Test pane files convert' -SimpleMatch).Count -eq $n; $i++) { Start-Sleep -m 100 }; Start-Sleep 1
    Send "--selected `"$out`""; Must 'the list keeps what was chosen meanwhile' ((Get-Content $out -Raw) -match 'p5\.png' -and (Test-Path "$box\v.mp4")) (Get-Content $out -Raw)
    [IO.File]::AppendAllText("$box\v.mp4", 'x'); $u = Send '--undo' 'Test undo:'; Must 'undo leaves a made file that was changed' (Test-Path "$box\v.mp4") $u; Remove-Item "$box\v.mp4"; Start-Sleep 1
    # FileHub told to close in the middle of a video: it finishes that first, as with every file job
    Send "--pane-files convert `"$box\v.avi`" mp4"; Start-Sleep -m 2500; $temp = @(Get-ChildItem $box -Filter *.fhpart -Force).Count; Send '--exit'
    Must 'closed' ($script:app.WaitForExit(20000)) ''
    Must "in the middle of a video ($temp temporary file then): the whole video is there, nothing else" ($temp -eq 1 -and (There) -eq "$start, v.mp4") (There)
    Must 'no record of a cut-off job' (!(Get-ChildItem "$D\filework" -ea 0)) ''
    Must 'originals as they were' (!(Compare-Object $hashes (Get-ChildItem $box -Exclude v.mp4 | Get-FileHash | % Hash))) ''
    Log | sls 'ERROR|WARN' | select -Last 6 | % { $_.Line.Substring(0, [Math]::Min(250, $_.Line.Length)) }
}
