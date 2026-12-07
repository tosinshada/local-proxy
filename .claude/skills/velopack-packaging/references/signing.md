# Signing with a self-signed certificate

Contents: what it buys · files and secrets · how vpk signs · trusting it · renewal · moving to a real certificate · problems

## What a self-signed certificate buys

Windows trusts a signature when the signing certificate chains to a root the machine already trusts. A self-signed certificate is its own root, and no machine trusts it until someone tells that machine to.

So, on a machine that has **not** been told to trust it, a self-signed `Setup.exe` behaves like an unsigned one: "Unknown publisher", and SmartScreen may warn. Say this to the user plainly before setting it up, because "signed" is easily heard as "the warning goes away".

It is still worth doing when the user wants one of these:

- to prove the signing step works end to end before buying a certificate, so the switch later is a change of parameters only;
- a fleet they control (their own tills, kiosks, lab or office PCs) to show their name as publisher, by trusting the certificate on those machines;
- tamper evidence: a file changed after signing reports `HashMismatch`.

It does not help for software downloaded by the public. That needs a certificate from a public CA or Azure Trusted Signing.

Put a marker such as `(TEST)` or `(internal)` in the subject, so nobody takes a file signed with it for one signed with a real certificate.

## Files and secrets

`scripts/New-SelfSignedCodeSigningCert.ps1` writes into the folder it is given:

| File | What it is | Commit it? |
|---|---|---|
| `{name}.pfx` | Certificate and private key, password protected. | Never |
| `secrets.json` | `{ "pfxPassword": "…" }`, only when the password was generated. | Never |
| `{name}.cer` | Public part only. This is what a machine imports to trust the certificate. | Optional; it holds no secret |

Ignore the folder before creating anything in it, keeping only what should be shared:

```gitignore
build/signing/*
!build/signing/New-SelfSignedCodeSigningCert.ps1
!build/signing/README.md
```

Check with `git check-ignore -v build/signing/{name}.pfx`. Note that the stock Visual Studio `.gitignore` ignores `*.pfx` but not `secrets.json`.

To supply the password yourself, for example on a build server, set the environment variable the scripts read (`SIGN_PFX_PASSWORD` by default) before creating the certificate and before each release. Avoid spaces and quotes in it: the password travels on signtool's command line, and the scripts refuse one they cannot pass safely.

The pfx file is the whole identity. Anyone who copies it and its password can sign any program under that name, and every machine that trusts the certificate will accept it. Keep it on the release machine only.

## How vpk signs

`vpk pack --signParams "<signtool parameters>"` runs a signtool that vpk bundles, over `Setup.exe`, `Update.exe` and the app's executables and DLLs. Every vpk option can also come from a `VPK_*` environment variable; the release script uses `VPK_SIGN_PARAMS`, so the password is never an argument of a command the script echoes.

The parameters the script builds for a pfx:

```
/fd sha256 /f "<absolute path to pfx>" /p <password> /tr http://timestamp.digicert.com /td sha256
```

- The pfx path must be absolute, because vpk does not run signtool in the repository folder.
- `/tr … /td sha256` adds a timestamp from a public timestamp server. With it, a signature stays valid after the certificate expires, because it proves the file was signed while the certificate was good. It needs a network during the build. `-NoTimestamp` leaves it out, and those signatures die with the certificate.
- Signing many files takes a while. `--signExclude <regex>` skips files that need no signature, and `--signParallel` sets how many files go into each signtool call.

## Trusting it on machines you control

Only do this when the user asks for it, and name the trade-off first: a machine that trusts this certificate will accept **anything** signed with its key, so the trust is only as good as the pfx is safe. A key in a file beside its password is far easier to copy than a real certificate's key on a hardware token. For an unattended machine that handles money or personal data, leaving it untrusted and accepting the "Unknown publisher" prompt once at install is a reasonable choice.

Never import a pfx onto a target machine. Machines get the `.cer` only.

A self-signed certificate must be in two stores to be fully trusted: Trusted Root (so the chain ends somewhere trusted) and Trusted Publishers (so the publisher is accepted without a prompt).

For every user on the machine, from an elevated PowerShell:

```powershell
Import-Certificate -FilePath .\codesign-test.cer -CertStoreLocation Cert:\LocalMachine\Root
Import-Certificate -FilePath .\codesign-test.cer -CertStoreLocation Cert:\LocalMachine\TrustedPublisher
```

For the current user only, with no elevation, use `Cert:\CurrentUser\Root` and `Cert:\CurrentUser\TrustedPublisher`. Windows shows a confirmation dialog for the current-user root store, so that one cannot be scripted silently. On a domain, Group Policy or Intune can push the `.cer` to both stores.

These commands change a machine's security settings. Give them to the user to run, or run them only after the user has confirmed, and never on a machine they did not name.

After trusting it, `Get-AuthenticodeSignature` reports `Valid` on that machine. SmartScreen's reputation check is separate: it applies to files downloaded from the internet, and trusting a certificate locally does not build reputation. Files that arrive by USB stick or network share are not marked as downloaded, so SmartScreen does not come into it.

To undo, find the certificate by thumbprint and remove it from both stores:

```powershell
Get-ChildItem Cert:\LocalMachine\Root, Cert:\LocalMachine\TrustedPublisher | Where-Object Thumbprint -eq '<thumbprint>' | Remove-Item
```

## Renewal

Recreate the certificate when it is close to expiry (the release script warns from 30 days out and refuses an expired one) or as soon as the pfx or its password may have been copied:

```powershell
pwsh New-SelfSignedCodeSigningCert.ps1 -Subject "CN=Contoso (TEST)" -OutputDir build/signing -Force
```

What follows from that:

- **It is a new certificate.** The same subject does not make it the same: the key and thumbprint are new. Every machine that trusted the old `.cer` must import the new one, or new builds show as untrusted there. Plan that step with the renewal, ideally by delivering the new `.cer` before the first build signed with it.
- **Old builds keep their old signature.** If they were timestamped, they stay valid on machines that still trust the old certificate.
- **Updates keep working.** Velopack accepts an update by the package hash in the feed, not by who signed it, so an install signed with the old certificate updates to a build signed with the new one. Confirm it with the update smoke test the first time, since it is cheap to check and expensive to get wrong.
- **After a leak**, also remove the old certificate from the trust stores of every machine that had it. Until then those machines accept anything signed with the leaked key. Expiry does not need this.

To see how long a certificate has left without revealing anything secret:

```powershell
(Get-PfxCertificate build/signing/codesign-test.cer) | Format-List Subject, Thumbprint, NotAfter
```

## Moving to a real certificate

Nothing in the app or the pack step changes. Set `VPK_SIGN_PARAMS` on the release machine to the new signtool parameters, for example `/fd sha256 /sha1 <thumbprint> /tr <timestamp url> /td sha256` for a certificate on a hardware token. Because a set `VPK_SIGN_PARAMS` wins, the pfx is then ignored. Azure Trusted Signing uses `--azureTrustedSignFile <metadata.json>` instead (variable `VPK_AZURE_TRUSTED_SIGN_FILE`; confirm the name with `dotnet vpk pack -H`).

Then delete the pfx, cer and `secrets.json`, and remove the self-signed certificate from any machine that trusted it.

## Problems

| Symptom | Cause |
|---|---|
| `Status: UnknownError`, "terminated in a root certificate which is not trusted" | Correct for a self-signed certificate on a machine that does not trust it. Not a failure. |
| `Status: NotSigned` after a signed build | The signing step did not run: `-PfxPath` was not passed, or the installer was rebuilt or edited afterwards. |
| signtool: "The specified PFX password is not correct" | `secrets.json` belongs to an earlier pfx, or the environment variable holds a different password. Recreate the certificate. |
| signtool cannot reach the timestamp server | No network, or the server is down. Try another `-TimestampUrl`, or `-NoTimestamp` for an offline build. |
| signtool: "No certificates were found that met all the given criteria" | The certificate lacks the Code Signing usage or has expired. Recreate it with the script. |
| Still "Unknown publisher" after trusting | The `.cer` went into only one of the two stores, into another user's stores, or the build was signed with a renewed certificate the machine does not have yet. |
