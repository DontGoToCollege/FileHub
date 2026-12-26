# Files other programs keep writing are read again only now and then, their last words are still found, and a file saved once is found at once.
# The 5 minutes between two reads are 2 seconds here (FILEHUB_REREAD); the copy's temporary folder is one inside the test's own.
. "$PSScriptRoot\lib.ps1" -Name reread
Clear-Test
New-Data @{ Index = @{ ContentIndexing = $true; MetadataIndexing = $false; ThumbnailCaching = $false; PictureText = $false } }
$many = "$T\many"; $temp = "$T\temp"; [void][IO.Directory]::CreateDirectory($many); [void][IO.Directory]::CreateDirectory($temp)
1..1000 | ForEach-Object { [IO.File]::WriteAllText("$many\note$_.txt", "manyword number $_ " + ('some words to store here ' * 40)) }
function Found([string]$Word) { [int]((Send "--find $Word" -Log "Test find '$Word'") -replace '.*?: (\d+) files.*', '$1') }
function Reads([string]$File) { @(Log | Select-String "Changed files, .*read: .*$File").Count }
function Seconds([scriptblock]$Ready, [string]$What, [double]$Max) { $sw = [Diagnostics.Stopwatch]::StartNew(); [void](Wait-Until $Ready $What $Max -Try); [Math]::Round($sw.Elapsed.TotalSeconds, 1) }
Test-App 7 {
  $was = $env:TEMP, $env:TMP; $env:FILEHUB_REREAD = 2; $env:TEMP = $env:TMP = $temp
  try { Start-Copy } finally { $env:TEMP, $env:TMP = $was; $env:FILEHUB_REREAD = $null }
  Check (Wait-Until { (Found 'manyword') -eq 1000 } 'the first pass' 60 -Try) '1,000 files are read at the start'

  [IO.File]::WriteAllText("$T\once.txt", 'savedonce')
  $took = Seconds { Reads 'once\.txt' } 'once.txt' 30
  Check ($took -lt 15 -and (Found 'savedonce') -eq 1) 'a file saved once is found within seconds' "$took s"; "  after $took s"

  # 12 s of a program's log: a line every 100 ms, and the last words at the end
  $sw = [Diagnostics.Stopwatch]::StartNew(); $lines = 0
  while ($sw.Elapsed.TotalSeconds -lt 12) { [IO.File]::AppendAllText("$T\busy.log", "line $lines`r`n"); $lines++; Start-Sleep -Milliseconds 100 }
  $busy = Reads 'busy\.log'; [IO.File]::AppendAllText("$T\busy.log", "lastwords`r`n")
  Check ($busy -ge 1 -and $busy -le 5) 'a busy file is read far fewer times than it changes' "$busy reads"; "  $lines changes, $busy reads"
  $took = Seconds { (Found 'lastwords') -eq 1 } 'the last words' 40
  Check ((Found 'lastwords') -eq 1) 'its last words are found once it stops' "not in $took s"; "  after $took s"

  [IO.File]::WriteAllText("$temp\scratch.txt", 'fromtemp'); [IO.File]::WriteAllText("$temp\brief.txt", 'brieftemp'); [IO.File]::WriteAllText("$T\after.txt", 'aftertemp')
  [void](Wait-Until { Reads 'after\.txt' } 'after.txt' 30 -Try); [IO.File]::Delete("$temp\brief.txt")
  Check (!(Reads '(scratch|brief)\.txt.*after\.txt')) 'a temporary file waits for the others'
  Check (Wait-Until { Reads 'scratch\.txt' } 'scratch.txt' 30 -Try) 'and is read once it is quiet'

  Get-ChildItem $many | ForEach-Object { [IO.File]::Delete($_.FullName) }
  $took = Seconds { (Found 'manyword') -eq 0 } 'the 1,000 gone' 60
  Check ($took -lt 20) 'deleting 1,000 files takes them out of the content search quickly' "$took s"; "  after $took s"; Show-Log 'Slow changed-files|UI thread busy' 12
  "REREAD: $($script:failed.Count) bad"
}
