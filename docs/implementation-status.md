# Implementation status — milestones 1–6

Implemented 16 October 2026. Desktop and browser features are delivered, together with portable packaging and local release checks. Separate clean-VM and interactive certificate-policy acceptance remain manual release gates.

## Delivered

| Milestone | Implementation |
| --- | --- |
| 1 — foundation and spike | .NET 10 solution, centrally pinned dependencies, SDK/tool manifests, Core/Engine/Persistence/CLI projects, separate unit and integration tests, real Kestrel forwarding through a configured base-path prefix |
| 2 — proxy engine | One loopback listener per session, real automatic-port binding/retries, fixed ports, independent concurrent profiles, serialized lifecycle operations, cancellation and bounded shutdown, YARP streaming, SSE, WebSockets, HTTP/2 over local TLS, request-size limits, safe bounded metadata, local Host/Origin guard, managed-loop rejection, no upstream retries |
| 3 — HTTPS and persistence | App-owned localhost certificates and named Windows keys, explicit trust/remove operations, public certificate export, validity and trust diagnostics, SQLite/EF Core stores, schema migrations, WAL, transactional profile/origin changes, upgrade backups, incompatible-schema and abandoned-lock detection, backup/recovery guidance |
| 4 — desktop workflow | WPF/MVVM profile list/editor, duplicate warnings, start/stop/restart/all, copy/open local URLs, bounded live metadata, timeout/body/forwarding controls, autostart restoration, explicit certificate actions, settings backup, single-instance activation, drained window close |
| 5 — browser compatibility | Per-profile explicit origin/method/header policy, local preflight responses, optional credentials, exposed headers, replacement of upstream CORS headers, merged Vary, Origin checks for simple requests and WebSockets, redirect rewriting constrained to upstream origin/mount, UI guidance for cookie/local-network limits |
| 6 — release implementation and local verification | Self-contained Windows x64 WPF/CLI folder and ZIP with .NET 10.0.13/SQLite, manifest/SHA256, portable no-SDK verification script, packaged-app acceptance, real Edge tests, concurrency/transfer/UI measurements, Windows CI workflow, release checklist. Separate clean-VM certification is outstanding. |

The desktop and command-line hosts share the same engine and SQLite store. Database I/O runs on background workers; active forwarding uses an immutable settings snapshot and no database calls. A settings file is owned by one host at a time; launching the desktop twice activates the existing instance.

An encoded-slash regression found during implementation was fixed by using Kestrel's raw request target for destination construction. Canonicalized destinations must remain within the configured upstream mount.

## Validation evidence

- Release solution build: zero warnings and errors.
- Regular Release tests: 12 Core, 7 desktop, and 63 integration tests passed (82 total). The packaged-executable case runs separately through its dedicated script.
- SQLite tests cover fresh creation, persistence across reopen, transactional edits/deletes and cascades, concurrent writes, schema upgrade with retained data and backup/restore, unknown newer migration rejection, interrupted-migration lock detection, and corrupt-file preservation.
- TLS tests validate a trusted test anchor and HTTP/2 through an actual listener, reject an untrusted upstream, exercise expiry and explicit trust handling through an in-memory repository, and create/reload/remove a temporary certificate and private key in the Windows Personal store.
- Lifecycle/transport tests cover methods, auth/body/query forwarding, encoded paths, binary upload/size rejection, SSE delivery before completion, WebSocket echo, client cancellation, active-stream shutdown, concurrent starts, restart, occupied ports, port release, offline upstream startup, and request-target boundaries.
- CLI smoke check: help, profile creation/listing, certificate status, and a consistent database backup succeeded using a separate workspace database.
- Desktop tests render the workspace/editor/HTTPS/browser settings without binding errors, exercise confirmations and busy command states, and verify dispatcher heartbeats during 100 concurrent real proxy calls. Rendered PNGs and UI measurements are under `.artifacts`.
- Headless Edge passed an actual credentialed JSON POST with CORS preflight and exposed headers; an unapproved origin could not reach the upstream. Same-site localhost hostnames were used for cookies, without disabling browser security.
- Native browser-policy tests cover accepted/denied preflights, null/unapproved origins, method restrictions, credential opt-in, upstream CORS replacement, Vary preservation, WebSocket Origin rejection, and relative/external redirect boundaries.
- A read-only SQLite file rejected edits without losing the previously saved profile. The BrowserPolicy migration upgrades existing profile settings with safe default method/header lists.
- Performance smoke: 100 concurrent requests across three profiles and independently streamed 16 MiB uploads/downloads passed integrity checks. Measurements are written to `.artifacts/performance.json`; figures include test-client allocations and local test load.
- The actual packaged WPF executable loaded its runtime and SQLite from its release folder, autostarted and forwarded through a temporary HTTP profile, activated a second instance, and released the port on normal close. The test used a deliberately absent DOTNET_ROOT rather than a shared runtime.
- EF Core reported no pending model changes against the checked-in migrations.

Verification commands:

```powershell
dotnet build LocalApiProxy.slnx --no-restore -c Release -m:1
dotnet test LocalApiProxy.slnx --no-restore -c Release -m:1
pwsh -NoProfile -File scripts/Publish-Release.ps1
pwsh -NoProfile -File scripts/Test-Package.ps1
dotnet ef migrations has-pending-model-changes --project src/LocalApiProxy.Persistence
```

## Remaining scope and practical limits

- Separate clean-Windows-VM validation and actual interactive trust/refusal/enterprise policy checks remain manual. The ZIP includes a no-SDK verification script and [release checklist](release-verification.md). No VM/Sandbox runner is available here, so local package loading is not reported as clean-VM certification.
- The Windows CI workflow is checked in and its component commands have run locally; a hosted GitHub Actions run has not been observed.
- No requests were sent to the loan API. Its authentication flows and endpoint behavior remain unverified.
- No Windows trust was installed during implementation. Actual Windows trust prompts, user refusal, enterprise policy, and clients with independent trust stores still need manual validation on a target machine. Automated trust-path tests use a repository abstraction and client-specific test anchor.
- IPv6-disabled systems, actual disk exhaustion, enterprise-policy folders, and abrupt process termination during a real migration were not induced. Read-only storage and recovery detection/data preservation are covered using controlled database states.
- Cookie domain rewriting, automatic OAuth acquisition, mTLS, integrated authentication, corporate forward proxies, and generic response-body rewriting are outside this stage.
- The workspace now has user-created Git metadata. No commit, PR, or upload was created for this implementation.
