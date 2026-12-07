# Portable release verification

Build a candidate with `scripts/Publish-Release.ps1`. It runs the Release test suite by default, publishes the WPF and CLI hosts with bundled .NET 10.0.13/SQLite, and writes a timestamped ZIP, manifest, and SHA256 file under `.artifacts/releases`. It never deletes an older release. Use `-SkipTests` only after the Release tests have already passed for the same source.

Run `scripts/Test-Package.ps1` to test the latest candidate using the developer test host. It launches the actual packaged app against a controlled upstream, checks that runtime/SQLite modules load from the package, verifies autostart and forwarding, activates a second instance, closes normally, and confirms the port is released. A report is written to `.artifacts/package-validation.json`.

## Check an extracted ZIP without an SDK

The release also includes `Verify-Portable.ps1`, compatible with Windows PowerShell 5.1. On a clean Windows 11 x64 machine, extract the entire ZIP and run this from its folder:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Verify-Portable.ps1
```

The script uses only packaged executables and Windows PowerShell/.NET Framework APIs. It starts a local synthetic upstream and temporary HTTP profile, verifies real forwarding and bundled native libraries, checks single-instance activation and normal exit, and confirms port release. It does not access a real upstream API, install trust, or modify your normal saved settings. It leaves its temporary database/report under `%TEMP%\LocalApiProxy-verification-<id>` for inspection. The brief test application windows close automatically.

## Manual acceptance still needed on a separate Windows machine

- Run the no-SDK check on a Windows 11 x64 VM without .NET installed, as a standard user. Verify extraction paths containing spaces and that settings persist when replacing the application folder.
- Open the desktop app normally, add/edit/delete a profile, copy its endpoint, and verify window resizing, keyboard navigation, and the recent-request display.
- Create a localhost certificate, verify its displayed identity, explicitly trust it, and call an HTTPS profile using the intended browser/API client. Also test declining trust and any applicable enterprise policy. Export/import the public certificate for clients with independent trust stores.
- Exercise the actual target API's authorization, redirects, and cookie/OAuth flows. The generic tests do not establish the Kandat API's contract.
- Check IPv6-disabled and policy-restricted machines if they are part of the deployment audience.

The local automated package check is evidence of self-contained loading and behavior, rather than proof that a clean VM or every enterprise policy has been tested. No VM/Sandbox runner is configured in the development environment. Installer, signing, automatic updates, and background-service operation are outside the first-release scope.

## Automation and measurements

`.github/workflows/windows.yml` restores/builds, requires Edge, runs the desktop/browser/transport suite, publishes, and verifies the packaged executable. It uploads test reports, rendered windows, measurements, and ZIP/checksum artifacts. This workflow has been prepared locally; a hosted GitHub Actions execution has not been observed.

`.artifacts/performance.json` records a 100-request concurrent burst across three profiles and 16 MiB upload/download integrity. The baseline requests are serial warmup measurements and are not directly comparable to concurrent latency as an overhead estimate. Heap measurements include client/test allocations. `.artifacts/ui-performance.json` confirms dispatcher messages continue processing while the view model handles 100 concurrent real requests. These are smoke measurements, not production throughput or memory guarantees.
