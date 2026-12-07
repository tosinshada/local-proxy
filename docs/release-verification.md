# Releasing and verifying

Local API Proxy is packaged with [Velopack](https://velopack.io). A release is a per-user `Setup.exe` (no administrator rights), a no-install portable ZIP, and an update feed, all built by `scripts/Publish-Release.ps1`.

## Build a release

```powershell
pwsh -NoProfile -File scripts/Publish-Release.ps1
```

The script:

1. restores the pinned tools (`vpk` is pinned in `dotnet-tools.json` at the same version as the `Velopack` package in `Directory.Packages.props`; keep the two in step);
2. reads the version from `<Version>` in `src/LocalApiProxy.App/LocalApiProxy.App.csproj`;
3. signs with `scripts/signing/codesign-test.pfx` when it exists (see [scripts/signing/README.md](../scripts/signing/README.md)), otherwise prints `UNSIGNED`;
4. runs the Release test suite (`-SkipTests` only when it has already passed for the same source);
5. publishes the WPF app and the CLI, self-contained for win-x64 with bundled .NET 10.0.13 and SQLite, into `artifacts/publish/{version}`;
6. packs that folder with `vpk` into `Releases/`.

`Releases/` is never cleared: `vpk` builds a delta package from the previous release it finds there, and refuses to pack a version that already exists. Both `Releases/` and `artifacts/` are ignored by Git.

| File in `Releases/` | What it is |
|---|---|
| `LocalApiProxy.Desktop-win-Setup.exe` | The installer. Carries its package inside, so it can be handed out alone. |
| `LocalApiProxy.Desktop-win-Portable.zip` | A no-install copy. |
| `LocalApiProxy.Desktop-{version}-full.nupkg` | The full package an update downloads. |
| `LocalApiProxy.Desktop-{version}-delta.nupkg` | Only when a previous release was in the folder. |
| `releases.win.json`, `assets.win.json`, `RELEASES` | The update feed and its bookkeeping. Keep them with the packages. |

### Fixed values

- **Pack ID `LocalApiProxy.Desktop` is frozen.** Installed copies only update to the same ID, and it names the install folder, `%LocalAppData%\LocalApiProxy.Desktop`. It must differ from the data folder, `%LocalAppData%\LocalApiProxy`, because uninstalling deletes the install folder. Uninstalling therefore leaves saved profiles, certificates and backups in place.
- **Channel** `win`, **runtime** `win-x64`, shortcuts on the Desktop and Start menu.

## Release the next version

1. Raise `<Version>` in `src/LocalApiProxy.App/LocalApiProxy.App.csproj`. It must be higher under SemVer than what is installed.
2. Run `pwsh -NoProfile -File scripts/Publish-Release.ps1`.
3. Hand out the new `Setup.exe`. Running it over an installed copy upgrades it in place.

The app does not check for updates yet. To add automatic updates, choose where installed copies should look (a folder or network share, a web server, or GitHub Releases), add an `UpdateManager` check to the app, and deliver the whole contents of `Releases/` there, packages first and `releases.win.json` last.

## Check the packaged app

```powershell
pwsh -NoProfile -File scripts/Test-Package.ps1
```

It runs the packaged-app acceptance test against `artifacts/publish/{version}`, the same files `vpk` packed. It launches the real app against a controlled upstream, checks that the runtime and SQLite load from the package, verifies autostart and forwarding, activates a second instance, closes normally, and confirms the port is released. A report is written to `.artifacts/package-validation.json`.

## Manual acceptance still needed on a separate Windows machine

- Install `Setup.exe` on a Windows 11 x64 machine without .NET, as a standard user. Check the Start menu and Desktop shortcuts, that settings persist across reinstall and uninstall, and that **Apps > Installed apps** lists and removes it.
- Open the desktop app normally, add/edit/delete a profile, copy its endpoint, and verify window resizing, keyboard navigation, and the recent-request display.
- Create a localhost certificate, verify its displayed identity, explicitly trust it, and call an HTTPS profile using the intended browser/API client. Also test declining trust and any applicable enterprise policy. Export/import the public certificate for clients with independent trust stores.
- Exercise the actual target API's authorization, redirects, and cookie/OAuth flows. The generic tests do not establish the Kandat API's contract.
- Check IPv6-disabled and policy-restricted machines if they are part of the deployment audience.

The local automated package check is evidence of self-contained loading and behavior, rather than proof that a clean VM or every enterprise policy has been tested. No VM/Sandbox runner is configured in the development environment.

## Measurements

`.artifacts/performance.json` records a 100-request concurrent burst across three profiles and 16 MiB upload/download integrity. The baseline requests are serial warmup measurements and are not directly comparable to concurrent latency as an overhead estimate. Heap measurements include client/test allocations. `.artifacts/ui-performance.json` confirms dispatcher messages continue processing while the view model handles 100 concurrent real requests. These are smoke measurements, not production throughput or memory guarantees.
