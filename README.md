# LocalApiProxy

A .NET Windows local reverse proxy. Save an upstream base URL and expose its HTTP APIs through an independently managed localhost listener.

Includes a native WPF desktop app, saved SQLite profiles, local HTTPS setup, live request metadata, browser CORS controls, and a command-line host. A portable self-contained Windows x64 release can be built without an installer.

```text
https://localhost:<assigned-port>/api/loans
    -> https://loan-api-dev.kandat.io/api/loans
```

## Build and test

Use Windows and the .NET 10 SDK selected in `global.json`.

```powershell
dotnet restore LocalApiProxy.slnx
dotnet build LocalApiProxy.slnx --no-restore -m:1
dotnet test LocalApiProxy.slnx --no-restore -m:1
```

Tests use real localhost sockets and temporary databases. TLS tests use a client-specific trust anchor, and one test creates/removes an app-owned certificate in the current-user Personal store. Tests never install Windows certificate trust.

## Try it

```powershell
dotnet run --project src/LocalApiProxy.App
```

1. Choose **Add proxy**, enter a name and upstream base URL, and save.
2. For HTTPS, open **Local HTTPS**, create the certificate, and explicitly choose **Trust certificate**.
3. Select the profile and choose **Start proxy**, then **Copy URL**.
4. For a browser frontend, edit **Browser access (CORS)** to add its exact origin and enable local handling.

Profiles support automatic or fixed ports, autostart, timeouts, request limits, redirect rewriting, and optional forwarded headers. Closing the window stops the listeners. A second launch activates the existing app. The CLI remains available through `src/LocalApiProxy.Cli`.

## Portable Windows release

```powershell
pwsh -NoProfile -File scripts/Publish-Release.ps1
pwsh -NoProfile -File scripts/Test-Package.ps1
```

The ZIP and SHA256 file are written under `.artifacts/releases`. Extract the entire ZIP, then open `LocalApiProxy.App.exe`. The package includes .NET 10 and native SQLite; no SDK/runtime installation is required. Settings stay in `%LocalAppData%\LocalApiProxy` when the application folder is replaced. The ZIP is unsigned; signing and an installer remain outside the planned first release.

The Windows CI workflow builds, tests with headless Edge, publishes, and checks the packaged executable. See [release verification](docs/release-verification.md) for the no-SDK PowerShell check and remaining manual acceptance checks.

For commands, HTTP-only use, backups, and limitations, see [usage](docs/usage.md), [troubleshooting](docs/troubleshooting.md), and [implementation status](docs/implementation-status.md). The [implementation plan](docs/implementation-plan.md) records the application design.
