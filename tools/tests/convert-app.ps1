# "Convert to" in the running app, in background test mode: the menu's entries, what's selected afterwards, undo and redo, Cancel and Pause in the progress window, telling FileHub to close in mid-conversion.
# convert-app.ps1 <repo> <FileHub-Library> <empty work folder>, which holds a big p1.png and a minute-long v.avi made with FFmpeg   (made files that Undo binned: the caller removes them from the Recycle Bin by their own record)
param($repo, $library, $work)
$ErrorActionPreference = 'Stop'
$exe = "$repo\src\FileHub\bin\Debug\net10.0-windows\win-x64\FileHub.exe"
$data = "$work\data-app"; $box = "$work\box"
foreach ($d in $data, $box) { if (Test-Path $d) { Remove-Item -Recurse -Force $d }; [void](New-Item -ItemType Directory $d) }
$env:FILEHUB_INSTANCE = 'convert-app'; $env:FILEHUB_DATA = $data; $env:FILEHUB_LIBRARY = $library
@{ Index = @{ IndexAllFixedDrives = $false; Roots = @($box) }; ContentIndexing = @{ Enabled = $false }; General = @{ HubHotkey = '' }; StartMenu = @{ ReplaceWinKey = $false; ReplaceWinE = $false } } | ConvertTo-Json -Depth 5 | Out-File "$data\settings.json" -Encoding ascii
function Log { $f = Get-ChildItem "$data\logs" -Filter *.log -ea 0 | sort LastWriteTime | select -Last 1; if (!$f) { return @() }; $s = [IO.File]::Open($f.FullName, 'Open', 'Read', 'ReadWrite'); $r = New-Object IO.StreamReader $s; $t = $r.ReadToEnd(); $r.Dispose(); $t -split "`r?`n" }
function Send([string]$a) { Start-Process $exe "--test $a" -Wait -WindowStyle Hidden }
function Drive([string]$a, [string]$wait) { $n = @(Log | sls $wait -SimpleMatch).Count; Send $a; for ($i = 0; $i -lt 300; $i++) { $m = @(Log | sls $wait -SimpleMatch); if ($m.Count -gt $n) { return ($m[-1].Line -replace '^.*?(?=Test )', '') }; Start-Sleep -m 100 }; "TIMEOUT $a" }
function There { (Get-ChildItem $box -Force | sort Name | % Name) -join ', ' }
function Must($what, $ok, $more) { if ($ok) { "ok   $what" } else { "BAD  $what   $more" } }
Copy-Item "$work\v.avi" $box; foreach ($k in 1..60) { Copy-Item "$work\p1.png" "$box\p$k.png" }
$hashes = Get-ChildItem $box | Get-FileHash | % Hash
$start = There
$p = Start-Process $exe "--test `"$box`"" -PassThru
for ($i = 0; $i -lt 150 -and !(Log | sls 'Settings|Started|FileHub' -Quiet); $i++) { Start-Sleep -m 200 }; Start-Sleep 4
try {
    # listed yet? its menu is empty until then
    for ($i = 0; $i -lt 60; $i++) { Send "--selected `"$work\sel0.txt`""; Send "--viewer select p1.png"; Send "--selected `"$work\sel0.txt`""; Start-Sleep -m 300; if ((Test-Path "$work\sel0.txt") -and (Get-Content "$work\sel0.txt" -Raw) -match 'p1') { break } }
    Must 'three pictures' ((Drive "--pane-files convert `"$box\p1.png`" jpg `"$box\p2.png`" `"$box\p3.png`"" 'Test pane files convert') -match 'Converted 3 files to JPEG') (Log | select -Last 5)
    'menu: ' + (Log | sls 'Test convert menu' | select -Last 1).Line
    Start-Sleep 1; $out = "$work\selected.txt"; Send "--selected `"$out`""; $sel = @(Get-Content $out -Encoding UTF8 | ? { $_ } | Split-Path -Leaf | sort); Must 'the new files are selected' (($sel -join ' ') -eq 'p1.jpg p2.jpg p3.jpg') ($sel -join ' ')
    $after = There
    foreach ($round in 1, 2) {
        $u = Drive '--undo' 'Test undo:'; Must "undo $round" ((There) -eq $start) "$u $(There)"
        $q = Drive '--redo' 'Test redo:'; Must "redo $round" ((There) -eq $after) "$q $(There)"
    }
    [void](Drive '--undo' 'Test undo:')
    # Cancel in the progress window
    $n = @(Log | sls 'Test pane files convert' -SimpleMatch).Count
    Send ("--pane-files convert `"$box\p1.png`" webp " + ((2..60 | % { "`"$box\p$_.png`"" }) -join ' ')); for ($i = 0; $i -lt 200 -and !(Get-ChildItem $box -Filter *.webp); $i++) { Start-Sleep -m 100 }; Send ('--snap "File work" "' + "$work\job.png" + '"'); Send '--click JobCancel'
    for ($i = 0; $i -lt 100 -and @(Log | sls 'Test pane files convert' -SimpleMatch).Count -eq $n; $i++) { Start-Sleep -m 100 }; Start-Sleep 1
    $made = @(Get-ChildItem $box -Filter *.webp).Count; (Log | sls 'Converting 60' | select -Last 1).Line | % { $_.Substring(0, [Math]::Min(200, $_.Length)) }
    Must "cancelled: $made made, no temporary files" ($made -gt 0 -and $made -lt 60 -and !(Get-ChildItem $box -Filter *.fhpart -Force)) (There)
    [void](Drive '--undo' 'Test undo:'); Must 'undo of what was made by then' ((There) -eq $start) (There)
    # paused: FFmpeg stands still, then goes on
    $n = @(Log | sls 'Test pane files convert' -SimpleMatch).Count
    Send "--pane-files convert `"$box\v.avi`" mp4"; Start-Sleep -m 1000; Send '--click JobPause'; Start-Sleep -m 700
    $size = { $f = [IO.File]::Open((Get-ChildItem $box -Filter *.fhpart -Force).FullName, 'Open', 'Read', 'ReadWrite,Delete'); $f.Length; $f.Dispose() }; $a = & $size; Start-Sleep 2; $b = & $size; Send '--click JobPause'
    for ($i = 0; $i -lt 200 -and @(Log | sls 'Test pane files convert' -SimpleMatch).Count -eq $n; $i++) { Start-Sleep -m 100 }
    Must "paused at $a, still $b, then finished" ($a -eq $b -and (Test-Path "$box\v.mp4")) (Log | select -Last 4)
    [void](Drive '--undo' 'Test undo:')
    # another file chosen meanwhile keeps the list; a made file changed since isn't undone
    $n = @(Log | sls 'Test pane files convert' -SimpleMatch).Count
    Send "--pane-files convert `"$box\v.avi`" mp4"; Start-Sleep -m 800; Send '--viewer select p5.png'
    for ($i = 0; $i -lt 200 -and @(Log | sls 'Test pane files convert' -SimpleMatch).Count -eq $n; $i++) { Start-Sleep -m 100 }; Start-Sleep 1
    Send "--selected `"$out`""; Must 'the list keeps what was chosen meanwhile' ((Get-Content $out -Raw) -match 'p5\.png' -and (Test-Path "$box\v.mp4")) (Get-Content $out -Raw)
    [IO.File]::AppendAllText("$box\v.mp4", 'x'); $u = Drive '--undo' 'Test undo:'; Must 'undo leaves a made file that was changed' (Test-Path "$box\v.mp4") $u; Remove-Item "$box\v.mp4"; Start-Sleep 1
    # FileHub told to close in the middle of a video: it finishes that first, as with every file job
    Send "--pane-files convert `"$box\v.avi`" mp4"; Start-Sleep -m 2500; $temp = @(Get-ChildItem $box -Filter *.fhpart -Force).Count; Send '--exit'
    Must 'closed' ($p.WaitForExit(20000)) ''
    Must "in the middle of a video ($temp temporary file then): the whole video is there, nothing else" ($temp -eq 1 -and (There) -eq "$start, v.mp4") (There)
    Must 'no record of a cut-off job' (!(Get-ChildItem "$data\filework" -ea 0)) ''
    Must 'originals as they were' (!(Compare-Object $hashes (Get-ChildItem $box -Exclude v.mp4 | Get-FileHash | % Hash))) ''
    Log | sls 'ERROR|WARN' | select -Last 6 | % { $_.Line.Substring(0, [Math]::Min(250, $_.Line.Length)) }
} finally { if (!$p.HasExited) { Send '--exit'; if (!$p.WaitForExit(15000)) { "still running, stopping $($p.Id)"; $p.Kill() } } }
