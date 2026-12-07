# Code signing

`scripts/Publish-Release.ps1` signs `Setup.exe`, `Update.exe` and the app's binaries with `codesign-test.pfx` in this folder when it exists, and builds unsigned (printing `UNSIGNED`) when it does not.

## The test certificate

`CN=Local API Proxy (TEST)` is a **self-signed** certificate. On a machine that has not been told to trust it, a build signed with it looks the same as an unsigned one: "Unknown publisher", and SmartScreen may warn. It proves the signing pipeline works and gives tamper evidence (a changed file reports `HashMismatch`).

| File | What it is | In Git? |
|---|---|---|
| `codesign-test.pfx` | Certificate and private key | **Never** (ignored) |
| `secrets.json` | The pfx password | **Never** (ignored) |
| `codesign-test.cer` | Public part only; what a machine imports to trust it | Ignored; safe to hand out |
| `New-SelfSignedCodeSigningCert.ps1` | Recreates the certificate | Yes |

The pfx and its password are the whole signing identity: anyone with both can sign programs under this name. Keep them on the release machine only. To supply the password from the environment instead of `secrets.json`, set `SIGN_PFX_PASSWORD`.

## Recreate or renew

The certificate is valid for two years. The release script warns 30 days before expiry and refuses an expired one. To recreate it (also do this at once if the pfx may have leaked):

```powershell
pwsh -NoProfile -File scripts/signing/New-SelfSignedCodeSigningCert.ps1 -Subject "CN=Local API Proxy (TEST)" -OutputDir scripts/signing -Force
```

A recreated certificate is a different certificate: any machine that trusted the old `.cer` needs the new one.

## Trusting it on machines you control

Only on machines you manage, and knowing that such a machine will accept **anything** signed with this key. Give machines the `.cer`, never the pfx. From an elevated PowerShell, for all users:

```powershell
Import-Certificate -FilePath .\codesign-test.cer -CertStoreLocation Cert:\LocalMachine\Root
Import-Certificate -FilePath .\codesign-test.cer -CertStoreLocation Cert:\LocalMachine\TrustedPublisher
```

## Moving to a real certificate

Set `VPK_SIGN_PARAMS` on the release machine to the signtool parameters for the real certificate (for example `/fd sha256 /sha1 <thumbprint> /tr <timestamp url> /td sha256`). It takes priority over the pfx, so no script change is needed. Then delete the pfx, cer and `secrets.json`.
