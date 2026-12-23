. C:\Test\guest.ps1
$bad = 0
function Say($name, $ok, $more) { if (!$ok) { $script:bad++ }; "{0} {1}: {2}" -f $(if ($ok) { 'ok  ' } else { 'FAIL' }), $name, $more }
function InBin { $n = 0; foreach ($i in Get-ChildItem 'C:\$Recycle.Bin' -Recurse -Force -File -Filter '$I*') { $r = Join-Path $i.DirectoryName ('$R' + $i.Name.Substring(2)); if (Test-Path -LiteralPath $r) { $n += @(Get-ChildItem -LiteralPath $r -Recurse -Force -File).Count } }; $n }
# a program sits in a subfolder (its current folder), as a terminal would
Clear-All; New-Tree C:\Test\src 24 1; $want = Hashes 'C:\Test\src'
$sit = Start-Process ping.exe '-n 60 127.0.0.1' -WorkingDirectory 'C:\Test\src\b\deep one' -WindowStyle Hidden -PassThru; Start-Sleep 1
$code = Run @('--filework', 'move', "$other\dst", 'skip', 'C:\Test\src'); $rep = Report; $sit.Kill(); $sit.WaitForExit()
Say 'a program sits in a subfolder' ((InBin) -eq 29 -and (Lost $want @('C:\Test\src', "$other\dst")) -eq 0 -and $rep -match 'for good 0') "exit $code, files in the bin $(InBin) of 29 | $((($rep -split "`r`n")[1,3,4]) -join ' | ')"
# a folder watcher, as an open FileHub tab has
Clear-All; New-Tree C:\Test\src 24 1; $want = Hashes 'C:\Test\src'; $w = New-Object IO.FileSystemWatcher 'C:\Test\src\b'; $w.EnableRaisingEvents = $true
$code = Run @('--filework', 'move', "$other\dst", 'skip', 'C:\Test\src'); $w.Dispose(); $rep = Report
Say 'a tab is open on a subfolder' ((InBin) -eq 29 -and $rep -match 'for good 0') "exit $code, files in the bin $(InBin) of 29, folder left: $(Test-Path C:\Test\src)"
# names ending in a space or a dot, among others
Clear-All; [void][IO.Directory]::CreateDirectory('C:\Test\src'); foreach ($n in 'notes.txt ', 'dot.', 'plain.txt') { cmd /c "echo $($n.Length) > `"\\?\C:\Test\src\$n`"" }
$code = Run @('--filework', 'move', "$other\dst", 'skip', 'C:\Test\src\notes.txt ', 'C:\Test\src\dot.', 'C:\Test\src\plain.txt'); $rep = Report
Say 'names ending in a space or dot' ($rep -match 'for good 0' -and (InBin) -eq 3 -and @([IO.Directory]::GetFileSystemEntries("$other\dst")).Count -eq 3) "exit $code, in the bin $(InBin) of 3 | $(($rep -split "`r`n")[1])"
# straight into a drive's root, copy and move
Clear-All; Remove-Item "$other\rootcopy", "$other\rootmove" -Recurse -Force -ErrorAction SilentlyContinue
[void][IO.Directory]::CreateDirectory('C:\Test\src\rootcopy'); [IO.File]::WriteAllText('C:\Test\src\rootcopy\a.txt', 'a'); [void][IO.Directory]::CreateDirectory('C:\Test\src\rootmove'); [IO.File]::WriteAllText('C:\Test\src\rootmove\a.txt', 'a')
$c1 = Run @('--filework', 'copy', "$other", 'skip', 'C:\Test\src\rootcopy'); $c2 = Run @('--filework', 'move', "$other", 'skip', 'C:\Test\src\rootmove')
Say 'into the root of a drive' ($c1 -eq 0 -and $c2 -eq 0 -and (Test-Path "$other\rootcopy\a.txt") -and (Test-Path "$other\rootmove\a.txt") -and !(Test-Path C:\Test\src\rootmove)) "exit $c1 and $c2"
Remove-Item "$other\rootcopy", "$other\rootmove" -Recurse -Force -ErrorAction SilentlyContinue
"HELD: $bad bad"
