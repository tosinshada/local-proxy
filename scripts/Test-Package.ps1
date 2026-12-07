param([string]$PackageDirectory)
$ErrorActionPreference = 'Stop'
$workspacePath = Split-Path -Parent $PSScriptRoot
if (-not $PackageDirectory) {
    $latest = Get-Content -LiteralPath (Join-Path $workspacePath '.artifacts/releases/latest.json') -Raw | ConvertFrom-Json
    $PackageDirectory = $latest.directory
}
$package = (Resolve-Path -LiteralPath $PackageDirectory).Path
if (-not (Test-Path -LiteralPath (Join-Path $package 'LocalApiProxy.App.exe'))) { throw 'Choose an extracted release directory.' }
$previousPackage = $env:LOCAL_API_PROXY_PACKAGE_DIR
$env:LOCAL_API_PROXY_PACKAGE_DIR = $package
Push-Location $workspacePath
try {
    dotnet test tests/LocalApiProxy.IntegrationTests --no-restore -c Release -m:1 --filter FullyQualifiedName~PackageAcceptanceTests --verbosity minimal
    if ($LASTEXITCODE -ne 0) { throw 'Packaged application validation failed.' }
}
finally { $env:LOCAL_API_PROXY_PACKAGE_DIR = $previousPackage; Pop-Location }
