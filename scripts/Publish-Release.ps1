<#
.SYNOPSIS
    Builds a Velopack release of Local API Proxy: a per-user Setup.exe, a portable ZIP and an update feed.

.DESCRIPTION
    Run from anywhere; it works from the repository root. In order:
      1. restores the pinned tools (vpk is pinned in dotnet-tools.json, same version as the Velopack package);
      2. reads the version from src/LocalApiProxy.App/LocalApiProxy.App.csproj, unless -Version is given;
      3. decides the signing before the slow steps, so a missing password stops it at once;
      4. runs the Release test suite, unless -SkipTests;
      5. publishes the WPF app and the CLI, self-contained for win-x64, into artifacts/publish/{version};
      6. packs that folder with vpk into -OutputDir (Releases/ by default).

    Signing, in this order:
      1. VPK_SIGN_PARAMS is already set: it wins and is left alone (a real certificate).
      2. The pfx at -PfxPath exists (scripts/signing/codesign-test.pfx by default): signs with it. The password
         comes from the environment variable named by -PfxPasswordVariable, or else from secrets.json beside
         the pfx. It is never printed.
      3. Neither: prints UNSIGNED and packs unsigned.

    -OutputDir is not cleared. vpk builds a delta package when it finds the previous release there, and refuses
    to pack a version that is already there.

.PARAMETER Version
    Builds this version instead of the one in the project file, e.g. a throwaway one for an update smoke test.

.PARAMETER SkipTests
    Skip the Release test suite. Use only when it has already passed for the same source.

.PARAMETER NoTimestamp
    Sign without a timestamp server, for a build machine with no network. Such a signature stops being valid
    when the certificate expires.

.EXAMPLE
    pwsh -NoProfile -File scripts/Publish-Release.ps1

.EXAMPLE
    pwsh -NoProfile -File scripts/Publish-Release.ps1 -SkipTests -Version 0.1.1
#>
[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+(?:-[A-Za-z0-9.-]+)?$')] [string] $Version,
    [ValidatePattern('^\d+\.\d+\.\d+$')] [string] $RuntimeVersion = '10.0.13',
    [string] $OutputDir = 'Releases',
    [string] $Channel = 'win',
    [string] $Shortcuts = 'Desktop,StartMenuRoot',
    [switch] $SkipTests,

    [string] $PfxPath = 'scripts/signing/codesign-test.pfx',
    [string] $PfxPasswordVariable = 'SIGN_PFX_PASSWORD',
    [string] $TimestampUrl = 'http://timestamp.digicert.com',
    [switch] $NoTimestamp,

    [string[]] $PackArgs = @()
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# FROZEN. Installed copies only update to packages with this ID, and it names the install folder,
# %LocalAppData%\LocalApiProxy.Desktop. It must never be "LocalApiProxy": that is the app's data folder
# (%LocalAppData%\LocalApiProxy), and uninstall deletes the install folder.
$PackId = 'LocalApiProxy.Desktop'
$Runtime = 'win-x64'
$Title = 'Local API Proxy'
$Authors = 'Tosin Shada'
$AppProject = 'src/LocalApiProxy.App/LocalApiProxy.App.csproj'
$CliProject = 'src/LocalApiProxy.Cli/LocalApiProxy.Cli.csproj'
$MainExe = 'LocalApiProxy.App.exe'

function Invoke-Native {
    param([string] $What, [scriptblock] $Command)
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "$What failed with exit code $LASTEXITCODE." }
}

$workspacePath = Split-Path -Parent $PSScriptRoot
Push-Location $workspacePath
$signEnvSet = $false
try {
    Invoke-Native 'dotnet tool restore' { dotnet tool restore | Out-Host }

    if (-not $Version) {
        $Version = (dotnet msbuild $AppProject -getProperty:Version | Out-String).Trim()
        if ($LASTEXITCODE -ne 0 -or -not $Version) { throw 'Could not read the version from the app project.' }
    }
    Write-Host "Version $Version, pack ID $PackId, $Runtime, main exe $MainExe"

    # ---- Signing ----
    if ($env:VPK_SIGN_PARAMS) {
        Write-Host 'Signing with the VPK_SIGN_PARAMS already set.'
    }
    elseif (Test-Path $PfxPath) {
        # vpk does not run signtool in this folder, so the path is absolute; quoted, in case it holds spaces.
        $pfxFull = (Resolve-Path $PfxPath).Path

        $password = [Environment]::GetEnvironmentVariable($PfxPasswordVariable)
        if (-not $password) {
            $secrets = Join-Path (Split-Path -Parent $pfxFull) 'secrets.json'
            if (-not (Test-Path $secrets)) {
                throw "The certificate is there but its password is not: set $PfxPasswordVariable, or recreate the certificate."
            }
            $password = (Get-Content $secrets -Raw | ConvertFrom-Json).pfxPassword
        }
        if ($password -match '[\s"]') {
            throw 'The pfx password holds a space or a quote, which the signtool command line cannot carry safely.'
        }

        $flags = [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet
        $certificate = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($pfxFull, $password, $flags)
        try {
            if ($certificate.NotAfter -lt (Get-Date)) {
                throw "The signing certificate $($certificate.Subject) expired on $($certificate.NotAfter.ToString('yyyy-MM-dd')). Recreate it."
            }
            $daysLeft = [int]($certificate.NotAfter - (Get-Date)).TotalDays
            Write-Host "Signing with $($certificate.Subject), valid for $daysLeft more days ($pfxFull)."
            if ($certificate.Subject -eq $certificate.Issuer) {
                Write-Host 'It is self-signed: only machines that were told to trust it will show the publisher.'
            }
            if ($daysLeft -lt 30) {
                Write-Host "The certificate expires in $daysLeft days. Renew it soon." -ForegroundColor Yellow
            }
        }
        finally { $certificate.Dispose() }

        $params = "/fd sha256 /f `"$pfxFull`" /p $password"
        if ($NoTimestamp) {
            Write-Host 'No timestamp: these signatures stop being valid when the certificate expires.' -ForegroundColor Yellow
        }
        else {
            $params += " /tr $TimestampUrl /td sha256"
        }
        $env:VPK_SIGN_PARAMS = $params
        $signEnvSet = $true
        Remove-Variable password, params
    }
    elseif ($PSBoundParameters.ContainsKey('PfxPath')) {
        throw "The signing certificate is not there: $PfxPath"
    }
    else {
        Write-Host "UNSIGNED: no VPK_SIGN_PARAMS and no certificate at $PfxPath. Setup.exe and the app will not be signed." -ForegroundColor Yellow
    }

    # ---- Test ----
    if (-not $SkipTests) {
        Invoke-Native 'Restore' { dotnet restore LocalApiProxy.slnx -m:1 | Out-Host }
        Invoke-Native 'Release tests' { dotnet test LocalApiProxy.slnx --no-restore -c Release -m:1 --verbosity minimal | Out-Host }
    }

    # ---- Publish ----
    $publishDir = Join-Path $workspacePath "artifacts/publish/$Version"
    if (Test-Path $publishDir) {
        # This script's own output, so an earlier run of the same version is replaced.
        Remove-Item $publishDir -Recurse -Force
    }
    foreach ($project in @($AppProject, $CliProject)) {
        Invoke-Native "dotnet publish $project" {
            dotnet publish $project -c Release -r $Runtime --self-contained true "-p:Version=$Version" `
                "-p:RuntimeFrameworkVersion=$RuntimeVersion" -p:PublishSingleFile=false -p:PublishTrimmed=false `
                -o $publishDir --verbosity minimal | Out-Host
        }
    }
    foreach ($required in @($MainExe, 'LocalApiProxy.Cli.exe', 'coreclr.dll', 'hostfxr.dll', 'e_sqlite3.dll', 'PresentationFramework.dll', 'Velopack.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $publishDir $required))) { throw "The published app is missing $required." }
    }

    # ---- Pack ----
    $pack = @(
        'pack',
        '--packId', $PackId,
        '--packVersion', $Version,
        '--runtime', $Runtime,
        '--packDir', $publishDir,
        '--mainExe', $MainExe,
        '--packTitle', $Title,
        '--packAuthors', $Authors,
        '--channel', $Channel,
        '--shortcuts', $Shortcuts,
        '--outputDir', $OutputDir
    )
    $pack += $PackArgs
    Invoke-Native 'vpk pack' { dotnet vpk @pack | Out-Host }

    Write-Host ''
    Write-Host "Release $Version is in $((Resolve-Path $OutputDir).Path)"
    Get-ChildItem $OutputDir -File |
        Format-Table Name, @{ Name = 'Size (MB)'; Expression = { [math]::Round($_.Length / 1MB, 1) } } -AutoSize |
        Out-Host

    $setup = Get-ChildItem $OutputDir -Filter '*Setup.exe' | Select-Object -First 1
    if ($setup) {
        $signature = Get-AuthenticodeSignature $setup.FullName
        $signer = if ($signature.SignerCertificate) { $signature.SignerCertificate.Subject } else { 'nobody' }
        Write-Host "$($setup.Name): signature status $($signature.Status), signed by $signer."
    }
}
finally {
    if ($signEnvSet) { Remove-Item Env:VPK_SIGN_PARAMS }
    Pop-Location
}
