---
name: velopack-packaging
description: Package a Windows desktop application with Velopack (vpk) into a Setup.exe installer plus an update feed, optionally sign it with a self-signed code-signing certificate, and ship later versions as updates. Covers wiring Velopack into the app, pinning vpk, the publish-and-pack script, creating, using, trusting and renewing a self-signed certificate, checking the signature, choosing where updates come from (folder, USB stick, network share, web server, GitHub), and smoke-testing an update from one version to the next. Use it whenever the user wants an installer or Setup.exe for a .NET, WPF, WinForms, Avalonia or other desktop app, mentions Velopack, vpk, Squirrel or auto-update, asks to sign a build without buying a certificate, sees "Unknown publisher" or SmartScreen on their installer, needs to renew or replace a signing certificate, or wants to release a new version to machines that already have the app. Not for MSIX or Store packaging, and not for a project that already has its own release skill or script when the user only wants to run it.
---

# Package a desktop app with Velopack

Velopack turns a folder of published application files into two things: a `Setup.exe` that installs the app per user with no administrator rights, and an update feed (a `releases.{channel}.json` file beside `.nupkg` packages) that an installed copy reads to update itself. `vpk` is the command-line tool that builds both.

This skill sets that up in a project, or repairs and extends a setup that is already there. The work has four parts, and a request usually needs only some of them:

1. **Integrate**: make the app Velopack-aware and give it a way to update.
2. **Package**: publish, pack, and get a `Setup.exe` and a feed.
3. **Sign** (optional): with a self-signed certificate, or a real one.
4. **Update**: release a later version and get it onto installed machines.

Start by finding out what exists, then do the parts the user asked for.

## Look before changing anything

Find out, from the repository:

- the app's project file, its target framework, and whether it sets `RuntimeIdentifier` and `SelfContained`;
- where the version comes from (`<Version>` in the project file or `Directory.Build.props`, a `version.json`, a tag);
- whether Velopack is already referenced, whether `VelopackApp.Build().Run()` is already called, and whether a tool manifest (`.config/dotnet-tools.json`) already pins `vpk`;
- whether a release script, signing folder or release documentation already exists. If one does, extend it instead of adding a second one beside it, and keep its pack ID.

Then settle the decisions that cannot be changed cheaply later. Ask the user when the repository does not answer them:

| Decision | Why it is hard to change |
|---|---|
| **Pack ID** (`--packId`) | An installed copy only updates to packages with the same ID, and the ID names the install folder, `%LocalAppData%\{packId}`. Changing it later strands every installed copy. |
| **Where the app keeps its data** | Uninstall deletes `%LocalAppData%\{packId}`. If the app also stores its database or settings in a folder of that name, uninstalling destroys them. Give the pack ID a name the data folder does not use, e.g. `Contoso.App` when data lives in `%LocalAppData%\Contoso`. |
| **Channel** (`--channel`, default `win`) | An installed copy follows the channel it was installed from. Use one channel unless the user wants beta and stable side by side. |
| **Runtime** (`--runtime`, e.g. `win-x64`) | Must match what `dotnet publish` produced. Without it vpk can guess wrong. |
| **Update source** | Decides what the app's update code looks like. See [references/updates.md](references/updates.md). |

## 1. Integrate Velopack into the app

Add the `Velopack` NuGet package to the app (or to the project that will hold the update code).

Make `VelopackApp.Build().Run();` the first statement of `Main`, before any window, single-instance mutex, logging start-up or dependency injection. During install, update and uninstall, Velopack starts the app with `--veloapp-*` arguments, and `Run()` handles those and exits. Anything that runs first also runs in those short-lived hook processes: a mutex check would hand off to the running copy and return, and a window would flash up during an update. A WPF app needs an explicit `Main` for this (set `App.xaml`'s build action to `Page`, or add a `Program.cs` with `[STAThread] static void Main`), because the generated one cannot be edited.

`vpk pack` checks that the main executable calls `VelopackApp`, and refuses to pack when it does not. That check is a useful safety net; do not switch it off with `--skipVeloAppCheck` to get past an error.

For the update code, read [references/updates.md](references/updates.md). It has the pattern for each kind of source and the points that go wrong (not installed, nothing newer, unreadable feed).

Pin `vpk` as a local tool at the **same version as the NuGet package**, so the tool that writes a package and the library that reads it always agree, and a fresh clone builds the same installer:

```powershell
dotnet new tool-manifest   # only if .config/dotnet-tools.json does not exist
dotnet tool install vpk --version <same version as the Velopack package>
```

From then on it runs as `dotnet vpk`, after `dotnet tool restore`. Read the real option list with `dotnet vpk pack -h` (`-H` shows hidden options and the `VPK_*` environment variable for each one). Options change between versions, so trust that output over memory, including over this skill.

## 2. Package

Copy [scripts/Publish-VelopackRelease.ps1](scripts/Publish-VelopackRelease.ps1) into the project (usually `build/release.ps1`) and adapt it, so releases do not depend on this skill being installed. It:

1. restores the pinned `vpk`;
2. reads the version from the build unless `-Version` is given;
3. decides the signing before the slow steps, so a missing password stops it at once;
4. runs `dotnet publish` into `artifacts/publish/{version}`;
5. runs `vpk pack` into the output folder.

A typical call while adapting it:

```powershell
pwsh build/release.ps1 -Project src/MyApp/MyApp.csproj -PackId Contoso.MyApp -MainExe MyApp.exe -Title "My App" -Authors "Contoso"
```

Once the values are settled, turn them into the script's parameter defaults, so a release is `pwsh build/release.ps1` with nothing to remember or mistype. The pack ID in particular should be written once, in the script, with a comment saying it is frozen.

Things to decide while adapting:

- **Self-contained or not.** Self-contained (the script's default) ships the .NET runtime inside the package: bigger, but the target machine needs nothing and no network. Framework-dependent is smaller but then pass `--framework` (for example `net10-x64-desktop`) so Setup installs the runtime, which needs a network on the target machine.
- **Shortcuts.** `--shortcuts` takes `Desktop`, `StartMenuRoot`, `StartMenu`, `Startup`. `Startup` gives start-at-sign-in with no code.
- **Deltas.** vpk builds a small delta package when the previous release's `.nupkg` is in the output folder. That is why the script packs every version into one folder and does not clear it. For apps delivered whole on a USB stick or a share, deltas buy little: pass `-Delta None` and use a folder per version if that is tidier.
- **Git.** The output folder and `artifacts/` are build output. Check they are ignored; the stock Visual Studio `.gitignore` already ignores `Releases/`, `artifacts/` and `*.nupkg`.

After packing, check the output folder. A release needs all of these, and a missing one means the pack failed even if the exit code looked fine:

| File | What it is |
|---|---|
| `{packId}-win-Setup.exe` | The installer. It carries its package inside, so it can be renamed and handed out alone. |
| `{packId}-{version}-full.nupkg` | The full package an update downloads. |
| `{packId}-{version}-delta.nupkg` | Only when deltas are on and a previous version was present. |
| `releases.{channel}.json` | The feed. The app reads this to find updates. |
| `assets.{channel}.json`, `RELEASES` | Upload bookkeeping and the legacy feed. Keep them with the rest. |
| `{packId}-win-Portable.zip` | A no-install copy, unless `--noPortable`. |

## 3. Sign (optional)

Ask which of these the user wants, if they have not said:

- **Unsigned.** Works. Windows shows "Unknown publisher" and SmartScreen warns.
- **Self-signed.** Proves the signing pipeline end to end and lets machines *you control* trust your builds. On any other machine it looks the same as unsigned. Read [references/signing.md](references/signing.md) before setting this up: it covers what a self-signed certificate does and does not buy, trusting it, and the risk of doing so.
- **A real certificate** (OV or EV on a token or cloud HSM, or Azure Trusted Signing). The script needs no change: set `VPK_SIGN_PARAMS` to the signtool parameters, or use `--azureTrustedSignFile`.

To create a self-signed certificate:

```powershell
pwsh <skill>/scripts/New-SelfSignedCodeSigningCert.ps1 -Subject "CN=Contoso (TEST)" -OutputDir build/signing
```

It writes a `.pfx` (certificate and private key), a `.cer` (public part) and, when it generated the password, a `secrets.json` holding it. It touches no certificate store and trusts nothing. Copy the script into the project's signing folder if the team will need to recreate the certificate later.

**The `.pfx` and `secrets.json` must never be committed.** Before creating them, add the signing folder to `.gitignore` with an exception for the script and a README, then confirm with `git check-ignore -v build/signing/<name>.pfx`. A leaked key lets anyone sign software as the user.

Then pass the certificate to the release script with `-PfxPath build/signing/<name>.pfx`. It picks the signing in this order, which keeps the move to a real certificate a one-variable change:

1. `VPK_SIGN_PARAMS` is already set: it wins, untouched.
2. `-PfxPath` is given: signs with it. The password comes from the environment variable named by `-PfxPasswordVariable` (default `SIGN_PFX_PASSWORD`), or else from `secrets.json` beside the pfx.
3. Neither: prints `UNSIGNED` and packs unsigned.

vpk signs with a signtool it bundles, so nothing needs installing. It signs `Setup.exe`, `Update.exe` and the app's own binaries.

Handle the password as a secret throughout: do not print it, echo `VPK_SIGN_PARAMS`, or paste the contents of `secrets.json` into the conversation. The scripts never print it.

Check the result and report it in plain words:

```powershell
Get-AuthenticodeSignature "<output folder>\<packId>-win-Setup.exe" | Format-List Status, StatusMessage, SignerCertificate
```

- `NotSigned`: say plainly that the build is unsigned.
- `UnknownError` with "terminated in a root certificate which is not trusted", and the signer is the self-signed subject: correctly signed with a certificate this machine does not trust. This is the expected result for a self-signed certificate, not a failure.
- `Valid`: signed, and this machine trusts the signer. Name the signer.
- `HashMismatch`: the file was changed after signing. Rebuild; do not ship it.

## 4. Release an update

An update is just a later release that installed copies can find. For it to be accepted:

- the version is **higher** under SemVer 2 than what is installed (`0.10.0` is newer than `0.9.0`; `1.0.0-beta.1` is older than `1.0.0`). Velopack ignores an equal or lower version unless downgrades are explicitly allowed;
- the pack ID, channel and runtime are the same as the installed copy's;
- the feed file and the full package arrive together. The feed names the package and its hash, so copying one without the other gives "update could not be read" on the target.

Steps:

1. Bump the version at its one source.
2. If deltas are on and the previous release is not in the output folder (a fresh clone, a CI runner), fetch it first with `dotnet vpk download <source> ...`, so vpk can build the delta.
3. Run the release script.
4. Deliver the **whole output folder's contents** to the update source: copy to the USB stick or share, or `dotnet vpk upload <source> ...` for GitHub, S3, Azure or a local path. See [references/updates.md](references/updates.md).

### Smoke-test the update before shipping it

Packaging mistakes show up only on an installed copy, so test the real path once per setup, and again after changing the pack ID, signing, or update code:

1. Build version N and install it: run `Setup.exe` (`--silent` skips the dialogs).
2. Build N+1 (a throwaway version is fine: `-Version` on the script, without committing anything).
3. Point the installed app at the N+1 feed and update the way a user would.
4. Confirm the app restarts on N+1, its shortcuts still start it, and its data survived.

If something fails, Velopack's own logs are in `%LocalAppData%\velopack\` and in the install folder, `%LocalAppData%\{packId}`. Read them before guessing.

Running a throwaway build leaves an installed app and an N+1 feed on the machine. Tell the user, and note that a test machine left on a throwaway N+1 will refuse a real release with a lower number.

## Renewing or replacing the self-signed certificate

See "Renewal" in [references/signing.md](references/signing.md). In short: recreate it with `-Force` when it nears expiry or the key may have leaked; builds already signed keep their old signature; and every machine that trusted the old certificate must be given the new `.cer`, because a new certificate is a different certificate even with the same subject.

## Report

Finish by telling the user:

- what was set up or changed, with the files;
- the full path of the output folder and what is in it, with sizes;
- the signing result in one line, in the plain words above;
- how to release the next version (the one command) and how updates reach installed machines;
- anything they must do by hand or should know: trust decisions, a smoke test not run, secrets that were created and where they are kept, a throwaway build left installed.
