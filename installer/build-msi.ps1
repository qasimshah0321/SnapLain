# Builds installer\Output\SnapLain-<version>-x64.msi: publishes SnapLain self-contained for x64 (so the .NET 10
# runtime is inside the MSI and the PC needs nothing installed first) and packs it with WiX Toolset 5, which
# dotnet restores from NuGet on the first build.
#   powershell -ExecutionPolicy Bypass -File installer\build-msi.ps1
# The MSI installs for all users (it asks for administrator approval) into Program Files\SnapLain.
$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\SnapLain\SnapLain.csproj'
$msiDir = Join-Path $PSScriptRoot 'msi'
$publishDir = Join-Path $msiDir 'publish'
$outputDir = Join-Path $PSScriptRoot 'Output'

$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }

$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
Write-Host "SnapLain $version (MSI)"

if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
& $dotnet publish $project -c Release -r win-x64 --self-contained true -p:DebugType=none -p:SatelliteResourceLanguages=en -o $publishDir
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

# Tells the app it was installed from the MSI, so it leaves updates to a newer MSI instead of offering the GitHub
# setup (UpdateService.MsiMarkerFile).
Set-Content (Join-Path $publishDir 'InstalledByMsi.txt') 'SnapLain was installed from the MSI. Install a newer SnapLain MSI to update it.' -Encoding ASCII

# The wizard's license page wants RTF; make it from LICENSE.
$license = (Get-Content (Join-Path $root 'LICENSE') -Raw) -replace '\\', '\\' -replace '\{', '\{' -replace '\}', '\}'
$license = ($license.Trim() -split "\r?\n") -join "\par`r`n"
$rtf = "{\rtf1\ansi\deff0{\fonttbl{\f0 Segoe UI;}}\f0\fs18`r`n$license\par`r`n}"
[IO.File]::WriteAllText((Join-Path $msiDir 'License.rtf'), $rtf, [Text.Encoding]::ASCII)

& $dotnet build (Join-Path $msiDir 'SnapLain.Msi.wixproj') -c Release "-p:Version=$version" "-p:AppDir=$publishDir"
if ($LASTEXITCODE -ne 0) { throw 'WiX build failed' }

New-Item -ItemType Directory -Force $outputDir | Out-Null
$msi = Join-Path $outputDir "SnapLain-$version-x64.msi"
Copy-Item (Join-Path $msiDir 'bin\x64\Release\SnapLain.msi') $msi -Force
Get-Item $msi
