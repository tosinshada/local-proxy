# LocalApiProxy

A .NET Windows local reverse proxy. Save an upstream base URL and expose its HTTP APIs through an independently managed localhost listener.

Includes a native WPF desktop app, saved SQLite profiles, local HTTPS setup, live request metadata, browser CORS controls, and a command-line host. Releases are packaged with Velopack as a per-user Windows x64 installer.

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

## Windows release

```powershell
pwsh -NoProfile -File scripts/Publish-Release.ps1
pwsh -NoProfile -File scripts/Test-Package.ps1
```

The first command runs the Release tests, publishes the app and CLI self-contained for win-x64, and packs them with Velopack into `Releases/`: `LocalApiProxy.Desktop-win-Setup.exe` (per-user install, no administrator rights), a portable ZIP, and the update feed. The package includes .NET 10 and native SQLite; no SDK/runtime installation is required. The app installs to `%LocalAppData%\LocalApiProxy.Desktop`; settings stay in `%LocalAppData%\LocalApiProxy` and survive reinstall and uninstall. Builds are signed with a self-signed test certificate when one is present (see [scripts/signing](scripts/signing/README.md)).

See [releasing and verifying](docs/release-verification.md) for the release steps and the remaining manual acceptance checks.

For commands, HTTP-only use, backups, and limitations, see [usage](docs/usage.md), [troubleshooting](docs/troubleshooting.md), and [implementation status](docs/implementation-status.md). The [implementation plan](docs/implementation-plan.md) records the application design.
