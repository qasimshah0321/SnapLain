# Builds installer\Output\SnapLain-Setup-<version>.exe: publishes SnapLain framework-dependent for x64
# and compiles SnapLain.iss with Inno Setup 6. Leaving the .NET runtime out keeps the installer
# about 5 MB instead of 50; setup downloads the .NET 8 Desktop Runtime when the PC lacks it.
#   powershell -ExecutionPolicy Bypass -File installer\build.ps1
# With -Store it builds SnapLain-Setup-<version>-Store.exe for a Microsoft Store MSI/EXE submission instead:
# self-contained (no .NET download, so nothing can prompt during a silent install) and installed for all users.
# Silent switches for Partner Center: /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-
param([switch]$Store)
$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\SnapLain\SnapLain.csproj'
$publishDir = Join-Path $PSScriptRoot $(if ($Store) { 'publish-store' } else { 'publish' })

$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }

$iscc = (Get-Command ISCC -ErrorAction SilentlyContinue).Source
if (-not $iscc) {
    $iscc = @(
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $iscc) { throw 'Inno Setup 6 not found. Install it with: winget install JRSoftware.InnoSetup' }

$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
Write-Host "SnapLain $version"

if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
& $dotnet publish $project -c Release -r win-x64 --self-contained $(if ($Store) { 'true' } else { 'false' }) -p:DebugType=none -p:SatelliteResourceLanguages=en -o $publishDir
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

$isccArgs = @("/DAppVersion=$version", "/DPublishDir=$publishDir")
if ($Store) {
    # Like the MSI, a Store install is updated by a newer Store setup, not the GitHub one (UpdateService.MsiMarkerFile).
    Set-Content (Join-Path $publishDir 'InstalledByMsi.txt') 'SnapLain was installed by the Microsoft Store setup. Install a newer one to update it.' -Encoding ASCII
    $isccArgs += '/DStoreBuild=1'
}
& $iscc @isccArgs (Join-Path $PSScriptRoot 'SnapLain.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compile failed' }

Get-Item (Join-Path $PSScriptRoot "Output\SnapLain-Setup-$version$(if ($Store) { '-Store' }).exe")
