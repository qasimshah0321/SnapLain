# Builds installer\Output\SnapLain-<version>.msix for the Microsoft Store: publishes SnapLain self-contained
# for x64, adds the Store logos (scaled from src\SnapLain\Assets\mark.png) and the manifest, and packs it
# with MakeAppx. The package is unsigned; the Store signs it when you submit it in Partner Center.
#   powershell -ExecutionPolicy Bypass -File installer\build-msix.ps1
# For a local test install instead (needs Developer Mode), add -Register; remove it later with
#   Get-AppxPackage *SnapLain* | Remove-AppxPackage
param([switch]$Register)
$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\SnapLain\SnapLain.csproj'
$msixDir = Join-Path $PSScriptRoot 'msix'
$layout = Join-Path $msixDir 'layout'
$outputDir = Join-Path $PSScriptRoot 'Output'

$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }

# MakeAppx ships in the Windows SDK; without one, fetch Microsoft's SDK build-tools package once.
$makeappx = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\makeappx.exe" -ErrorAction SilentlyContinue |
    Sort-Object FullName | Select-Object -Last 1 -ExpandProperty FullName
if (-not $makeappx) {
    $tools = Join-Path $PSScriptRoot '.tools\sdk-buildtools'
    if (-not (Test-Path $tools)) {
        New-Item -ItemType Directory -Force $tools | Out-Null
        $nupkg = Join-Path $tools 'pkg.zip'
        Invoke-WebRequest 'https://api.nuget.org/v3-flatcontainer/microsoft.windows.sdk.buildtools/10.0.28000.2957/microsoft.windows.sdk.buildtools.10.0.28000.2957.nupkg' -OutFile $nupkg
        Expand-Archive $nupkg $tools -Force
        Remove-Item $nupkg
    }
    $makeappx = Get-ChildItem "$tools\bin\*\x64\makeappx.exe" | Select-Object -First 1 -ExpandProperty FullName
}

$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$packageVersion = "$version.0" # the Store requires four parts with the last one 0
$identity = Get-Content (Join-Path $msixDir 'store-identity.json') -Raw | ConvertFrom-Json
if ($identity.IdentityName -eq 'SnapLain.LocalTest' -and -not $Register) {
    Write-Warning 'store-identity.json still has the local-test placeholders; the Store will reject this package.'
}
Write-Host "SnapLain $packageVersion ($($identity.IdentityName))"

if (Test-Path $layout) { Remove-Item $layout -Recurse -Force }
& $dotnet publish $project -c Release -r win-x64 --self-contained true -p:DebugType=none -p:SatelliteResourceLanguages=en -o $layout
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

# Logos: the white rounded tile from mark.png, at the sizes the Start menu, taskbar and Store use.
Add-Type -AssemblyName System.Drawing
$mark = [System.Drawing.Image]::FromFile((Join-Path $root 'src\SnapLain\Assets\mark.png'))
function Save-Logo([int]$size, [string]$name) {
    $bitmap = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.DrawImage($mark, 0, 0, $size, $size)
    $g.Dispose()
    $bitmap.Save((Join-Path $layout "Assets\$name"), [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
}
New-Item -ItemType Directory -Force (Join-Path $layout 'Assets') | Out-Null
Save-Logo 150 'Square150x150Logo.png'
Save-Logo 300 'Square150x150Logo.scale-200.png'
Save-Logo 44 'Square44x44Logo.png'
Save-Logo 88 'Square44x44Logo.scale-200.png'
foreach ($size in 16, 24, 32, 48, 256) {
    Save-Logo $size "Square44x44Logo.targetsize-$size.png"
    Save-Logo $size "Square44x44Logo.altform-unplated_targetsize-$size.png"
}
Save-Logo 50 'StoreLogo.png'
Save-Logo 100 'StoreLogo.scale-200.png'
$mark.Dispose()

$manifest = (Get-Content (Join-Path $msixDir 'AppxManifest.xml') -Raw).
    Replace('$(IdentityName)', $identity.IdentityName).
    Replace('$(Publisher)', [Security.SecurityElement]::Escape($identity.Publisher)).
    Replace('$(PublisherDisplayName)', [Security.SecurityElement]::Escape($identity.PublisherDisplayName)).
    Replace('$(Version)', $packageVersion)
[IO.File]::WriteAllText((Join-Path $layout 'AppxManifest.xml'), $manifest, (New-Object Text.UTF8Encoding $false))

if ($Register) {
    Add-AppxPackage -Register (Join-Path $layout 'AppxManifest.xml')
    Write-Host 'Registered; SnapLain is in the Start menu as a packaged app.'
    return
}

New-Item -ItemType Directory -Force $outputDir | Out-Null
$msix = Join-Path $outputDir "SnapLain-$version.msix"
& $makeappx pack /d $layout /p $msix /o
if ($LASTEXITCODE -ne 0) { throw 'MakeAppx failed' }
Get-Item $msix
