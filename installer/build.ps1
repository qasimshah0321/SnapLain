# Builds installer\Output\SnapLain-Setup-<version>.exe: publishes SnapLain framework-dependent for x64
# and compiles SnapLain.iss with Inno Setup 6. Leaving the .NET runtime out keeps the installer
# about 5 MB instead of 50; setup downloads the .NET 8 Desktop Runtime when the PC lacks it.
#   powershell -ExecutionPolicy Bypass -File installer\build.ps1
# With -Store it builds SnapLain-Setup-<version>-Store.exe for a Microsoft Store MSI/EXE submission instead:
# self-contained (no .NET download, so nothing can prompt during a silent install) and installed for all users.
# Silent switches for Partner Center: /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-
#
# Code signing (optional; without it the build is unsigned, as before, and SmartScreen warns on first runs).
# Set ONE of these before building; the password is read from the environment only, never written anywhere:
#   $env:SNAPLAIN_SIGN_PFX = "C:\certs\snaplain.pfx"; $env:SNAPLAIN_SIGN_PASSWORD = "..."   (a certificate file)
#   $env:SNAPLAIN_SIGN_THUMBPRINT = "AB12..."   (a certificate in your Windows store, e.g. on a hardware token)
# SnapLain.exe and SnapLain.dll are signed before packing, then the setup itself. signtool comes with the
# Windows SDK (winget install Microsoft.WindowsSDK.10.0.26100); -NoSign skips signing even when set.
param([switch]$Store, [switch]$NoSign)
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

$signing = -not $NoSign -and ($env:SNAPLAIN_SIGN_PFX -or $env:SNAPLAIN_SIGN_THUMBPRINT)
$signtool = $null
if ($signing) {
    $signtool = (Get-Command signtool -ErrorAction SilentlyContinue).Source
    if (-not $signtool) {
        $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
            Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
    }
    if (-not $signtool) { throw 'Signing was asked for but signtool.exe was not found. Install the Windows SDK, or build with -NoSign.' }
    if ($env:SNAPLAIN_SIGN_PFX -and -not (Test-Path $env:SNAPLAIN_SIGN_PFX)) { throw "Certificate file not found: $env:SNAPLAIN_SIGN_PFX" }
}

function Invoke-Sign([string[]]$files) {
    if (-not $signing) { return }
    $signArgs = @('sign', '/fd', 'SHA256', '/tr', 'http://timestamp.digicert.com', '/td', 'SHA256', '/d', 'SnapLain')
    if ($env:SNAPLAIN_SIGN_PFX) {
        $signArgs += @('/f', $env:SNAPLAIN_SIGN_PFX)
        if ($env:SNAPLAIN_SIGN_PASSWORD) { $signArgs += @('/p', $env:SNAPLAIN_SIGN_PASSWORD) }
    } else {
        $signArgs += @('/sha1', $env:SNAPLAIN_SIGN_THUMBPRINT)
    }
    & $signtool @signArgs @files
    if ($LASTEXITCODE -ne 0) { throw "Signing failed: $($files -join ', ')" }
}

$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
Write-Host "SnapLain $version"

if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
& $dotnet publish $project -c Release -r win-x64 --self-contained $(if ($Store) { 'true' } else { 'false' }) -p:DebugType=none -p:SatelliteResourceLanguages=en -o $publishDir
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
Invoke-Sign @((Join-Path $publishDir 'SnapLain.exe'), (Join-Path $publishDir 'SnapLain.dll'))

$isccArgs = @("/DAppVersion=$version", "/DPublishDir=$publishDir")
if ($Store) {
    # Like the MSI, a Store install is updated by a newer Store setup, not the GitHub one (UpdateService.MsiMarkerFile).
    Set-Content (Join-Path $publishDir 'InstalledByMsi.txt') 'SnapLain was installed by the Microsoft Store setup. Install a newer one to update it.' -Encoding ASCII
    $isccArgs += '/DStoreBuild=1'
}
& $iscc @isccArgs (Join-Path $PSScriptRoot 'SnapLain.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compile failed' }

$setup = Join-Path $PSScriptRoot "Output\SnapLain-Setup-$version$(if ($Store) { '-Store' }).exe"
Invoke-Sign @($setup)
if (-not $signing) { Write-Host 'Unsigned build (no SNAPLAIN_SIGN_PFX or SNAPLAIN_SIGN_THUMBPRINT set).' -ForegroundColor Yellow }
Get-Item $setup
