# Updating an installed app

Contents: how an update works · choosing a source · update code · delivering a release · channels and rollbacks · problems

The type and method names below were checked against Velopack 1.2.x for .NET. Signatures shift between versions, so confirm them against the installed package before writing code: the XML docs sit beside the DLL in `~/.nuget/packages/velopack/<version>/lib/<tfm>/Velopack.xml`.

## How an update works

1. The app makes an `UpdateManager` pointed at a source: a folder or a URL holding `releases.{channel}.json` and the `.nupkg` files it names.
2. `CheckForUpdatesAsync` reads the feed and returns `null` when nothing there is newer than the installed version.
3. `DownloadUpdatesAsync` copies the package beside the app and checks its hash against the feed. A damaged or half-copied package fails here, before anything is changed.
4. Applying hands over to `Update.exe`, which waits for the app to exit, swaps the `current` folder in `%LocalAppData%\{packId}`, and starts the new version.

Shortcuts point into that install folder at a path an update keeps, so they survive it. The app's own data survives only if it lives outside the install folder.

## Choosing a source

| Where machines get updates | Source in the app | Delivering a release |
|---|---|---|
| USB stick, or any folder | `SimpleFileSource` | Copy the output folder's contents onto the stick |
| Network share | `SimpleFileSource` with a UNC path | Copy, or `vpk upload local --path \\server\share\app` |
| Your own web server or static hosting | `SimpleWebSource` | Upload the files to the folder behind the URL |
| GitHub releases | `GithubSource` | `vpk upload github …` |
| S3, Azure Blob | `SimpleWebSource` on the bucket's public URL | `vpk upload s3 …` / `vpk upload az …` |

`new UpdateManager("<url or path>")` also works and picks a web or file source from the string. `GitlabSource`, `GiteaSource` and `VelopackFlowSource` (Velopack's hosted service) exist too.

Ask the user which applies. A machine with no network, or one that must not reach the internet, wants the folder kind. That is a first-class Velopack setup, not a workaround.

## Update code

The simplest correct shape, for an app that checks at start-up or from a menu:

```csharp
using Velopack;
using Velopack.Sources;

var manager = new UpdateManager(new SimpleWebSource("https://example.com/downloads/myapp"));

if (!manager.IsInstalled) return;          // run from the IDE or a copied folder: nothing to update

var update = await manager.CheckForUpdatesAsync();
if (update is null) return;                // already on the newest version

await manager.DownloadUpdatesAsync(update);
manager.ApplyUpdatesAndRestart(update.TargetFullRelease);
```

Points that matter in a real app:

- **`IsInstalled` first.** A debug run or a copied folder is not an installed copy, and checking for updates from one throws. Hide or disable the update UI there and say why.
- **Wrap the check and the download in a catch.** A missing folder, an unplugged stick, a corrupt feed and an offline server all surface as exceptions. Turn them into one clear message ("The update could not be read") and log the detail.
- **Ask before restarting.** `ApplyUpdatesAndRestart` exits the process immediately. If the user may have unsaved work, download in the background and apply when they agree, or use `WaitExitThenApplyUpdates(update.TargetFullRelease, silent, restart)`, which returns at once and applies after the app closes on its own.
- **Do anything risky before applying, not after.** A backup of the app's data belongs between the download and the apply. The new version's first start is where data migrations run, so a backup taken before the swap is the way back.
- **The source is fixed when the manager is made.** For a folder chosen at run time (a USB stick's drive letter), make a new `UpdateManager` for each folder.
- **Keep Velopack behind one small interface** of your own (is installed, find, prepare, apply). The update flow can then be unit-tested with a fake, and the adapter tested against real folders with `TestVelopackLocator` from `Velopack.Locators`, which makes the library behave as an installed copy of a given ID and version.
- **Show the version** somewhere in the app, from the same source the release script reads. When someone reports "the update did nothing", it is the first thing support needs.

For a folder source the only change is the source:

```csharp
var manager = new UpdateManager(new SimpleFileSource(new DirectoryInfo(@"E:\MyApp updates")));
```

For USB delivery, agree on a folder name at the root of the stick and have the app look for it on each removable drive. Do not ask staff to browse for it.

## Delivering a release

The feed and the packages belong together. Deliver the output folder's contents as a set:

- `releases.{channel}.json` and the `-full.nupkg` it names are the minimum for an update;
- `Setup.exe` is for new installs only; put it wherever people download or pick it up;
- `-delta.nupkg` files only help if the previous versions' entries are in the same feed.

For a web server or a share, upload the packages first and the `releases.{channel}.json` last, so no machine reads a feed that names a file not there yet.

`vpk upload` and `vpk download` handle the hosted sources; `dotnet vpk upload <kind> -h` lists the options for each. For deltas on a clean build machine, download the previous release into the output folder before packing:

```powershell
dotnet vpk download http --url https://example.com/downloads/myapp --outputDir Releases
```

`vpk upload local` takes `--keepMaxReleases <n>` to prune old packages from the target.

## Channels and rollbacks

- An installed copy follows the channel it was installed from. To offer a beta, pack with `--channel beta` into its own feed; those who install the beta Setup get beta updates. `UpdateOptions.ExplicitChannel` switches an installed copy to another channel from code.
- A pre-release version (`1.2.0-beta.1`) sorts below `1.2.0`, so beta testers move to the final release on their own.
- Velopack does not move to a lower version by default. To pull a bad release, the reliable fix is a new, higher version with the fix or the old code. `UpdateOptions.AllowVersionDowngrade` exists for a deliberate rollback from a feed; treat it as a design decision to raise with the user, not a default.

## Problems

| Symptom | Likely cause |
|---|---|
| The app says it is up to date, but a newer release exists | The feed at the source is stale; the channel or pack ID differs from the installed copy; or the "newer" version is not higher under SemVer (a pre-release, or `0.9.0` against `0.10.0` compared as text). |
| Check throws "not installed" | The app was started from the build output or a copied folder, not installed with Setup. |
| Download fails with a checksum or missing-file error | The feed and the package are from different builds, or the copy was cut short. Copy the whole set again. |
| `vpk pack` refuses: the main exe does not call `VelopackApp` | `VelopackApp.Build().Run()` is missing, or `--mainExe` names the wrong file. |
| `vpk pack` refuses: the version already exists | The output folder holds that version. Raise the version, or delete that version's files from the folder and its feed if it was never shipped. |
| Installer made for the wrong architecture | `--runtime` was missing or differs from the publish. |
| A window flashes, or a second copy starts, during an update | Code runs before `VelopackApp.Build().Run()` in `Main`. |
| The app updates, then starts on the old version | A shortcut or a pinned taskbar item points at a copied exe outside the install folder. |
| Data gone after uninstall or reinstall | The data folder is inside `%LocalAppData%\{packId}`. Move the data, not the pack ID, if anything is already installed. |

Velopack logs to `%LocalAppData%\velopack\` and to the install folder. Read the log before changing code: it names the step that failed.
