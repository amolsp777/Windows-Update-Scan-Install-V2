#Requires -Version 5.1
$ErrorActionPreference = 'Stop'
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet)) { $dotnet = 'dotnet' }
$project = Join-Path $PSScriptRoot 'src\PatchConsole\PatchConsole.csproj'
$out = Join-Path $PSScriptRoot 'dist'
& $dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:RestoreSources=https://api.nuget.org/v3/index.json -o $out
if ($LASTEXITCODE -ne 0) { throw "Publish failed with exit code $LASTEXITCODE" }
Write-Host "Published: $(Join-Path $out 'PatchConsole.exe')"
