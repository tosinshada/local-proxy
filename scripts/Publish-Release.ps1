param(
    [ValidatePattern('^\d+\.\d+\.\d+(?:-[A-Za-z0-9.-]+)?$')][string]$Version = '0.1.0',
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$RuntimeVersion = '10.0.13',
    [switch]$SkipTests
)
$ErrorActionPreference = 'Stop'
$workspacePath = Split-Path -Parent $PSScriptRoot
$releaseRoot = Join-Path $workspacePath '.artifacts/releases'
$buildName = "LocalApiProxy-$Version-win-x64-$([DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss'))"
$packagePath = Join-Path $releaseRoot $buildName
if (Test-Path -LiteralPath $packagePath) { throw 'This build folder already exists. Try again with a new timestamp/version.' }
New-Item -ItemType Directory -Force -Path $releaseRoot | Out-Null
New-Item -ItemType Directory -Path $packagePath | Out-Null
Push-Location $workspacePath
try {
    if (-not $SkipTests) {
        dotnet restore LocalApiProxy.slnx -m:1
        if ($LASTEXITCODE -ne 0) { throw 'Restore failed.' }
        dotnet test LocalApiProxy.slnx --no-restore -c Release -m:1 --verbosity minimal
        if ($LASTEXITCODE -ne 0) { throw 'Release tests failed.' }
    }
    foreach ($project in @('LocalApiProxy.App', 'LocalApiProxy.Cli')) {
        dotnet publish "src/$project/$project.csproj" -c Release -r win-x64 --self-contained true "-p:Version=$Version" "-p:RuntimeFrameworkVersion=$RuntimeVersion" -p:PublishSingleFile=false -p:PublishTrimmed=false -o $packagePath --verbosity minimal
        if ($LASTEXITCODE -ne 0) { throw "Publish failed for $project." }
    }
    foreach ($required in @('LocalApiProxy.App.exe', 'LocalApiProxy.Cli.exe', 'coreclr.dll', 'hostfxr.dll', 'e_sqlite3.dll', 'PresentationFramework.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $packagePath $required))) { throw "Package is missing $required." }
    }
    Copy-Item -LiteralPath (Join-Path $workspacePath 'docs') -Destination (Join-Path $packagePath 'docs') -Recurse
    Copy-Item -LiteralPath (Join-Path $workspacePath 'scripts/Verify-Portable.ps1') -Destination (Join-Path $packagePath 'Verify-Portable.ps1')
    @"
Local API Proxy $Version — Windows 11 x64

Extract the entire ZIP into a folder and open LocalApiProxy.App.exe.
No .NET SDK, runtime, database server, or administrator access is required.

Add an upstream base URL, then start the proxy and copy its localhost URL.
For HTTPS, create a local certificate in the Local HTTPS tab and explicitly trust it.
For browser frontends, configure exact allowed origins and enable local CORS in the profile editor.

Settings are stored under %LocalAppData%\LocalApiProxy, outside this application folder.
Closing the window stops all listeners. The command-line host is LocalApiProxy.Cli.exe.
See docs/usage.md and docs/troubleshooting.md for authentication, certificates, and backup guidance.

This ZIP is unsigned. It is a portable release, not an installer or a Windows service.
"@ | Set-Content -LiteralPath (Join-Path $packagePath 'README.txt') -Encoding utf8
    $manifest = [ordered]@{
        product = 'Local API Proxy'; version = $Version; runtimeIdentifier = 'win-x64'
        bundledDotnetVersion = $RuntimeVersion; selfContained = $true; builtUtc = [DateTime]::UtcNow.ToString('O')
        entryPoint = 'LocalApiProxy.App.exe'; signed = $false
    }
    $manifest | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $packagePath 'release-manifest.json') -Encoding utf8
    $archivePath = "$packagePath.zip"
    Compress-Archive -LiteralPath $packagePath -DestinationPath $archivePath -CompressionLevel Optimal
    $sha256 = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash
    "$sha256  $([IO.Path]::GetFileName($archivePath))" | Set-Content -LiteralPath "$archivePath.sha256" -Encoding ascii
    @{ directory = $packagePath; archive = $archivePath; sha256 = $sha256; version = $Version } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $releaseRoot 'latest.json') -Encoding utf8
    Write-Output "Release directory: $packagePath"
    Write-Output "ZIP: $archivePath"
    Write-Output "SHA256: $sha256"
}
finally { Pop-Location }
