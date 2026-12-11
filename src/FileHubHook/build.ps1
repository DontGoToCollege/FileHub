# Builds FileHubHook.dll (x64; from Springboard's SpringboardHook) with the MSVC Build Tools. FileHub.csproj runs this before every build
# and embeds the result, so `dotnet build` and publish.ps1 both pick it up.
param([string]$Version = "dev")

$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw "MSVC x64 Build Tools not found (install Visual Studio Build Tools with the C++ workload)." }

New-Item -ItemType Directory -Force "$here\bin", "$here\obj" | Out-Null
# /MT: static CRT, so nothing extra has to be found inside Explorer.
$cl = "cl /nologo /LD /O1 /MT /W3 /GS /Gy /DUNICODE /D_UNICODE /DWIN32_LEAN_AND_MEAN /DFH_VERSION=\`"$Version\`" " +
      "FileHubHook.cpp detours\detours.cpp detours\modules.cpp detours\disasm.cpp " +
      "/Fo:obj\ /Fe:bin\FileHubHook.dll /link /OPT:REF advapi32.lib"
Push-Location $here
try {
    cmd /c "call `"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul 2>nul && $cl" | Where-Object { $_ -match "error|warning" -and $_ -notmatch "^Creating library" }
    if ($LASTEXITCODE -ne 0) { throw "FileHubHook build failed." }
} finally { Pop-Location }
