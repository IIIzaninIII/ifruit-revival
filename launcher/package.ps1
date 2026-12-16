# Builds the launcher and packs the release zip (only this project's own code; no Rockstar files,
# no third-party tools: the launcher downloads those itself when the user asks).
# Usage: powershell -File launcher/package.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$proj = Join-Path $PSScriptRoot 'IFruitRevival.Launcher.csproj'
$version = ([xml](Get-Content $proj)).Project.PropertyGroup.Version
$out = Join-Path $root 'dist'
$stage = Join-Path $out "iFruitRevival-$version"
$bin = Join-Path $out 'build'

if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
dotnet build -c Release $proj -o $bin
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

New-Item -ItemType Directory $stage | Out-Null
Copy-Item (Join-Path $bin 'iFruitRevival.exe'), (Join-Path $bin 'iFruitRevival.exe.config') $stage
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $stage 'LICENSE.txt')
Copy-Item (Join-Path $PSScriptRoot 'README.txt') $stage

$zip = Join-Path $out "iFruitRevival-$version.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip
Remove-Item $bin -Recurse -Force
"$zip"
(Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
