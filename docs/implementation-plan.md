# Windows Local API Proxy — implementation plan

Status: milestones 1–5 and milestone 6 release tooling/local validation implemented on 16 October 2026. Separate clean-VM and interactive trust-policy acceptance are outstanding. See [implementation status](implementation-status.md) for delivered scope, evidence, and remaining release gates. Prepared 16 October 2026.

## 1. Intended outcome

Build a Windows desktop application where a user enters an upstream HTTP or HTTPS base URL, starts a proxy, and receives a working localhost URL on an available port.

Example:

```text
Configured upstream: https://loan-api-dev.kandat.io
Assigned endpoint:   https://localhost:12490

GET  https://localhost:12490/api/loans?status=pending
  -> https://loan-api-dev.kandat.io/api/loans?status=pending

POST https://localhost:12490/api/loans
  -> https://loan-api-dev.kandat.io/api/loans
     with the supplied authorization, content type, and request body
```

The port in this example is illustrative. Automatic selection returns the port actually bound. A requested fixed port such as `12490` is also supported, subject to availability.

The application forwards arbitrary API paths under the configured base URL. It does not need to discover endpoints or generate controllers for each API. Existing upstream authentication and authorization still apply.

## 2. Starting point and proposed defaults

The workspace is empty and is not currently a Git repository. .NET SDK 10.0.401 and the .NET 10 Windows Desktop and ASP.NET Core runtimes were detected. No existing application, API contract, or build pipeline needs to be preserved. The upstream example has not been called; its routes, authentication, and behavior remain unverified.

Proposed defaults for review:

| Decision | Recommendation | Reason |
| --- | --- | --- |
| Runtime | .NET 10 LTS; pin an installed compatible SDK and package versions when implementation starts | Supported baseline already installed locally |
| Desktop framework | WPF with MVVM | Native Windows UI with straightforward .NET integration |
| Initial platform | Windows 11 x64 | A focused first release; add ARM64 or other supported Windows versions after validation |
| Proxy server | Embedded ASP.NET Core Kestrel | Hosts HTTP/S listeners inside the desktop process |
| Forwarding library | YARP `IHttpForwarder` from `Yarp.ReverseProxy` | Provides proxy transport mechanics without needing load balancing or configuration discovery |
| Session model | One independently managed listener and upstream per running profile | Each upstream has its own copyable localhost endpoint and lifecycle |
| Local protocol | HTTPS by default; HTTP as an explicit profile option | Matches the requested example while accommodating clients that do not need HTTPS |
| Port mode | Automatic, with reuse of the previous port when possible | Convenient first setup and less client reconfiguration after restart |
| Persistence | SQLite with EF Core 10 under `%LocalAppData%\LocalApiProxy\local-api-proxy.db` | Relational storage and versioned migrations support future features without a database service |
| Distribution | Self-contained `win-x64` folder/ZIP for the first release | Users can run it without installing an SDK or runtime |

.NET 10 is an LTS release supported into November 2028. [Microsoft support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core). WPF is a Windows desktop UI framework. [WPF overview](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/overview/).

These are planning recommendations, not completed implementation decisions.

## 3. First-release scope

### Included

- Add, edit, remove, and save named upstream profiles.
- Run multiple profiles concurrently, each with a separate local port.
- Start, stop, and restart a profile; start or stop all profiles.
- Copy the actual local base URL and optionally open it in a browser.
- Forward standard HTTP API methods, custom method tokens where supported, query strings, headers, and bodies.
- Support JSON, form data, multipart uploads, binary downloads, streamed responses, server-sent events, and WebSockets.
- Preserve upstream status codes and error responses.
- Provide local HTTPS certificate setup, trust status, expiry visibility, and repair guidance.
- Provide request metadata, latency, status codes, and actionable transport errors.
- Restore saved profiles on launch. Default to stopped; autostart is an explicit per-profile setting.
- Support browser frontends through an optional local CORS configuration with explicit allowed origins.

### Deferred

- Windows service operation, background operation after application exit, tray integration, and launch at sign-in.
- Request editing, replay, body capture, mocking, and traffic interception for other applications.
- Automatic API discovery, Swagger aggregation, and OpenAPI generation for unknown upstreams.
- Automatic OAuth login, token refresh, Windows integrated authentication, and upstream client certificates.
- Generic HTML/JSON response rewriting to replace embedded URLs.
- gRPC certification, HTTP/3, arbitrary TCP tunnels, and HTTP `CONNECT` proxying.
- Installer, code signing, automatic updates, ARM64 packaging, and remote/LAN access.

The first release is an HTTP reverse proxy. It cannot guarantee that every application protocol or browser login flow will work unchanged when its hostname changes.

## 4. User experience

### Main window

A profile list shows name, upstream base URL, local URL, state, and recent request/error counts. Selecting a profile opens its settings and a bounded request log.

Primary actions: **Add**, **Start**, **Stop**, **Restart**, **Copy local URL**, and **Delete**.

The Add/Edit form contains:

- Profile name and upstream base URL.
- Local HTTPS/HTTP selection.
- Automatic or fixed port.
- Autostart checkbox, initially off.
- Advanced settings: timeouts, maximum request size, CORS origins, and redirect handling.

Changing a running profile requires a stop/restart operation. The UI explains the interruption before applying the change. Duplicate profile names are allowed if IDs remain distinct, but the UI warns about duplicate upstream definitions.

### Normal workflow

1. Launch the application.
2. Add `https://loan-api-dev.kandat.io` as a profile.
3. Complete local HTTPS setup if this is the first HTTPS profile.
4. Click Start.
5. Wait for the listener to bind successfully.
6. Copy the displayed URL, for example `https://localhost:12490`.
7. Use that base URL in an API client, curl, an application, or an approved browser frontend.
8. Inspect requests and stop the profile when finished.

No upstream request is necessary to start a listener. A root URL may legitimately return 401, 403, or 404, so those responses must not mark the proxy as broken. Show local listener status separately from the outcome of upstream requests. An optional connection check must be explicitly invoked and described as a network/TLS check, not proof that all APIs work.

## 5. Architecture and responsibilities

```mermaid
flowchart LR
    UI[WPF desktop UI] --> Manager[Proxy session manager]
    Manager --> Store[SQLite persistence services]
    Store --> DB[(Local SQLite database)]
    Manager --> Certs[Local certificate manager]
    Manager --> Listener[Kestrel listener per session]
    Client[API client / application / browser] -->|localhost HTTP or HTTPS| Listener
    Listener --> Guard[Host and browser-origin checks]
    Guard --> Forwarder[YARP IHttpForwarder]
    Forwarder -->|Configured upstream only| API[Upstream API]
    Listener --> Events[Bounded request events]
    Events --> UI
```

Suggested solution structure:

```text
LocalApiProxy.slnx
src/
  LocalApiProxy.App/              WPF views, view models, application composition
  LocalApiProxy.Core/             Profiles, settings, state model, validation
  LocalApiProxy.Engine/           Kestrel sessions, YARP, transforms, certificates
  LocalApiProxy.Persistence/      EF Core SQLite context, mappings, migrations, stores
tests/
  LocalApiProxy.Core.Tests/       URL and settings rules
  LocalApiProxy.IntegrationTests/ Real listeners and controlled upstream scenarios
docs/
  implementation-plan.md
  usage.md
  troubleshooting.md
```

Key components:

| Component | Responsibility |
| --- | --- |
| `ProxySessionManager` | Coordinate sessions, serialize lifecycle changes, publish state |
| `ProxySession` | Own one listener, cancellation scope, transport resources, and runtime endpoint |
| `ProxyForwarder` | Forward requests through a reusable `HttpMessageInvoker` |
| `DestinationBuilder` | Append request paths to the configured upstream prefix correctly |
| `ProxyTransformer` | Apply the documented Host, forwarded-header, and redirect policies |
| `LocalCertificateManager` | Create/find the app-owned certificate and manage explicit trust setup |
| `ProfileStore` | Load and transactionally save profiles and their allowed origins |
| `AppDbContext` / `DatabaseInitializer` | Map SQLite entities, apply migrations, and coordinate database backup/recovery |
| `RequestEventSink` | Produce bounded, redacted metadata for the UI |

Keep server work asynchronous and off the WPF dispatcher. Batch UI log updates so high request volume does not freeze the window. Do not expose a separate localhost management API: the desktop UI calls application services directly.

YARP direct forwarding provides the incoming-to-outgoing request adapter, streaming support, and forwarding error information. Routing and session management remain application responsibilities. [YARP direct forwarding](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/yarp/direct-forwarding?view=aspnetcore-10.0).

## 6. URL and forwarding contract

### Accepted upstreams

- Absolute `http://` and `https://` URLs, including explicit ports and optional path prefixes.
- Reject unsupported schemes, missing hosts, embedded username/password, query strings, and fragments in the configured base URL.
- Normalize the mount prefix once and display it clearly.
- Permit private-network upstreams for development. Reject direct self-targeting and cycles between managed local sessions; record a remaining limitation for aliases or external proxies that create indirect loops.
- A request cannot change its configured upstream through a query parameter, header, absolute request target, or path beginning with `//`.

### Path mapping

| Configured upstream | Incoming local request | Destination |
| --- | --- | --- |
| `https://api.example.com` | `/loans?id=4` | `https://api.example.com/loans?id=4` |
| `https://api.example.com/v1` | `/loans?id=4` | `https://api.example.com/v1/loans?id=4` |
| `https://api.example.com/v1/` | `/` | `https://api.example.com/v1/` |

Do not use naive URI resolution that drops `/v1` when the incoming path starts with `/`. Test repeated query parameters, empty values, trailing slashes, Unicode, and percent-encoded characters. Do not decode/re-encode query strings unnecessarily. Verify encoded slash behavior against the server/URI stack and document normalization limits rather than promising byte-for-byte preservation of the entire request target.

### Request and response rules

- Preserve method, content type, body bytes, and ordinary end-to-end headers. Support HEAD and responses without bodies correctly.
- Set outbound Host and TLS hostname from the destination; do not forward `Host: localhost:12490` upstream.
- Leave request `Origin` and `Referer` unchanged by default. Authentication or CSRF requirements tied to those headers may require upstream configuration.
- Strip client-supplied `Forwarded` and `X-Forwarded-*` by default. Add generated values only if a profile explicitly enables them; do not trust local clients to supply these values.
- Let YARP handle connection-specific header filtering and protocol framing. Do not manually copy every transport header.
- Disable automatic redirects, decompression, and the handler cookie jar. Use a reusable transport per session, with disposal on shutdown.
- Stream request and response bodies; never buffer entire uploads/downloads for logging.
- Preserve upstream 4xx/5xx statuses and bodies. Distinguish them from failures generated locally.
- Do not retry upstream calls automatically: replaying a payment or loan creation request could duplicate work.
- Forward all application paths, including `/`, `/health`, and `/swagger`. Reserve no upstream path for application management.
- Use normal OS server-certificate validation for outbound HTTPS. Do not add an ignore-certificate-errors option in the first release.

Headers that contain URLs or cookie domains need deliberate handling when a hostname changes. [YARP header guidelines](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/yarp/header-guidelines?view=aspnetcore-10.0).

### Redirects and authentication limits

Default redirect policy: return the upstream redirect and Location header unchanged. Offer an opt-in “Keep upstream redirects local” setting: rewrite only destinations on the configured upstream origin and within its configured path prefix. Strip that prefix when constructing the equivalent local URL. Cover absolute and relative references with tests. Leave external destinations unchanged and never follow redirects inside the proxy.

Authorization headers and API keys supplied by the caller pass through. The application does not store credentials or acquire tokens in v1. Authentication failures remain upstream responses.

Cookie and Set-Cookie headers pass through without a shared application cookie jar. Browser cookies scoped to the upstream domain will not automatically become localhost cookies. No automatic domain/path rewrite is promised in v1. Host-only localhost cookies can also collide across profiles because cookies are not isolated by port. Use separate client cookie jars/browser profiles for cookie-based testing until an isolated-hostname design is added. [RFC 6265, cookie isolation limits](https://www.rfc-editor.org/rfc/rfc6265.html#section-8.5).

OAuth redirect URI registration, signed request URLs, absolute links in payloads, mTLS, and integrated authentication may require dedicated follow-up features. This does not prevent ordinary bearer-token and API-key endpoints from being forwarded.

## 7. Local listeners, ports, and lifecycle

### Port selection

Bind only loopback interfaces, covering IPv4 and IPv6 where available. Never use wildcard or LAN listeners.

For Automatic mode:

1. Try the last successfully used port, if present.
2. Otherwise choose a candidate from a documented high-port range, initially `49152–65535`.
3. Attempt to start the actual Kestrel listener at that port using localhost binding.
4. On address conflicts or excluded-port failures, dispose the failed host and try another candidate, up to a bounded limit such as 20 attempts.
5. Publish the URL and persist the last port only after successful binding.

For Fixed mode, try only the requested valid port and report a clear conflict error. Offer switching to Automatic; never silently change a fixed endpoint.

This avoids a “check port, close socket, bind later” race. Port `0` works for direct IP binding, but Kestrel does not support dynamic port binding through `ListenLocalhost`. The initial design therefore uses real bind attempts with retries to support the same port on both localhost address families. [Kestrel endpoint configuration](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/kestrel/endpoints?view=aspnetcore-10.0).

Test IPv6-disabled machines and report which interfaces actually bound. Ignore unrelated `ASPNETCORE_URLS` and endpoint configuration so an environment variable cannot accidentally expose the application on the network.

### State and cleanup

States: `Stopped`, `Starting`, `Running`, `Stopping`, `Faulted`. Treat upstream failures as request outcomes rather than listener state changes.

- Serialize start/stop/restart per session; disable conflicting UI commands.
- Permit independent sessions to start or stop without affecting others.
- On Stop, stop accepting requests and allow a short drain period, initially five seconds, before cancelling remaining work.
- Close WebSockets and streams during shutdown; release ports, handlers, timers, and subscriptions.
- On application exit, stop all listeners. Abrupt termination releases sockets through the OS; persisted profiles are restored on the next launch.
- Use a per-user single-instance mechanism so a second launch activates the existing window rather than duplicating autostart profiles.

Initial configurable limits: 10-second connection timeout, 120-second forwarding inactivity timeout, and 100 MiB request-body limit. Explain that inactivity differs from total duration; healthy streams may run longer. Validate large-upload and streaming settings during integration testing.

## 8. HTTPS setup and certificate lifecycle

Treat local TLS and upstream TLS as separate connections.

For the distributed app, create an app-owned self-signed server certificate for `localhost` using .NET certificate APIs. Store its private key in the current user's Windows certificate/key store. Identify it by an app-owned marker and recorded thumbprint. The certificate needs Server Authentication usage and a localhost DNS SAN; include loopback IP SANs if IP-address URLs are supported.

The first-run flow explains the certificate, shows its identity/expiry, and offers **Trust local HTTPS certificate**. Trust installation is a deliberate user action and may display a Windows prompt. Trust only the app certificate; do not create a general signing authority. Never embed a shared private key in the application package.

Show missing, expired, untrusted, and policy-blocked states separately. Reuse a valid certificate across ports. Renew before expiry with an explicit trust update when required; do not delete unrelated localhost certificates. Provide removal instructions and an in-app action that targets only certificates created by this app.

If trust is declined or blocked, HTTPS is not advertised as ready. Offer explicitly selecting HTTP or importing the public certificate into a client-specific trust store. Do not recommend disabling client verification as the normal solution.

Developers can use the ASP.NET Core development certificate during early development, but packaged users must not depend on `dotnet dev-certs` or an installed SDK. Some clients use their own trust stores, so verify browser, curl, and other API client behavior individually. [Microsoft HTTPS guidance](https://learn.microsoft.com/en-us/aspnet/core/security/enforcing-ssl?view=aspnetcore-10.0).

## 9. Browser access and local boundaries

Ordinary native HTTP clients do not require CORS. Browser frontends may need it.

Default browser policy: reject requests carrying an Origin that is not the exact local origin or an explicit profile allowlist entry. This is an application-level rejection before forwarding, including simple requests and WebSocket handshakes; merely omitting CORS headers would not prevent all upstream side effects.

An optional “Local browser access” mode allows configured origins, such as `http://localhost:5173`, and handles valid preflights locally. Define allowed methods, request headers, exposed response headers, and optional credential support. Replace upstream CORS response headers when this mode is enabled so the response has one coherent policy. Preserve `Vary` correctly.

Do not combine wildcard origins with credentials. Handle null origins and browser local-network permission failures with clear diagnostics. CORS is browser behavior, not authentication; local software can still call a loopback listener. [ASP.NET Core CORS guidance](https://learn.microsoft.com/en-us/aspnet/core/security/cors?view=aspnetcore-10.0).

Accept only the expected local Host values and bound port. This guards against requests addressed through unrelated hostnames. Keep configuration changes inside the desktop UI. Do not expose profile creation or arbitrary target selection through the proxy listener.

## 10. Persistence, logging, and errors

### SQLite storage and schema

Use SQLite through `Microsoft.EntityFrameworkCore.Sqlite`, with EF Core 10 package versions pinned consistently. Store the database at `%LocalAppData%\LocalApiProxy\local-api-proxy.db`, outside the installation directory, so application updates preserve user data. Bundle the SQLite native dependencies in the self-contained release; no database server or separate SQLite installation is required. [EF Core SQLite provider](https://learn.microsoft.com/en-us/ef/core/providers/sqlite/).

Initial tables:

| Table | Purpose and important fields |
| --- | --- |
| `ProxyProfiles` | ID, name, normalized upstream, protocol, port mode, preferred/last port, autostart, timeouts, request-size limit, redirect mode, forwarded-header option, CORS mode/credential option, creation/update timestamps |
| `ProfileAllowedOrigins` | Profile foreign key and normalized allowed origin; unique per profile/origin, cascade delete with the profile |
| `AppSettings` | Typed single-row application settings and app-owned certificate thumbprint/reference; do not duplicate OS certificate trust status |
| `__EFMigrationsHistory` | EF-managed record of applied schema migrations |

Store IDs consistently as GUID text, timestamps in UTC, and limits/durations in explicitly named integer units. Enforce foreign keys, required fields, valid ranges, and unique profile/origin pairs. Continue validating URL and business rules in application code. Keep searchable settings in typed columns rather than placing whole profiles in JSON or an untyped key/value table.

The Core project owns storage interfaces; the Persistence project implements them. Keep EF entities and `DbContext` out of WPF views and the forwarding engine. Read committed settings into immutable session configuration when a listener starts. Actual listener state, active connections, counters, and the current bound endpoint remain in memory; a saved last port is only a preference for the next start. No database read or write belongs in the per-request forwarding path.

### Transactions, concurrency, and upgrades

- Save a profile and its origin entries in one transaction. Report save failures clearly and do not display unsaved edits as committed settings.
- Use short-lived contexts per operation, created through a context factory; never share one context among UI and session tasks. Run storage work on a background worker, with serialized writes and bounded lock/busy handling.
- Use write-ahead logging and short transactions. SQLite still serializes writers; WAL is not permission to write request events synchronously. Microsoft.Data.Sqlite's async methods execute synchronously, so using `await` alone does not keep database work off the WPF dispatcher. [SQLite async limitations](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/async).
- Check in an initial migration and subsequent migrations with the code. Apply pending migrations after acquiring the per-user single-instance lock and before loading profiles or starting autostart listeners. Use migrations consistently; do not mix `EnsureCreated` with a migrations-based database.
- Back up an existing database before upgrades using a SQLite-aware backup operation such as `SqliteConnection.BackupDatabase`. Do not copy only a live `.db` file while WAL writes may be outstanding. [SQLite backup API](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/backup).
- If an upgrade fails, preserve the database and backup, show recovery guidance, and block autostart. Do not silently reset data or automatically downgrade schemas. Detect a database from a newer app version and refuse writes until a compatible version is used.
- Test schema upgrades against previous released databases. Some SQLite schema changes require table rebuilds; interrupted EF migrations can also leave a migration lock requiring verified recovery. [SQLite provider migration limitations](https://learn.microsoft.com/en-us/ef/core/providers/sqlite/limitations).

Unreadable/corrupt databases, disk-full conditions, and permission failures produce explicit errors rather than silent data loss. A later persistence failure must not interrupt already-running forwarding sessions; flag unsaved changes or last-port updates for the user.

### Future features and sensitive data

Future environments, routing rules, header transforms, and optional searchable request history can add related tables through migrations. Create those tables when the corresponding feature is implemented, rather than guessing their schema now. JSON can remain a future import/export format rather than the primary store; there is no existing JSON application data to migrate.

Do not persist auth headers, cookies, certificate private keys, or other request secrets in SQLite. A normal SQLite file is not encrypted by default. Keep keys in the Windows certificate/key store; if credential storage is added later, use Windows Credential Manager or DPAPI and persist only references where possible.

### Logging and errors

Request history defaults to an in-memory ring buffer, initially 1,000 entries per session. Record timestamp, profile, method, sanitized path, status, duration, and a local error category. Query values, credentials, cookie values, and bodies are excluded by default. Raw paths may contain identifiers, so do not automatically write them to disk. Sanitize exception messages and destination URLs before displaying or exporting them.

Local failures should distinguish DNS, connection refusal, outbound TLS validation, inactivity timeout, client cancellation, and shutdown. Preserve YARP's valid error mapping where possible, typically 502 for connection/TLS failures and 504 for forwarding timeouts. If a response has already started, abort the stream rather than trying to replace it with a JSON error. Never inject stack traces into upstream responses.

## 11. Delivery milestones

| Milestone | Work and deliverable | Exit criteria |
| --- | --- | --- |
| 1. Foundation and technical spike | Initialize solution and Git if desired; establish projects, dependency versions, formatting/build settings; build a minimal headless listener and forwarding path | Controlled upstream can be reached through a loopback port; path prefixes and raw query behavior are proven; HTTPS and dual-stack binding approach validated before UI work |
| 2. Proxy engine | Implement URL rules, real port binding/retry, session state, transport configuration, request/response handling, cancellation, SSE and WebSockets | Automated real-socket tests establish forwarding and lifecycle behavior; no automatic upstream retries |
| 3. HTTPS and persistence | Implement app-owned certificate generation, explicit trust setup, trust diagnostics, SQLite/EF Core store, initial migration, backup and recovery | HTTPS works without bypassing verification; profiles survive restart; database creation/upgrades and failure recovery pass; trust decline and expired certificate cases are handled |
| 4. Desktop workflow | Build profile list/editor, lifecycle commands, copy URL, request history, settings, single instance and exit cleanup | A user can add the example URL, obtain a local endpoint, observe requests, stop it, and restart without editing files |
| 5. Browser compatibility | Implement origin guard, optional CORS, redirect option and compatibility messages | Approved frontend origin succeeds; denied simple/preflight/WebSocket requests do not reach the upstream; redirect boundaries hold |
| 6. Release validation | Add repeatable build/test automation, self-contained package, usage and troubleshooting docs | Package runs on a clean supported Windows VM without SDK/runtime prerequisites; acceptance matrix passes |

Suggested review gates: review the engine spike before expanding the UI, then review the complete workflow before packaging. Milestones are ordered by dependencies; effort estimates should follow the spike because certificate trust, browser behavior, and target API authentication are the largest uncertainties.

## 12. Verification plan

Use focused unit tests for application rules and real Kestrel socket tests for transport behavior. In-memory server tests alone cannot verify ports, certificates, HTTP/2 negotiation, or WebSocket connectivity.

Use a controlled local upstream that records received requests and can produce known responses. Use purpose-built local fixtures for repeatable HTTP failure scenarios and protocol cases such as WebSocket echo and SSE. No call to the real loan API is required for these tests.

| Area | Required scenarios |
| --- | --- |
| Mapping | Root, nested paths, prefix append, trailing slash, repeated/empty query values, Unicode, encoding, `//` input, unsupported URL forms |
| Methods and payloads | GET, HEAD, POST, PUT, PATCH, DELETE, OPTIONS; JSON, forms, multipart, binary, empty body, large body at/over configured limit |
| Headers and auth | Bearer/API-key pass-through, target Host/TLS name, duplicate Set-Cookie handling, transport-header filtering, no cross-session handler cookie jar |
| Responses | 200/201/204, upstream 400/401/403/404/429/500, content type, compressed data, binary integrity, redirects inside/outside configured mount |
| Lifecycle | Automatic/fixed ports, occupied and excluded ports, concurrent starts, repeated start/stop, restart, edit while running, exit with requests in flight |
| Protocols | Upload/download streaming, SSE flush timing, WebSocket echo and shutdown, HTTP/1.1 and negotiated HTTP/2 |
| Failure behavior | DNS failure, connection refused, invalid upstream certificate, timeout, mid-response disconnect, client cancellation, upstream unavailable at startup |
| Browser boundaries | Allowed/disallowed origins, simple requests, preflights, credential opt-in, null origin, Host mismatch, WebSocket Origin checks |
| Local TLS | Trusted/untrusted/expired/missing certificate, trust declined, user-policy restriction, IPv4/IPv6 clients, app-owned certificate removal |
| Persistence and diagnostics | Fresh SQLite creation, transactional saves/deletes, foreign keys, migration from prior schemas, newer-schema rejection, interrupted migration, backup/restore, corrupt database, locks, read-only/disk-full errors, no leaked secrets, bounded request history, responsive UI under request bursts |
| Distribution | Clean Windows 11 x64 VM, standard user, no installed SDK or SQLite, bundled native SQLite dependencies, certificate setup, database survives app update, stop/exit releases ports |

Performance smoke test: run several profiles concurrently, a burst of at least 100 concurrent ordinary requests, a large upload/download, and a long-lived stream. Record throughput, memory, latency overhead, and UI responsiveness. The acceptance requirement is bounded buffering and no lifecycle/resource leak; establish numerical performance targets from measured results rather than inventing them now.

Use a small set of saved requests for repeatable manual acceptance, with `localBaseUrl`, `upstreamBaseUrl`, and client-provided secret variables. This describes test scenarios; it must not claim to enumerate an arbitrary upstream's API contract. Read-only testing of the actual example endpoint can be added once an appropriate route and credentials are provided.

## 13. First-release acceptance criteria

1. A user can add the example upstream and receive a usable `https://localhost:<port>` URL after certificate setup.
2. An arbitrary supported path and query reach the matching upstream path, including a configured base path prefix.
3. Methods, authentication headers, payloads, response statuses, and supported streams behave according to the forwarding contract.
4. Multiple profiles work concurrently and cannot select each other's upstream through request input.
5. Automatic port selection recovers from conflicts; fixed-port mode reports conflicts without silently moving.
6. The application listens only on loopback and rejects unexpected Host/browser-origin requests according to the profile policy.
7. HTTPS clients can validate the app-owned certificate through their supported trust mechanism; upstream TLS validation remains enabled.
8. Start, stop, restart, and application exit release resources without freezing the desktop UI.
9. Profiles survive restart and database upgrades; failed upgrades preserve recoverable data. Diagnostics remain bounded and avoid recording secrets by default.
10. A self-contained package runs on the supported clean Windows machine, with the compatibility limits documented.

## 14. Decisions to review

The plan can proceed with the defaults above. These choices have the greatest impact on scope:

| Topic | Proposed decision | Consequence of choosing otherwise |
| --- | --- | --- |
| Desktop UI | WPF | WinUI 3 would change UI setup and packaging work |
| Client usage | Native HTTP clients plus optional approved browser origins | Browser-first cookie/OAuth workflows require additional compatibility work |
| HTTPS | Default on, explicit certificate trust setup | HTTP-only MVP is smaller but would not fulfill the HTTPS example |
| Availability | Proxies run while the desktop application is open | Always-on operation requires tray/background/service lifecycle design |
| Ports | Automatic with last-port reuse; optional strict fixed port | Always-new ports require more client reconfiguration |
| Persistence | SQLite with EF Core 10 and versioned migrations | JSON would require more custom work for relationships, querying, and future data evolution |
| Multiple profiles | Included in the first release | A single-profile prototype could shorten the initial demonstration |

Recommended first implementation slice: one profile, trusted localhost HTTPS, automatic port binding, one real forwarding path, and start/stop cleanup. Validate that end to end before building the full profile-management UI.
