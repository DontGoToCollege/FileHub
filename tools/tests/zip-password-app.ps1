# Archives with passwords in the running app (background test mode): made, opened with a wrong and the right password, cancelled, refused edits,
# and no question from background work. 7-Zip's command lines are watched and FileHub's data searched: the password may be in neither.
param([string]$Library = "$PSScriptRoot\..\..\FileHub-Library")
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\lib.ps1" -Name zippassword -Library (Resolve-Path -LiteralPath $Library).ProviderPath   # (a path that leads nowhere would make the copy download its tools)
Clear-Test
New-Data @{ Index = @{ ContentIndexing = $true }; Explorer = @{ OpenZipAsFolder = $true } }
$e = [string][char]0xE9
$pw = @{ '.zip' = 'pw "Quoted7" x%TEMP%'; '.7z' = "g$e h`"Quoted7 " + [char]0x2603 }
[void][IO.Directory]::CreateDirectory("$T\in\sub $e")
[IO.File]::WriteAllText("$T\in\a.txt", 'text a'); [IO.File]::WriteAllText("$T\in\sub $e\b $e.txt", 'text b'); [IO.File]::WriteAllText("$T\new.txt", 'new')
$noise = New-Object byte[] 60MB; (New-Object Random 4).NextBytes($noise); [IO.File]::WriteAllBytes("$T\in\big.bin", $noise)
function Tree([string]$dir) { (Get-ChildItem -LiteralPath $dir -Recurse -File | Sort-Object FullName | ForEach-Object { $_.FullName.Substring($dir.Length) + ' ' + (Get-FileHash -LiteralPath $_.FullName).Hash }) -join "`n" }
$want = Tree "$T\in"
function Count([string]$what) { @(Log | Select-String $what -SimpleMatch).Count }
# sends something that opens the question, and goes on when it's there
function Ask([string]$do) { $n = Count 'Test password question:'; if ($do) { Send $do -NoWait }; if (!(Wait-Until { (Count 'Test password question:') -gt $n } 'it' 20 -Try)) { Show-Log 'Test |xtract|click|Launched' 14 | Out-Host; throw "no question after: $do" } }
function Answer([string]$text, [string]$press = 'ZipPasswordOk') { Send '--click Password:ZipPasswordShow'; Send "--set-text Password:ZipPasswordShown `"$($text.Replace('"', '\"'))`""; Send '--click Password:ZipPasswordShow'; Send "--click Password:$press" -NoWait }   # shown, typed, hidden again: read from the hidden box
function Taken([scriptblock]$do) { $n = Count 'Test taken out:'; . $do; Wait-Until { (Count 'Test taken out:') -gt $n } 'the file taken out'; $l = "$(Show-Log 'Test taken out:' 1)" -replace '^.*Test taken out: ', ''; if ($l -match '^(.*\\FileHub-zip\\[^\\]+)\\') { $made = $Matches[1]; [IO.File]::ReadAllText($l); [IO.Directory]::Delete($made, $true) } }

# every run of 7-Zip while this goes on, with its command line (looked at, never started here)
$watch = Start-Job { $seen = @{}; while ($true) { Get-CimInstance Win32_Process -Filter "Name LIKE '7z%'" | ForEach-Object { if (!$seen[$_.ProcessId]) { $seen[$_.ProcessId] = 1; "$($_.CommandLine)" } }; Start-Sleep -Milliseconds 20 } }

Test-App 21 {
  Start-Copy
  Send "`"$T`""
  # made: the two differ, a letter a .zip can't have, then right
  foreach ($ext in '.zip', '.7z') {
    $n = Count 'Test password question:'; $r = Count 'Test password refused:'
    Send "--pane-files lock `"$T\made`" `"$T\in`"" -NoWait
    Wait-Until { (Count 'Test password question:') -gt $n } 'the question for a new archive'
    Send '--click Compress:ZipPasswordShow'
    if ($ext -eq '.7z') { Send '--click Compress:ZipPasswordSeven' }
    $good = $pw[$ext].Replace('"', '\"')
    foreach ($two in @($good, 'other'), $(if ($ext -eq '.zip') { , @($e, $e) }), @($good, $good)) { if ($two) {
      Send "--set-text Compress:ZipPasswordShown `"$($two[0])`""; Send "--set-text Compress:ZipPasswordAgainShown `"$($two[1])`""; Send '--click Compress:ZipPasswordOk' -NoWait } }
    [void](Wait-Until { Test-Path "$T\made$ext" } "made$ext" 60 -Try)
    Check ((Test-Path "$T\made$ext") -and (Count 'Test password refused:') - $r -eq $(if ($ext -eq '.zip') { 2 } else { 1 })) "made$ext, after two that differ$(if ($ext -eq '.zip') { ' and one with an accent' })" (Show-Log 'refused|wasn' 4)
  }
  $env:FILEHUB_TEST_PASSWORD = $pw['.zip']; $p = Start-Process $Exe -ArgumentList '--test', '--zip', 'extract', "`"$T\made.zip`"", "`"$S\typed`"" -Wait -PassThru; $env:FILEHUB_TEST_PASSWORD = $null
  Check ($p.ExitCode -eq 0) 'made with the very password that was typed (and shown)'
  Check (!(Get-ChildItem $T -Force -Recurse -Filter *.fhpart*)) 'nothing half made is left'
  # stepping over them in the quick preview, and indexing them, asks nothing
  $n = Count 'Test password question:'
  Send '--viewer select made.zip'; Send '--viewer key Space list'
  foreach ($f in 'made.7z', 'made.zip', 'made.7z') { Send "--viewer select $f" }
  Send "--viewer-state `"$S\state.json`""; Wait-Until { Test-Path "$S\state.json" } 'the viewer state'
  $card = (Get-Content "$S\state.json" -Raw | ConvertFrom-Json).quickPreview.cards[0]
  Check ($card.note -match 'password' -and $card.viewButton) 'the quick preview says so, with a button' ($card | ConvertTo-Json -Depth 3 -Compress)
  Check ((Count 'Test password question:') -eq $n) 'and asks nothing by itself'
  Send '--viewer key Esc list'

  # .zip: cancelled, wrong, right, then remembered
  Send "--address `"$T\made.zip\in`""
  $temp = "$env:TEMP\FileHub-zip"; $had = @(Get-ChildItem $temp -ErrorAction SilentlyContinue).Count
  Check (!(Taken { Ask "--pane-files take `"$T\made.zip\in\a.txt`""; Answer '' 'ZipPasswordCancel' })) 'cancelled: nothing came out'
  Check (@(Get-ChildItem $temp -ErrorAction SilentlyContinue).Count -eq $had) 'and nothing is left in the temporary folder'
  $n = Count ', again'
  Check (([string](Taken { Ask "--pane-files take `"$T\made.zip\in\a.txt`""; Ask "--click Password:ZipPasswordShow --set-text Password:ZipPasswordShown wrong --click Password:ZipPasswordOk"; Answer $pw['.zip'] })) -eq 'text a') 'a wrong password, then the right one'
  Check ((Count ', again') -eq $n + 1) 'the wrong one was said to be wrong'
  $n = Count 'Test password question:'
  Check (([string](Taken { Send "--pane-files take `"$T\made.zip\in\a.txt`"" -NoWait })) -eq 'text a' -and (Count 'Test password question:') -eq $n) 'the next file comes without a question'
  # changing it from inside
  $hash = (Get-FileHash "$T\made.zip").Hash
  foreach ($do in "copy `"$T\made.zip\in`" `"$T\new.txt`"", "rename `"$T\made.zip\in\a.txt`" c.txt", "delete `"$T\made.zip\in\a.txt`"") {
    $n = Count "it's protected with a password, so it can't be changed"
    Send "--pane-files $do"
    [void](Wait-Until { (Count "it's protected with a password, so it can't be changed") -gt $n } 'the refusal' 15 -Try)
    Check ((Count "it's protected with a password, so it can't be changed") -gt $n -and (Get-FileHash "$T\made.zip").Hash -eq $hash) "refused: $($do.Split(' ')[0])"
  }
  # Extract to, in an archive FileHub doesn't know the password of
  Copy-Item "$T\made.zip" "$T\again.zip"
  Send "--address `"$T\again.zip\in`""
  Ask '--pane-command zipextract'; Answer '' 'ZipPasswordCancel'
  Check (!(Test-Path "$T\again")) 'Extract to, cancelled: no folder'
  Ask '--pane-command zipextract'; Answer $pw['.zip']
  [void](Wait-Until { try { (Test-Path "$T\again") -and !(Get-ChildItem "$T\again" -Recurse -Filter *.fhpart) -and (Tree "$T\again") -eq $want } catch { $false } } 'the files' 60 -Try)
  Check ((Tree "$T\again") -eq $want) 'Extract to: every file is right' (Show-Log 'Unzip|xtract' 5)

  # .7z: asks when it's opened; Cancel goes back
  Send "--address `"$T`""
  Ask "--address `"$T\made.7z\in`""; Answer '' 'ZipPasswordCancel'
  [void](Wait-Until { Remove-Item "$S\state.json" -ErrorAction SilentlyContinue; Send "--viewer-state `"$S\state.json`""; (Get-Content "$S\state.json" -Raw | ConvertFrom-Json).windows[0].tabs -match '\*t($| )' } 'back in the folder' 10 -Try)
  Check ((Get-Content "$S\state.json" -Raw | ConvertFrom-Json).windows[0].tabs -match '\*t($| )') '.7z: Cancel goes back to the folder'
  Ask "--address `"$T\made.7z\in`""
  Ask '--click Password:ZipPasswordShow --set-text Password:ZipPasswordShown wrong --click Password:ZipPasswordOk'; Answer $pw['.7z']
  $l = "Slow folder load"; [void](Wait-Until { "$(Show-Log $l 1)" -match 'made\.7z' } 'its list' 20 -Try)
  Check (([string](Taken { Send "--pane-files take `"$T\made.7z\in\a.txt`"" -NoWait })) -eq 'text a') '.7z: opened, and its files come without another question'

  # nowhere to be found (the lines that repeat this script's own commands don't count)
  Stop-Copy
  $lines = @(Receive-Job $watch); Stop-Job $watch
  Check ($lines.Count -gt 3 -and !($lines -match 'Quoted7')) "not on 7-Zip's command line ($($lines.Count) seen)"
  $in = @(Log | Where-Object { $_ -match 'Quoted7' -and $_ -notmatch 'Launched by another program' })
  Check (!$in) 'not in the log' $in[0]
  $files = @(Get-ChildItem $D -Recurse -File | Where-Object { $_.Extension -ne '.log' } | Where-Object { $b = [IO.File]::ReadAllBytes($_.FullName); $l1 = [Text.Encoding]::GetEncoding(28591); $x = $l1.GetString($b); $x.Contains('Quoted7') -or $x.Contains($l1.GetString([Text.Encoding]::Unicode.GetBytes('Quoted7'))) })
  Check (!$files) 'not in settings, index or any other file of FileHub''s' ($files.Name -join ', ')
}
'ZIP PASSWORD: 0 bad'
