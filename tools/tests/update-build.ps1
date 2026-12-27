# A FileHub.exe of this source under another version number, for the update tests (here and on the test PC). Kept in dist\update-test (git ignores
# it) and made again when the source is newer (a folder's date counts too, for a deleted file): that takes minutes, and several scripts use them.
#   $exe = Get-Build 900.0.1 '-p:SelfContained=false' <throwaway folder>
function Get-Build([string]$Version, [string[]]$How, [string]$Work) {
  $root = (Resolve-Path "$PSScriptRoot\..\..").ProviderPath; $kept = "$root\dist\update-test\$Version.exe"
  $one = New-Object Threading.Mutex $false, 'Local\FileHubUpdateBuilds'; try { [void]$one.WaitOne() } catch [Threading.AbandonedMutexException] { }
  try {
    $source = Get-ChildItem "$root\src" -Recurse | Where-Object FullName -notmatch '\\(bin|obj)(\\|$)' | Sort-Object LastWriteTimeUtc | Select-Object -Last 1
    $at = [DateTime]::UtcNow; $file = Get-Item $kept -ErrorAction SilentlyContinue
    if (!$file -or $file.LastWriteTimeUtc -lt $source.LastWriteTimeUtc) {
      & "$env:ProgramFiles\dotnet\dotnet.exe" publish "$root\src\FileHub\FileHub.csproj" -c Release -r win-x64 -p:PublishSingleFile=true @How "-p:Version=$Version" --artifacts-path "$Work\b" -o "$Work\out" -v q -nologo | Out-Null
      if ($LASTEXITCODE) { throw "the build of $Version failed" }
      [void][IO.Directory]::CreateDirectory((Split-Path $kept)); Copy-Item "$Work\out\FileHub.exe" $kept; [IO.File]::SetLastWriteTimeUtc($kept, $at)   # as old as its source: a change made while building counts
    }
  } finally { $one.ReleaseMutex() }
  $kept
}
