# Tests, publishes and packs everything into dist\PirateDownloadManager-<version>-Setup.exe
param([switch]$SkipTests)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
function Invoke-Step { & $args[0] @($args | Select-Object -Skip 1); if ($LASTEXITCODE) { throw "$($args[0]) failed ($LASTEXITCODE)" } }

$version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version
$out = Join-Path $PSScriptRoot 'dist\app'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

if (-not $SkipTests) { Invoke-Step dotnet test tests/PDM.Tests --nologo }

# Self-contained: the .NET runtime ships with the app, nothing else has to be installed.
foreach ($project in 'PDM.NativeHost', 'PDM.App') {
    Invoke-Step dotnet publish "src/$project" -c Release -r win-x64 --self-contained -o $out --nologo -p:DebugType=none -p:PublishReadyToRun=true
}
Copy-Item extension $out -Recurse
Copy-Item installer/com.piratedm.host.json $out

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 is needed: winget install JRSoftware.InnoSetup' }
Invoke-Step $iscc /Qp "/DVersion=$version" "/DSourceDir=$out" installer/setup.iss
Get-Item "dist\PirateDownloadManager-$version-Setup.exe"
