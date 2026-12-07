param([string]$PackageDirectory)
$ErrorActionPreference = 'Stop'
$workspacePath = Split-Path -Parent $PSScriptRoot
if (-not $PackageDirectory) {
    # The folder scripts/Publish-Release.ps1 publishes and packs, for the version in the app project.
    $version = (dotnet msbuild (Join-Path $workspacePath 'src/LocalApiProxy.App/LocalApiProxy.App.csproj') -getProperty:Version | Out-String).Trim()
    $PackageDirectory = Join-Path $workspacePath "artifacts/publish/$version"
}
$package = (Resolve-Path -LiteralPath $PackageDirectory).Path
if (-not (Test-Path -LiteralPath (Join-Path $package 'LocalApiProxy.App.exe'))) { throw 'Choose a published release directory, or run scripts/Publish-Release.ps1 first.' }
$previousPackage = $env:LOCAL_API_PROXY_PACKAGE_DIR
$env:LOCAL_API_PROXY_PACKAGE_DIR = $package
Push-Location $workspacePath
try {
    dotnet test tests/LocalApiProxy.IntegrationTests --no-restore -c Release -m:1 --filter FullyQualifiedName~PackageAcceptanceTests --verbosity minimal
    if ($LASTEXITCODE -ne 0) { throw 'Packaged application validation failed.' }
}
finally { $env:LOCAL_API_PROXY_PACKAGE_DIR = $previousPackage; Pop-Location }
