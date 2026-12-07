<#
.SYNOPSIS
    Creates a self-signed code-signing certificate as files: a .pfx, a .cer and, when the password was
    generated, a secrets.json.

.DESCRIPTION
    Makes an RSA 3072 / SHA256 certificate with the Code Signing usage and writes, into -OutputDir:

      {Name}.pfx     certificate and private key, password protected
      {Name}.cer     public part only; this is what a machine imports to trust the certificate
      secrets.json   { "pfxPassword": "..." }, only when the password was generated here

    The pfx password comes from the environment variable named by -PasswordVariable. When that is not set,
    a random one is generated and written to secrets.json. The password is never printed.

    The certificate is built in memory. Nothing is added to any certificate store, and nothing is trusted.
    Windows will report files signed with it as signed by an untrusted root until a machine is told to
    trust the .cer.

    Keep the .pfx and secrets.json out of source control.

.PARAMETER Subject
    The certificate's subject, e.g. "CN=Contoso (TEST)". Put TEST or similar in it, so nobody mistakes a
    file signed with it for one signed with a real certificate.

.PARAMETER OutputDir
    Folder for the files. Created when missing.

.PARAMETER Name
    Base file name. Defaults to "codesign-test".

.PARAMETER Years
    How long the certificate is valid. Defaults to 2.

.PARAMETER PasswordVariable
    Name of the environment variable that holds the pfx password. Defaults to SIGN_PFX_PASSWORD.

.PARAMETER Force
    Replace an existing pfx. The old certificate cannot be recovered afterwards, and machines that trusted
    it need the new .cer.

.EXAMPLE
    pwsh New-SelfSignedCodeSigningCert.ps1 -Subject "CN=Contoso (TEST)" -OutputDir build/signing
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Subject,
    [Parameter(Mandatory)] [string] $OutputDir,
    [string] $Name = 'codesign-test',
    [ValidateRange(1, 10)] [int] $Years = 2,
    [string] $PasswordVariable = 'SIGN_PFX_PASSWORD',
    [switch] $Force
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($Subject -notmatch '^\s*[A-Za-z]+\s*=') { $Subject = "CN=$Subject" }

$null = New-Item -ItemType Directory -Force -Path $OutputDir
$OutputDir   = (Resolve-Path $OutputDir).Path
$pfxPath     = Join-Path $OutputDir "$Name.pfx"
$cerPath     = Join-Path $OutputDir "$Name.cer"
$secretsPath = Join-Path $OutputDir 'secrets.json'

if ((Test-Path $pfxPath) -and -not $Force) {
    throw "$pfxPath already exists. Run with -Force to replace it (the old certificate cannot be recovered)."
}

# The password: the environment variable first, otherwise a random one kept in secrets.json.
$password = [Environment]::GetEnvironmentVariable($PasswordVariable)
if ([string]::IsNullOrEmpty($password)) {
    # Hex has no quotes, slashes or spaces, so it passes through signtool's command line unescaped.
    $bytes = New-Object byte[] 24
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    $password = -join ($bytes | ForEach-Object { $_.ToString('x2') })
    $generated = $true
}
else {
    if ($password -match '[\s"]') {
        throw "The password in $PasswordVariable holds a space or a quote, which signtool's command line cannot carry safely. Use one without them."
    }
    $generated = $false
}

$rsa = [System.Security.Cryptography.RSA]::Create(3072)
try {
    $request = New-Object System.Security.Cryptography.X509Certificates.CertificateRequest(
        $Subject, $rsa,
        [System.Security.Cryptography.HashAlgorithmName]::SHA256,
        [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)

    $codeSigning = New-Object System.Security.Cryptography.OidCollection
    $null = $codeSigning.Add((New-Object System.Security.Cryptography.Oid '1.3.6.1.5.5.7.3.3'))

    $request.CertificateExtensions.Add(
        (New-Object System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension $false, $false, 0, $true))
    $request.CertificateExtensions.Add(
        (New-Object System.Security.Cryptography.X509Certificates.X509KeyUsageExtension(
            [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature, $true)))
    $request.CertificateExtensions.Add(
        (New-Object System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension $codeSigning, $true))
    $request.CertificateExtensions.Add(
        (New-Object System.Security.Cryptography.X509Certificates.X509SubjectKeyIdentifierExtension $request.PublicKey, $false))

    $now  = [DateTimeOffset]::UtcNow
    $cert = $request.CreateSelfSigned($now.AddMinutes(-5), $now.AddYears($Years))
    try {
        $pfxBytes = $cert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $password)
        $cerBytes = $cert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert)
        [System.IO.File]::WriteAllBytes($pfxPath, $pfxBytes)
        [System.IO.File]::WriteAllBytes($cerPath, $cerBytes)
        $thumbprint = $cert.Thumbprint
        $notAfter   = $cert.NotAfter
        $subjectOut = $cert.Subject
    }
    finally { $cert.Dispose() }
}
finally { $rsa.Dispose() }

if ($generated) {
    $json = @{ pfxPassword = $password } | ConvertTo-Json
    [System.IO.File]::WriteAllText($secretsPath, $json, (New-Object System.Text.UTF8Encoding $false))
    $passwordSource = "a new random password, saved to $secretsPath"
}
else {
    if (Test-Path $secretsPath) {
        # It holds the password of the pfx just replaced, which would no longer open the new one.
        Remove-Item $secretsPath
        Write-Host "Removed the old ${secretsPath}: $PasswordVariable is used instead."
    }
    $passwordSource = "the $PasswordVariable environment variable"
}
Remove-Variable password

Write-Host ''
Write-Host 'Created a self-signed code-signing certificate.'
Write-Host "  Subject:    $subjectOut"
Write-Host "  Thumbprint: $thumbprint"
Write-Host "  Valid to:   $($notAfter.ToString('yyyy-MM-dd'))"
Write-Host "  pfx:        $pfxPath"
Write-Host "  cer:        $cerPath"
Write-Host "  Password:   $passwordSource"
Write-Host ''
Write-Host 'No certificate store was changed and no machine trusts this certificate.'
Write-Host 'Keep the .pfx and secrets.json out of source control.'
