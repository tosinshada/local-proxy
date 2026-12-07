<#
.SYNOPSIS
    Publishes a .NET desktop app and packs it with Velopack into a Setup.exe and an update feed.

.DESCRIPTION
    A starting point: copy it into the project (for example build/release.ps1), then turn the values that
    never change (project, pack ID, main exe, title, authors, pfx path) into parameter defaults.

    In order:
      1. restores the pinned vpk tool, when the repository has a tool manifest;
      2. reads the version from the build, unless -Version is given;
      3. decides the signing (below) before the slow steps, so a missing password stops it at once;
      4. publishes the app to artifacts/publish/{version};
      5. packs it with vpk into -OutputDir.

    Run it from the repository root.

    Signing, in this order:
      1. VPK_SIGN_PARAMS is already set: it wins and is left alone (a real certificate).
      2. -PfxPath is given: signs with that pfx. The password comes from the environment variable named by
         -PfxPasswordVariable, or else from secrets.json beside the pfx. It is never printed.
      3. Neither: prints UNSIGNED and packs unsigned.

    -OutputDir is not cleared. vpk builds a delta package when it finds the previous release there, and
    refuses to pack a version that is already there.

.PARAMETER Project
    Path to the app's project file.

.PARAMETER PackId
    Velopack's ID for the app. Frozen once anything is installed: an installed copy updates only to the
    same ID, and it names the install folder, %LocalAppData%\{PackId}.

.PARAMETER Version
    Builds this version instead of the one in the build, e.g. a throwaway one for an update smoke test.

.PARAMETER MainExe
    File name of the entry executable. Defaults to the project's assembly name plus .exe.

.PARAMETER FrameworkDependent
    Publish without the .NET runtime inside. Then also pass the runtime Setup must install, e.g.
    -PackArgs '--framework', 'net10-x64-desktop'.

.PARAMETER NoTimestamp
    Sign without a timestamp server, for a build machine with no network. Such a signature stops being
    valid when the certificate expires.

.PARAMETER PublishArgs
    Extra arguments for dotnet publish.

.PARAMETER PackArgs
    Extra arguments for vpk pack, e.g. '--noPortable', '--releaseNotes', 'notes.md'.

.EXAMPLE
    pwsh build/release.ps1 -Project src/MyApp/MyApp.csproj -PackId Contoso.MyApp -Title "My App" -Authors Contoso

.EXAMPLE
    pwsh build/release.ps1 -Project src/MyApp/MyApp.csproj -PackId Contoso.MyApp -PfxPath build/signing/codesign-test.pfx -Version 1.4.1
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Project,
    [Parameter(Mandatory)] [string] $PackId,
    [string] $Version,
    [string] $Runtime = 'win-x64',
    [string] $MainExe,
    [string] $Title,
    [string] $Authors,
    [string] $Icon,
    [string] $Channel,
    [string] $Shortcuts,
    [string] $Delta,
    [string] $OutputDir = 'Releases',
    [switch] $FrameworkDependent,

    [string] $PfxPath,
    [string] $PfxPasswordVariable = 'SIGN_PFX_PASSWORD',
    [string] $TimestampUrl = 'http://timestamp.digicert.com',
    [switch] $NoTimestamp,

    [string[]] $PublishArgs = @(),
    [string[]] $PackArgs = @()
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Invoke-Native {
    param([string] $What, [scriptblock] $Command)
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "$What failed with exit code $LASTEXITCODE." }
}

if (-not (Test-Path $Project)) { throw "Project not found: $Project" }

# The pinned local tool when there is a manifest, otherwise a vpk on PATH.
$useLocalTool = Test-Path '.config/dotnet-tools.json'
if ($useLocalTool) { Invoke-Native 'dotnet tool restore' { dotnet tool restore | Out-Host } }
function Invoke-Vpk {
    if ($useLocalTool) { dotnet vpk @args } else { vpk @args }
}

if (-not $Version) {
    $Version = (dotnet msbuild $Project -getProperty:Version | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or -not $Version) { throw 'Could not read the version from the build.' }
}
if (-not $MainExe) {
    $assemblyName = (dotnet msbuild $Project -getProperty:AssemblyName | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or -not $assemblyName) { throw 'Could not read the assembly name from the build; pass -MainExe.' }
    $MainExe = "$assemblyName.exe"
}
Write-Host "Version $Version, pack ID $PackId, $Runtime, main exe $MainExe"

$publishDir = Join-Path (Get-Location) "artifacts/publish/$Version"
if (Test-Path $publishDir) {
    # This script's own output, so an earlier run of the same version is replaced.
    Remove-Item $publishDir -Recurse -Force
}

# ---- Signing ----
$signEnvSet = $false
if ($env:VPK_SIGN_PARAMS) {
    Write-Host 'Signing with the VPK_SIGN_PARAMS already set.'
}
elseif ($PfxPath) {
    if (-not (Test-Path $PfxPath)) { throw "The signing certificate is not there: $PfxPath" }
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
else {
    Write-Host 'UNSIGNED: no VPK_SIGN_PARAMS and no -PfxPath. Setup.exe and the app will not be signed.' -ForegroundColor Yellow
}

try {
    Invoke-Native 'dotnet publish' {
        $selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }
        dotnet publish $Project -c Release -r $Runtime --self-contained $selfContained `
            -o $publishDir "-p:Version=$Version" @PublishArgs | Out-Host
    }

    $pack = @(
        'pack',
        '--packId', $PackId,
        '--packVersion', $Version,
        '--runtime', $Runtime,
        '--packDir', $publishDir,
        '--mainExe', $MainExe,
        '--outputDir', $OutputDir
    )
    if ($Title)     { $pack += '--packTitle', $Title }
    if ($Authors)   { $pack += '--packAuthors', $Authors }
    if ($Icon)      { $pack += '--icon', $Icon }
    if ($Channel)   { $pack += '--channel', $Channel }
    if ($Shortcuts) { $pack += '--shortcuts', $Shortcuts }
    if ($Delta)     { $pack += '--delta', $Delta }
    $pack += $PackArgs

    Invoke-Native 'vpk pack' { Invoke-Vpk @pack | Out-Host }
}
finally {
    if ($signEnvSet) { Remove-Item Env:VPK_SIGN_PARAMS }
}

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
