<#
.SYNOPSIS
    Builds the installer: artifacts\installer\LeopardBar-Setup-<version>.exe

.DESCRIPTION
    Publishes both programs with NativeAOT into artifacts\publish and packs them with Inno Setup.
    Needs the .NET 9 SDK, the Visual Studio C++ build tools and Inno Setup 6.4 or newer.

.PARAMETER Install
    Also run the installer, without its pages. It closes a running copy and starts the new one.
#>
[CmdletBinding()]
param([switch]$Install)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$publish = Join-Path $repo 'artifacts\publish'

# NativeAOT finds the linker through vswhere, which is not on PATH by default.
$vs = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
if ((Test-Path $vs) -and $env:Path -notlike "*$vs*") { $env:Path += ";$vs" }

$iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 is missing. Get it from https://jrsoftware.org/isdl.php' }

if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
foreach ($project in 'LeopardBar.Agent', 'LeopardBar.App') {
    dotnet publish (Join-Path $repo "src\$project") -c Release -r win-x64 -o $publish --nologo
    if ($LASTEXITCODE) { throw "Publishing $project failed." }
}

& $iscc /Q (Join-Path $repo 'installer\leopardbar.iss')
if ($LASTEXITCODE) { throw 'Building the installer failed.' }
$setup = Get-ChildItem (Join-Path $repo 'artifacts\installer\LeopardBar-Setup-*.exe') | Sort-Object LastWriteTime | Select-Object -Last 1
"$($setup.FullName), $($setup.Length) bytes"

if ($Install) {
    $p = Start-Process $setup.FullName '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -PassThru -Wait
    if ($p.ExitCode) { throw "The installer ended with $($p.ExitCode)." }
    'Installed.'
}
