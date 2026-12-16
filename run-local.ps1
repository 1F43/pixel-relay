# Builds and runs Pixel Relay with project-local data and package caches.

param(
    [string]$DotnetPath = 'dotnet',
    [int]$Port = 49494
)

$ErrorActionPreference = 'Stop'
$local = Join-Path $PSScriptRoot '.local'
New-Item -ItemType Directory -Force $local | Out-Null
$env:DOTNET_CLI_HOME = $local
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:NUGET_PACKAGES = Join-Path $local 'nuget'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $local 'nuget-http'
$env:npm_config_cache = Join-Path $local 'npm-registry'
$env:ASPNETCORE_TEMP = $local
$env:TMP = $local
$env:TEMP = $local

$wwwroot = Join-Path $PSScriptRoot 'api/wwwroot'
New-Item -ItemType Directory -Force $wwwroot | Out-Null
Copy-Item (Join-Path $PSScriptRoot 'web/index.html') $wwwroot -Force
Push-Location (Join-Path $PSScriptRoot 'api')
try {
    & $DotnetPath restore PhotoBatch.csproj --configfile NuGet.Config
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & $DotnetPath run --no-restore -- --urls "http://127.0.0.1:$Port" --PhotoBatchData (Join-Path $local 'data')
    exit $LASTEXITCODE
} finally { Pop-Location }
